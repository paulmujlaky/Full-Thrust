using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// Sunlight left below the clouds, on a fine and a wide map across the sunlight that stand still on the turning ground.
public sealed class CloudShadows : IRenderPass, IFrameUniformsWriter {

    private const int Layers = 2;
    private const int GroupSize = 8;

    // Frames a refresh is spread over: in so few the clouds drift a hundredth of a texel.
    private const int Strips = 8;

    private const double NearExtent = 56_000;
    private const double WideOverNear = 8;

    // The maps double in width each time the eye climbs this much, twice as high again each time, up to where the wide one spans the planet.
    private const double FirstClimb = 25_000;
    private const int MostDoublings = 5;

    // Weather seconds in a frame past which the sun and the clouds move on too far between strips.
    private const double Hurry = 0.25;

    // Share of the fine map the eye may cross in a frame before its strips fall behind, and widths of the wide one before its anchor is too far off.
    private const double Leap = 0.05;
    private const double Tether = 2;

    private readonly DeviceEx _device;
    private readonly WeatherSystem _weather;
    private readonly int _size;

    private readonly RenderTexture _texture;
    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _layout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly ComputeKernel _kernel;

    private bool _filled;
    private int _strip;
    private int _doublings;

    // On the turning body: the point the maps are counted from, and the one under the eye last frame.
    private double3 _anchor;
    private double3 _nadir;

    public CloudShadows(DeviceEx device, ShaderLibrary shaders, FrameResources frames, WeatherSystem weather, CloudQuality quality) {

        _device = device;
        _weather = weather;
        _size = quality.ShadowSize;

        // Full floats: the maps hold distances along the sunlight, which from orbit run to thousands of kilometres.
        _texture = new RenderTexture(device, "CloudShadows", VkFormat.R32G32B32A32SFloat, _size, _size, layers: Layers);

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,

            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.Repeat,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _layout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit)]);
        _pool = Descriptors.CreatePool(device, 1, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 }]);
        _set = Descriptors.Allocate(device, _pool, _layout);

        Descriptors.WriteStorageImage(device, _set, 0, _texture.View);
        frames.WriteImage(GlobalBindings.CloudShadowMap, _texture.View, _sampler, VkImageLayout.General);

        _kernel = new ComputeKernel(device, shaders, "cloud_shadow.comp", frames.SetLayout, _layout, ByteSize.Of<int4>());

    }

    public string Name => "Cloud shadows";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        var wanted = Math.Log2(Math.Max(_weather.Altitude, 1) / FirstClimb) + 1;

        // Only once well past a threshold, so an eye hovering at one does not flip between two maps.
        if (wanted < _doublings - 0.15 || wanted > _doublings + 1.15) {

            var doublings = Math.Clamp((int)Math.Floor(wanted), 0, MostDoublings);

            _filled &= doublings == _doublings;
            _doublings = doublings;

        }

        var near = NearExtent * (1 << _doublings);

        uniforms.CloudShadow = new float4((float)near, (float)(near * WideOverNear), 0, 0);

        PlaceAnchor(near);

        uniforms.CloudAnchor = new float4(_weather.ToLocal(_anchor), 0);

    }

    private void PlaceAnchor(double near) {

        var nadir = _weather.Nadir;

        _filled &= (nadir - _nadir).Length() < Leap * near;
        _nadir = nadir;

        if ((nadir - _anchor).Length() < Tether * WideOverNear * near) {

            return;

        }

        _anchor = nadir;
        _filled = false;

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _texture.Prepare(cmd);

        if (_weather.Body is null) {

            _filled = false;

            return;

        }

        Barriers.ShadersToCompute(cmd);

        var whole = !_filled || Math.Abs(_weather.Elapsed) > Hurry;
        var groups = ComputeKernel.Groups(_size, GroupSize);
        var rows = whole ? groups : groups / Strips;

        for (var layer = 0; layer < Layers; layer++) {

            _kernel.Dispatch(cmd, frame.FrameSet, _set, new int4(layer, whole ? 0 : _strip * rows * GroupSize, 0, 0), groups, rows, 1);

        }

        Barriers.ComputeToShaders(cmd);

        _filled = true;
        _strip = (_strip + 1) % Strips;

    }

    public void Dispose() {

        _kernel.Dispose();
        _texture.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);
        _device.DestroySampler(_sampler, null);

    }

}
