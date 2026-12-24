using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Bodies;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// Works the columns of cloud over the ground out ahead of all that draws them, a strip of each map a frame, and how high they reach. Marching, shading and shadows then read a column where each had to work it out afresh, dozens of times along every ray.
public sealed class CloudColumns : IRenderPass, IFrameUniformsWriter {

    // Mirrors cloud_maps.glsl.
    private const int Maps = 5;
    private const int Sheets = 4;
    private const int Texels = 512;
    private const int BoundsTexels = Texels / 8;
    private const double Spacing = 1000;

    private const int CoverSize = 768;
    private const int ShapeSize = 256;

    private const int GroupSize = 8;

    // Frames a refresh of the maps is spread over, and strips of one face of the globe.
    private const int Strips = 16;
    private const int FaceStrips = 24;
    private const int GlobeStrips = FaceStrips * CubeTexture.Faces;

    // Weather seconds in which clouds move or change by a good part of a texel, on the maps and on the globe.
    private const double Fresh = 20;
    private const double GlobeFresh = 300;

    // Share of a map's width the eye may cross while it is refreshed once, within what cloud_maps.glsl leaves at its rim.
    private const double Slack = 0.05;

    private readonly WeatherSystem _weather;

    private readonly RenderTexture _columns;
    private readonly RenderTexture _bounds;
    private readonly CubeTexture _cover;
    private readonly CubeTexture _shape;

    private readonly DeviceEx _device;
    private readonly VkSampler _repeat;
    private readonly VkSampler _clamp;
    private readonly VkDescriptorSetLayout _layout;
    private readonly VkDescriptorSetLayout _globeLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _columnSet;
    private readonly VkDescriptorSet _boundsSet;
    private readonly VkDescriptorSet _globeSet;

    private readonly ComputeKernel _column;
    private readonly ComputeKernel _bound;
    private readonly ComputeKernel _globe;

    private CelestialBody? _body;
    private bool _stormsKnown;
    private int _moves;
    private double2 _eye;
    private int _strip;
    private int _globeStrip;

    public CloudColumns(DeviceEx device, ShaderLibrary shaders, FrameResources frames, WeatherSystem weather) {

        _device = device;
        _weather = weather;

        Grid = new CloudGrid(weather);

        _columns = new RenderTexture(device, "CloudColumns", VkFormat.R16G16B16A16SFloat, Texels, Texels, layers: Maps * Sheets);
        _bounds = new RenderTexture(device, "CloudBounds", VkFormat.R16G16B16A16SFloat, BoundsTexels, BoundsTexels, layers: Maps);
        _cover = new CubeTexture(device, "CloudGlobe", VkFormat.R16G16B16A16SFloat, CoverSize);
        _shape = new CubeTexture(device, "CloudGlobeShape", VkFormat.R16G16B16A16SFloat, ShapeSize);

        _repeat = CreateSampler(VkSamplerAddressMode.Repeat);
        _clamp = CreateSampler(VkSamplerAddressMode.ClampToEdge);

        _layout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit)]);

        _globeLayout = Descriptors.CreateLayout(device, [
            Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
        ]);

        _pool = Descriptors.CreatePool(device, 3, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 4 }]);
        _columnSet = Descriptors.Allocate(device, _pool, _layout);
        _boundsSet = Descriptors.Allocate(device, _pool, _layout);
        _globeSet = Descriptors.Allocate(device, _pool, _globeLayout);

        Descriptors.WriteStorageImage(device, _columnSet, 0, _columns.View);
        Descriptors.WriteStorageImage(device, _boundsSet, 0, _bounds.View);
        Descriptors.WriteStorageImage(device, _globeSet, 0, _cover.Layers);
        Descriptors.WriteStorageImage(device, _globeSet, 1, _shape.Layers);

        frames.WriteImage(GlobalBindings.CloudColumns, _columns.View, _repeat, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudBounds, _bounds.View, _repeat, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudGlobe, _cover.View, _clamp, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudGlobeShape, _shape.View, _clamp, VkImageLayout.General);

        _column = new ComputeKernel(device, shaders, "cloud_columns.comp", frames.SetLayout, _layout, ByteSize.Of<int4>());
        _bound = new ComputeKernel(device, shaders, "cloud_bounds.comp", frames.SetLayout, _layout, ByteSize.Of<int4>());
        _globe = new ComputeKernel(device, shaders, "cloud_globe.comp", frames.SetLayout, _globeLayout, ByteSize.Of<int4>());

    }

    public string Name => "Cloud columns";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    // Where the maps lie, which other maps of the clouds follow.
    public CloudGrid Grid { get; }

    public void Fill(ref FrameUniforms uniforms, bool enabled) => Grid.Fill(ref uniforms);

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _columns.Prepare(cmd);
        _bounds.Prepare(cmd);
        _cover.Prepare(cmd);
        _shape.Prepare(cmd);

        if (_weather.Body is not { } body) {

            _body = null;

            return;

        }

        // Hurricanes are heard of a few frames after the rest of the weather, and would come up strip by strip.
        var fresh = body != _body || _weather.StormsKnown != _stormsKnown;
        var whole = fresh || Grid.Moves != _moves;
        var moved = whole ? 0 : Math.Max(Math.Abs(Grid.Eye.X - _eye.X), Math.Abs(Grid.Eye.Y - _eye.Y));
        var elapsed = Math.Abs(_weather.Elapsed);

        Barriers.ShadersToCompute(cmd);

        Span<int> counts = stackalloc int[Maps];

        for (var map = 0; map < Maps; map++) {

            var width = Texels * Spacing * (1 << map);
            var due = Math.Max(moved / (Slack * width), elapsed / Fresh);

            counts[map] = whole ? Strips : (int)Math.Clamp(Math.Ceiling(due * Strips), 1, Strips);

            Refresh(frame, _column, _columnSet, map, counts[map], Texels / Strips, ComputeKernel.Groups(Texels, GroupSize), Texels / Strips / GroupSize);

        }

        RefreshGlobe(frame, fresh ? GlobeStrips : (int)Math.Clamp(Math.Ceiling(elapsed / GlobeFresh * GlobeStrips), 1, FaceStrips));
        Barriers.ComputeToShaders(cmd);

        for (var map = 0; map < Maps; map++) {

            Refresh(frame, _bound, _boundsSet, map, counts[map], BoundsTexels / Strips, ComputeKernel.Groups(BoundsTexels, GroupSize), BoundsTexels / Strips);

        }

        Barriers.ComputeToShaders(cmd);

        _body = body;
        _stormsKnown = _weather.StormsKnown;
        _moves = Grid.Moves;
        _eye = Grid.Eye;
        _strip = (_strip + 1) % Strips;

    }

    // Some strips of a map, of so many rows each, on from the one whose turn it is.
    private void Refresh(in FrameContext frame, ComputeKernel kernel, VkDescriptorSet set, int map, int count, int rows, int groups, int groupRows) {

        for (var i = 0; i < count; i++) {

            kernel.Dispatch(frame.CommandBuffer, frame.FrameSet, set, new int4(map, (_strip + i) % Strips * rows, 0, 0), groups, groupRows, 1);

        }

    }

    private void RefreshGlobe(in FrameContext frame, int count) {

        ReadOnlySpan<int> sizes = [CoverSize, ShapeSize];

        for (var i = 0; i < count; i++) {

            var face = _globeStrip / FaceStrips;
            var strip = _globeStrip % FaceStrips;

            for (var part = 0; part < sizes.Length; part++) {

                // The coarser part has rows for only some of the strips.
                var groups = ComputeKernel.Groups(sizes[part] / FaceStrips, GroupSize);
                var row = strip * groups * GroupSize;

                if (row < sizes[part]) {

                    _globe.Dispatch(frame.CommandBuffer, frame.FrameSet, _globeSet, new int4(face, row, part, 0), ComputeKernel.Groups(sizes[part], GroupSize), groups, 1);

                }

            }

            _globeStrip = (_globeStrip + 1) % GlobeStrips;

        }

    }

    private VkSampler CreateSampler(VkSamplerAddressMode address) => _device.CreateSampler(new VkSamplerCreateInfo {

        MagFilter = VkFilter.Linear,
        MinFilter = VkFilter.Linear,
        MipmapMode = VkSamplerMipmapMode.Nearest,

        AddressModeU = address,
        AddressModeV = address,
        AddressModeW = VkSamplerAddressMode.ClampToEdge,

    }, null);

    public void Dispose() {

        _column.Dispose();
        _bound.Dispose();
        _globe.Dispose();
        _columns.Dispose();
        _bounds.Dispose();
        _cover.Dispose();
        _shape.Dispose();

        _device.DestroySampler(_repeat, null);
        _device.DestroySampler(_clamp, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);
        _device.DestroyDescriptorSetLayout(_globeLayout, null);

    }

}
