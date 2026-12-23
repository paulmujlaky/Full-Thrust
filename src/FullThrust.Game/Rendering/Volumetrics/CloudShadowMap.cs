using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering.Volumetrics;

// Sunlight left after crossing the nearest cloud layer, marched through its full density on a sun-aligned grid that stands still on the ground round the camera.
public sealed class CloudShadowMap : IRenderPass {

    private const int GroupSize = 8;

    // Frames a refresh is spread over: in so few the clouds drift a hundredth of a texel.
    private const int Strips = 8;

    // Metres the camera may move in a frame before the strips fall behind it. Picking a new ground anchor moves it further too, which shifts every texel.
    private const float Leap = 500;

    // CloudShadowFadeEnd in common.glsl: from higher up every visible surface takes the weather map instead.
    private const double MaxHeightAbove = 40_000;

    private readonly DeviceEx _device;
    private readonly VolumeNoise _noise;
    private readonly CloudSource _clouds;
    private readonly SceneLighting _lighting;

    // Covers CloudShadowExtent in common.glsl, where surfaces, haze and the sky look it up.
    private readonly int _size;

    private readonly RenderTexture _texture;
    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _layout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly ComputeKernel _kernel;

    private bool _filled;
    private int _strip;
    private float3 _anchor;

    public CloudShadowMap(DeviceEx device, ShaderLibrary shaders, FrameResources frames, VolumeNoise noise, CloudSource clouds, SceneLighting lighting, int size) {

        _device = device;
        _noise = noise;
        _clouds = clouds;
        _lighting = lighting;
        _size = size;

        // r: transmittance; g, b: where along the sunlight the cloud begins and ends, weighted by its opacity, so air above a cloud stays lit.
        _texture = new RenderTexture(device, "CloudShadowMap", VkFormat.R16G16B16A16SFloat, size, size, 1);

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.Repeat,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        // Bindings follow volumetric.glsl, whose cloud density the kernel shares.
        _layout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(7, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 2 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 },

        ]);

        _set = Descriptors.Allocate(device, _pool, _layout);

        Descriptors.WriteImage(device, _set, 1, noise.Shape, noise.Sampler, VkImageLayout.General);
        Descriptors.WriteImage(device, _set, 2, noise.Detail, noise.Sampler, VkImageLayout.General);
        Descriptors.WriteStorageImage(device, _set, 7, _texture.View);

        frames.WriteImage(GlobalBindings.CloudShadowMap, _texture.View, _sampler, VkImageLayout.General);

        _kernel = new ComputeKernel(device, shaders, "cloud_shadow.comp", frames.SetLayout, _layout, ByteSize.Of<VolumePush>());

    }

    public string Name => "Cloud shadows";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _texture.Prepare(cmd);

        if (!_clouds.Visible || !_clouds.HasLayer || _clouds.HeightAbove > MaxHeightAbove) {

            _filled = false;

            return;

        }

        _noise.Prepare(cmd, frame.FrameSet);
        Barriers.ShadersToCompute(cmd);

        var anchor = _lighting.ShadowAnchor;
        var whole = !_filled || _clouds.Hurried || (anchor - _anchor).Length() > Leap;
        var groups = ComputeKernel.Groups(_size, GroupSize);
        var rows = whole ? groups : groups / Strips;
        var push = _clouds.Nearest.Push;

        push.Kind.W = whole ? 0 : _strip * rows * GroupSize;

        _kernel.Dispatch(cmd, frame.FrameSet, _set, push, groups, rows, 1);
        Barriers.ComputeToShaders(cmd);

        _filled = true;
        _strip = (_strip + 1) % Strips;
        _anchor = anchor;

    }

    public void Dispose() {

        _kernel.Dispose();
        _texture.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);
        _device.DestroySampler(_sampler, null);

    }

}
