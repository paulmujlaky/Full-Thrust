using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering.Lighting;

// A min-distance pyramid of the prepass depth, which screen-space reflections step through a cell at a time and contact shadows read at full size.
public sealed class HierarchicalDepth : IRenderPass, IResizeListener {

    private const int GroupSize = 8;
    private const int MaxLevels = 12;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly FrameResources _frames;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[MaxLevels];

    private readonly ComputeKernel _kernel;
    private readonly MipTexture _pyramid;

    public HierarchicalDepth(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames) {

        _device = device;
        _target = target;
        _frames = frames;

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Nearest,
            MinFilter = VkFilter.Nearest,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            MaxLod = VK.LOD_CLAMP_NONE,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, MaxLevels, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = MaxLevels },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = MaxLevels * 2 },

        ]);

        for (var i = 0; i < MaxLevels; i++) {

            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);

        }

        _kernel = new ComputeKernel(device, shaders, "hiz.comp", _setLayout, ByteSize.Of<int4>());
        _pyramid = new MipTexture(device, "HiZ", VkFormat.R32SFloat, target.Extent.Width, target.Extent.Height, MaxLevels);

        WriteDescriptors();

    }

    public string Name => "Hierarchical depth";

    public RenderStage Stage => RenderStage.AfterDepth;

    // Stays on so the pyramid is always valid to sample.
    public bool Enabled { get; set; } = true;

    public void OnResize(VkExtent2D extent) {

        _pyramid.Resize(extent.Width, extent.Height);

        WriteDescriptors();

    }

    private void WriteDescriptors() {

        for (var level = 0; level < _pyramid.Levels; level++) {

            Descriptors.WriteImage(_device, _sets[level], 0, _target.DepthView, _sampler, VkImageLayout.DepthStencilReadOnlyOptimal);
            Descriptors.WriteStorageImage(_device, _sets[level], 1, _pyramid.Level(Math.Max(level - 1, 0)));
            Descriptors.WriteStorageImage(_device, _sets[level], 2, _pyramid.Level(level));

        }

        _frames.WriteImage(GlobalBindings.HiZ, _pyramid.View, _sampler, VkImageLayout.General);
        _frames.WriteImage(GlobalBindings.SceneVelocity, _target.VelocityView, _sampler);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _pyramid.Prepare(cmd);
        Barriers.ShadersToCompute(cmd);

        for (var level = 0; level < _pyramid.Levels; level++) {

            var width = MipTexture.LevelSize(_pyramid.Width, level);
            var height = MipTexture.LevelSize(_pyramid.Height, level);

            _kernel.Dispatch(cmd, default, _sets[level], new int4(level == 0 ? 1 : 0, 0, 0, 0), ComputeKernel.Groups(width, GroupSize), ComputeKernel.Groups(height, GroupSize), 1);
            Barriers.ComputeToShaders(cmd);

        }

    }

    public void Dispose() {

        _kernel.Dispose();
        _pyramid.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

}
