using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// Sunlight left below the clouds, on maps across the sunlight from fine to wide that stand still on the turning ground.
public sealed class CloudShadows : IRenderPass, IFrameUniformsWriter {

    // Mirrors CloudShadowMaps in Shaders/common.glsl.
    private const int Layers = 3;
    private const int GroupSize = 8;

    // Frames a refresh of the finest map is spread over, and half those of the others, which take turns: in so few the clouds drift a hundredth of a texel.
    private const int Strips = 8;

    private const double NearExtent = 36_000;
    private const double MiddleOverNear = 3.5;
    private const double WideOverNear = 12.25;

    // The maps double in width each time the eye climbs this much, twice as high again each time, up to where the wide one spans the planet.
    private const double FirstClimb = 16_000;
    private const int MostDoublings = 5;

    // Weather seconds in a frame past which the sun and the clouds move on too far between strips.
    private const double Hurry = 0.25;

    // Share of the fine map the eye may cross in a frame before its strips fall behind what Shaders/common.glsl leaves at its rim, and widths of the wide one before its anchor is too far off.
    private const double Leap = 0.025 / Strips;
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
    private int _turn;
    private int _doublings;

    // On the turning body: the point the maps are counted from, and the one under the eye last frame.
    private double3 _anchor;
    private double3 _nadir;

    public CloudShadows(DeviceEx device, ShaderLibrary shaders, FrameResources frames, WeatherSystem weather, CloudQuality quality) {

        _device = device;
        _weather = weather;
        _size = quality.ShadowSize;

        _texture = new RenderTexture(device, "CloudShadows", VkFormat.R16G16B16A16SFloat, _size, _size, layers: Layers);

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

        uniforms.CloudShadow = new float4((float)near, (float)(near * MiddleOverNear), (float)(near * WideOverNear), 0);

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

            // The finest map each time, and one of the others.
            var others = Layers - 1;

            if (!whole && layer > 0 && _turn % others != layer - 1) {

                continue;

            }

            var strip = whole ? 0 : (layer > 0 ? _turn / others : _turn) % Strips;

            _kernel.Dispatch(cmd, frame.FrameSet, _set, new int4(layer, strip * rows * GroupSize, 0, 0), groups, rows, 1);

        }

        Barriers.ComputeToShaders(cmd);

        _filled = true;
        _turn = (_turn + 1) % (Strips * (Layers - 1));

    }

    public void Dispose() {

        _kernel.Dispose();
        _texture.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);
        _device.DestroySampler(_sampler, null);

    }

}
