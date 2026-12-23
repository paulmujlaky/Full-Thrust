using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

// Decides from last frame's picture and this frame's shadows how finely each tile of the screen is worth shading.
public sealed class AdaptiveShading : IRenderPass, IResizeListener {

    private const int GroupSize = 8;

    private const VkPipelineStageFlags RateStage = VkPipelineStageFlags.FragmentShadingRateAttachmentBitKHR;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _layout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly ComputeKernel _kernel;

    private int _frame;

    public AdaptiveShading(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames) {

        _device = device;
        _target = target;

        _sampler = device.CreateSampler(new VkSamplerCreateInfo { MagFilter = VkFilter.Nearest, MinFilter = VkFilter.Nearest, MipmapMode = VkSamplerMipmapMode.Nearest, AddressModeU = VkSamplerAddressMode.ClampToEdge, AddressModeV = VkSamplerAddressMode.ClampToEdge }, null);

        _layout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 2 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 },

        ]);

        _set = Descriptors.Allocate(device, _pool, _layout);
        _kernel = new ComputeKernel(device, shaders, "shading_rate.comp", frames.SetLayout, _layout, ByteSize.Of<int4>());

        OnResize(target.Extent);

    }

    public string Name => "Adaptive shading";

    public RenderStage Stage => RenderStage.AfterDepth;

    // Stays on: the scene's render passes read the images whatever is in them.
    public bool Enabled { get; set; } = true;

    public void OnResize(VkExtent2D extent) {

        Descriptors.WriteStorageImage(_device, _set, 0, _target.Rate!.View);
        Descriptors.WriteStorageImage(_device, _set, 1, _target.GroundRate!.View);
        Descriptors.WriteImage(_device, _set, 2, _target.GroundView, _sampler);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;
        var rate = _target.Rate!;

        rate.Prepare(cmd);
        _target.GroundRate!.Prepare(cmd);

        cmd.PipelineBarrier(RateStage | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit },

        ], [], []);

        _kernel.Dispatch(cmd, frame.FrameSet, _set, new int4(_target.RateTexel, _frame++, 0, 0), ComputeKernel.Groups(rate.Width, GroupSize), ComputeKernel.Groups(rate.Height, GroupSize), 1);

        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, RateStage, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.FragmentShadingRateAttachmentReadBitKHR },

        ], [], []);

    }

    public void Dispose() {

        _kernel.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);
        _device.DestroySampler(_sampler, null);

    }

}
