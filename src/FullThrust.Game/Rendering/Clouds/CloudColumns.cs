using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Bodies;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// Works the columns of cloud over the ground out ahead of all that draws them, a strip of a map at a time, and how high they reach. Marching, shading and shadows then read a column where each had to work it out afresh, dozens of times along every ray.
public sealed class CloudColumns : IRenderPass, IFrameUniformsWriter {

    // Mirrors cloud_maps.glsl.
    private const int Maps = 4;
    private const int Texels = 1024;
    private const int FormTexels = Texels / 2;
    private const int FormSheets = 2;
    private const int BoundsTexels = Texels / GroupSize;
    private const double Spacing = 1000;

    private const int CoverSize = 768;
    private const int ShapeSize = 256;

    private const int GroupSize = 8;

    // Strips of a map, and of a face of the globe.
    private const int Strips = 64;
    private const int FaceStrips = 32;
    private const int GlobeStrips = FaceStrips * CubeTexture.Faces;

    // Weather seconds in which clouds move or change by a good part of a texel, on the maps and on the globe.
    private const double Fresh = 20;
    private const double GlobeFresh = 300;

    // Share of a map's width the eye may cross while it is refreshed once, within what cloud_maps.glsl leaves at its rim.
    private const double Slack = 0.05;

    private readonly WeatherSystem _weather;

    private readonly RenderTexture _columns;
    private readonly RenderTexture _forms;
    private readonly RenderTexture _extents;
    private readonly RenderTexture _bounds;
    private readonly CubeTexture _cover;
    private readonly CubeTexture _shape;

    private readonly DeviceEx _device;
    private readonly VkSampler _repeat;
    private readonly VkSampler _clamp;
    private readonly VkDescriptorSetLayout _columnLayout;
    private readonly VkDescriptorSetLayout _pairLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _columnSet;
    private readonly VkDescriptorSet _boundsSet;
    private readonly VkDescriptorSet _globeSet;

    private readonly ComputeKernel _column;
    private readonly ComputeKernel _bound;
    private readonly ComputeKernel _globe;

    // The globe takes its turn after the maps.
    private readonly StripTurns _turns = new(1, [.. Enumerable.Repeat(Strips, Maps), GlobeStrips]);

    private CelestialBody? _body;
    private bool _stormsWritten;
    private bool _stormsDrawn;
    private int _moves;
    private double2 _eye;

    public CloudColumns(DeviceEx device, ShaderLibrary shaders, FrameResources frames, WeatherSystem weather) {

        _device = device;
        _weather = weather;

        Grid = new CloudGrid(weather);

        _columns = new RenderTexture(device, "CloudColumns", VkFormat.R16G16B16A16SFloat, Texels, Texels, layers: Maps);
        _forms = new RenderTexture(device, "CloudForms", VkFormat.R16G16B16A16SFloat, FormTexels, FormTexels, layers: Maps * FormSheets);
        _extents = new RenderTexture(device, "CloudExtents", VkFormat.R16G16B16A16SFloat, BoundsTexels, BoundsTexels, layers: Maps);
        _bounds = new RenderTexture(device, "CloudBounds", VkFormat.R16G16B16A16SFloat, BoundsTexels, BoundsTexels, layers: Maps);
        _cover = new CubeTexture(device, "CloudGlobe", VkFormat.R16G16B16A16SFloat, CoverSize);
        _shape = new CubeTexture(device, "CloudGlobeShape", VkFormat.R16G16B16A16SFloat, ShapeSize);

        _repeat = CreateSampler(VkSamplerAddressMode.Repeat);
        _clamp = CreateSampler(VkSamplerAddressMode.ClampToEdge);

        _columnLayout = Descriptors.CreateLayout(device, [Image(0), Image(1), Image(2)]);
        _pairLayout = Descriptors.CreateLayout(device, [Image(0), Image(1)]);

        _pool = Descriptors.CreatePool(device, 3, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 7 }]);
        _columnSet = Descriptors.Allocate(device, _pool, _columnLayout);
        _boundsSet = Descriptors.Allocate(device, _pool, _pairLayout);
        _globeSet = Descriptors.Allocate(device, _pool, _pairLayout);

        Descriptors.WriteStorageImage(device, _columnSet, 0, _columns.View);
        Descriptors.WriteStorageImage(device, _columnSet, 1, _forms.View);
        Descriptors.WriteStorageImage(device, _columnSet, 2, _extents.View);
        Descriptors.WriteStorageImage(device, _boundsSet, 0, _extents.View);
        Descriptors.WriteStorageImage(device, _boundsSet, 1, _bounds.View);
        Descriptors.WriteStorageImage(device, _globeSet, 0, _cover.Layers);
        Descriptors.WriteStorageImage(device, _globeSet, 1, _shape.Layers);

        frames.WriteImage(GlobalBindings.CloudColumns, _columns.View, _repeat, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudForms, _forms.View, _repeat, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudBounds, _bounds.View, _repeat, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudGlobe, _cover.View, _clamp, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudGlobeShape, _shape.View, _clamp, VkImageLayout.General);

        _column = new ComputeKernel(device, shaders, "cloud_columns.comp", frames.SetLayout, _columnLayout, ByteSize.Of<int4>());
        _bound = new ComputeKernel(device, shaders, "cloud_bounds.comp", frames.SetLayout, _pairLayout, ByteSize.Of<int4>());
        _globe = new ComputeKernel(device, shaders, "cloud_globe.comp", frames.SetLayout, _pairLayout, ByteSize.Of<int4>());

        static VkDescriptorSetLayoutBinding Image(int binding) => Descriptors.Binding(binding, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit);

    }

    public string Name => "Cloud columns";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    // Where the maps lie, which other maps of the clouds follow.
    public CloudGrid Grid { get; }

    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        // Storms read back later in this frame are only in the uniforms of the next.
        _stormsWritten = _weather.StormsKnown;

        Grid.Fill(ref uniforms);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _columns.Prepare(cmd);
        _forms.Prepare(cmd);
        _extents.Prepare(cmd);
        _bounds.Prepare(cmd);
        _cover.Prepare(cmd);
        _shape.Prepare(cmd);

        if (_weather.Body is not { } body) {

            _body = null;

            return;

        }

        // Hurricanes are heard of a few frames after the rest of the weather, and would come up strip by strip.
        var fresh = body != _body || _stormsWritten != _stormsDrawn;
        var whole = fresh || Grid.Moves != _moves;
        var moved = whole ? 0 : Math.Max(Math.Abs(Grid.Eye.X - _eye.X), Math.Abs(Grid.Eye.Y - _eye.Y));
        var elapsed = Math.Abs(_weather.Elapsed);

        Barriers.ShadersToCompute(cmd);

        Span<(int First, int Count)> strips = stackalloc (int, int)[Maps];

        for (var map = 0; map < Maps; map++) {

            var width = Texels * Spacing * (1 << map);

            strips[map] = _turns.Take(map, whole ? 1 : Math.Max(moved / (Slack * width), elapsed / Fresh));

            Refresh(frame, _column, _columnSet, map, strips[map], Texels / Strips, ComputeKernel.Groups(Texels, GroupSize), Texels / Strips / GroupSize);

        }

        RefreshGlobe(frame, _turns.Take(Maps, fresh ? 1 : Math.Min(elapsed / GlobeFresh, 1.0 / CubeTexture.Faces)));
        Barriers.ComputeToShaders(cmd);

        for (var map = 0; map < Maps; map++) {

            Refresh(frame, _bound, _boundsSet, map, strips[map], BoundsTexels / Strips, ComputeKernel.Groups(BoundsTexels, GroupSize), BoundsTexels / Strips);

        }

        Barriers.ComputeToShaders(cmd);

        _body = body;
        _stormsDrawn = _stormsWritten;
        _moves = Grid.Moves;
        _eye = Grid.Eye;

    }

    // Some strips of a map, of so many rows each.
    private static void Refresh(in FrameContext frame, ComputeKernel kernel, VkDescriptorSet set, int map, (int First, int Count) strips, int rows, int groups, int groupRows) {

        for (var i = 0; i < strips.Count; i++) {

            kernel.Dispatch(frame.CommandBuffer, frame.FrameSet, set, new int4(map, (strips.First + i) % Strips * rows, 0, 0), groups, groupRows, 1);

        }

    }

    private void RefreshGlobe(in FrameContext frame, (int First, int Count) strips) {

        ReadOnlySpan<int> sizes = [CoverSize, ShapeSize];

        for (var i = 0; i < strips.Count; i++) {

            var (face, strip) = Math.DivRem((strips.First + i) % GlobeStrips, FaceStrips);

            for (var part = 0; part < sizes.Length; part++) {

                // The coarser part has rows for only some of the strips.
                var groups = ComputeKernel.Groups(sizes[part] / FaceStrips, GroupSize);
                var row = strip * groups * GroupSize;

                if (row < sizes[part]) {

                    _globe.Dispatch(frame.CommandBuffer, frame.FrameSet, _globeSet, new int4(face, row, part, 0), ComputeKernel.Groups(sizes[part], GroupSize), groups, 1);

                }

            }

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
        _forms.Dispose();
        _extents.Dispose();
        _bounds.Dispose();
        _cover.Dispose();
        _shape.Dispose();

        _device.DestroySampler(_repeat, null);
        _device.DestroySampler(_clamp, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_columnLayout, null);
        _device.DestroyDescriptorSetLayout(_pairLayout, null);

    }

}
