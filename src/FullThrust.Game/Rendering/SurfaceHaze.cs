using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

// The air in front of the surface for high cameras, marched once per block of pixels after the depth prepass. From high up the froxels lose the steep density gradient along long downward paths, so every ground, sea and floor pixel used to march its own 24 steps: from twelve kilometres over a sea that cost the sea and the ground beneath it some ten milliseconds between them. Pixels read the blocks round them whose distance matches their own and march for themselves only where none does.
public sealed class SurfaceHaze : IRenderPass, IResizeListener {

    // Render pixels per haze texel across; atmosphere.glsl's SurfaceHazeScale matches.
    public const int Scale = 4;

    private const int GroupSize = 8;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly FrameResources _frames;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;

    private readonly ComputeKernel _kernel;
    private readonly RenderTexture _light;
    private readonly RenderTexture _transmittance;

    public SurfaceHaze(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames) {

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

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 2 },

        ]);

        _set = Descriptors.Allocate(device, _pool, _setLayout);
        _kernel = new ComputeKernel(device, shaders, "surface_haze.comp", frames.SetLayout, _setLayout, ByteSize.Zero);

        var size = Reduced(target.Extent);

        _light = new RenderTexture(device, "SurfaceHaze", VkFormat.R16G16B16A16SFloat, size.Width, size.Height);
        _transmittance = new RenderTexture(device, "SurfaceHazeTransmittance", VkFormat.R16G16B16A16SFloat, size.Width, size.Height);

        WriteDescriptors();

    }

    public string Name => "Surface haze";

    public RenderStage Stage => RenderStage.AfterDepth;

    // Stays on so the textures are always valid to sample; the shader writes nothing usable while the camera is low.
    public bool Enabled { get; set; } = true;

    private static VkExtent2D Reduced(VkExtent2D extent) => new() { Width = Math.Max(1, (extent.Width + Scale - 1) / Scale), Height = Math.Max(1, (extent.Height + Scale - 1) / Scale) };

    public void OnResize(VkExtent2D extent) {

        var size = Reduced(extent);

        _light.Resize(size.Width, size.Height);
        _transmittance.Resize(size.Width, size.Height);

        WriteDescriptors();

    }

    private void WriteDescriptors() {

        Descriptors.WriteImage(_device, _set, 0, _target.DepthView, _sampler, VkImageLayout.DepthStencilReadOnlyOptimal);
        Descriptors.WriteStorageImage(_device, _set, 1, _light.View);
        Descriptors.WriteStorageImage(_device, _set, 2, _transmittance.View);

        _frames.WriteImage(GlobalBindings.SurfaceHaze, _light.View, _sampler, VkImageLayout.General);
        _frames.WriteImage(GlobalBindings.SurfaceHazeTransmittance, _transmittance.View, _sampler, VkImageLayout.General);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _light.Prepare(cmd);
        _transmittance.Prepare(cmd);
        Barriers.ShadersToCompute(cmd);

        _kernel.Dispatch(cmd, frame.FrameSet, _set, ComputeKernel.Groups(_light.Width, GroupSize), ComputeKernel.Groups(_light.Height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

    }

    public void Dispose() {

        _kernel.Dispose();
        _light.Dispose();
        _transmittance.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

}
