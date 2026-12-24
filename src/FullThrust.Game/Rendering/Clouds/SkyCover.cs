using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// What the clouds do to the light over each point of the ground round the eye: sky_cover.glsl. Runs after the columns of cloud it reads.
public sealed class SkyCover : IRenderPass {

    private const int Size = 256;
    private const int GroupSize = 8;

    private readonly DeviceEx _device;
    private readonly WeatherSystem _weather;

    private readonly RenderTexture _texture;
    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _layout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly ComputeKernel _kernel;

    public SkyCover(DeviceEx device, ShaderLibrary shaders, FrameResources frames, WeatherSystem weather) {

        _device = device;
        _weather = weather;

        // Two tiles side by side.
        _texture = new RenderTexture(device, "SkyCover", VkFormat.R16G16B16A16SFloat, Size * 2, Size);

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,

            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _layout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit)]);
        _pool = Descriptors.CreatePool(device, 1, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 }]);
        _set = Descriptors.Allocate(device, _pool, _layout);

        Descriptors.WriteStorageImage(device, _set, 0, _texture.View);
        frames.WriteImage(GlobalBindings.SkyCover, _texture.View, _sampler, VkImageLayout.General);

        _kernel = new ComputeKernel(device, shaders, "sky_cover.comp", frames.SetLayout, _layout, ByteSize.Zero);

    }

    public string Name => "Sky cover";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _texture.Prepare(cmd);

        if (_weather.Body is null) {

            return;

        }

        var groups = ComputeKernel.Groups(Size, GroupSize);

        Barriers.ShadersToCompute(cmd);
        _kernel.Dispatch(cmd, frame.FrameSet, _set, groups, groups, 1);
        Barriers.ComputeToShaders(cmd);

    }

    public void Dispose() {

        _kernel.Dispose();
        _texture.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);
        _device.DestroySampler(_sampler, null);

    }

}
