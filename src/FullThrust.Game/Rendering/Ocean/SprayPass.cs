using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Terrain;

namespace FullThrust.Game.Rendering.Ocean;

// Spray off breaking waves near the eye; spray.vert places every puff from the same waves the sea is drawn with.
public sealed class SprayPass : IRenderPass, IResizeListener {

    // Cells of sea across; must match Side in spray.vert.
    private const int Side = 72;

    private const double Ceiling = 150;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly TerrainRenderer _terrain;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public unsafe SprayPass(DeviceEx device, ShaderLibrary shaders, HdrTarget target, VkDescriptorSetLayout frameLayout, TerrainRenderer terrain) {

        _device = device;
        _target = target;
        _terrain = terrain;

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Nearest,
            MinFilter = VkFilter.Nearest,
            MipmapMode = VkSamplerMipmapMode.Nearest,

            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit)]);
        _pool = Descriptors.CreatePool(device, 1, [new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 }]);
        _set = Descriptors.Allocate(device, _pool, _setLayout);
        _layout = device.CreatePipelineLayout([frameLayout, _setLayout], [], null);

        var attachment = new VkPipelineColorBlendAttachmentState {

            BlendEnable = true,

            SrcColorBlendFactor = VkBlendFactor.One,
            DstColorBlendFactor = VkBlendFactor.SrcAlpha,
            ColorBlendOp = VkBlendOp.Add,

            SrcAlphaBlendFactor = VkBlendFactor.Zero,
            DstAlphaBlendFactor = VkBlendFactor.One,
            AlphaBlendOp = VkBlendOp.Add,

            ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit,

        };

        var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &attachment };

        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,

            VertexShader = "spray.vert",
            FragmentShader = "spray.frag",

            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        WriteDescriptors();

    }

    public string Name => "Spray";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public void OnResize(VkExtent2D extent) => WriteDescriptors();

    public void Record(in FrameContext frame) {

        if (!_terrain.TryPlaceOcean(out var placement) || placement.CameraAltitude > Ceiling) {

            return;

        }

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _set, []);
        cmd.Draw(6, Side * Side, 0, 0);

    }

    private void WriteDescriptors() => Descriptors.WriteImage(_device, _set, 0, _target.DepthView, _sampler, VkImageLayout.DepthStencilReadOnlyOptimal);

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

}
