using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Effects;

namespace FullThrust.Game.Rendering.Effects;

// Marches through each stretch of the smoke and ice that craft leave, farthest first. This pass draws those beyond the exhaust; FrontPass, added after the plumes, the rest.
public sealed class SmokeTrailRenderer : IRenderPass, IFrameUploader, IResizeListener {

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly SmokeTrails _trails;

    private readonly FrameStorage _nodes;
    private readonly FrameStorage _order;
    private readonly int2[] _counts = new int2[Renderer.FramesInFlight];

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public unsafe SmokeTrailRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, SmokeTrails trails) {

        _device = device;
        _target = target;
        _trails = trails;

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Nearest,
            MinFilter = VkFilter.Nearest,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.StorageBuffer, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.StorageBuffer, VkShaderStageFlags.VertexBit),

        ]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 2 * Renderer.FramesInFlight },

        ]);

        _nodes = new FrameStorage(device, "SmokeNodes", SmokeTrails.Capacity * Marshal.SizeOf<GpuSmokeNode>());
        _order = new FrameStorage(device, "SmokeOrder", 2 * SmokeTrails.Capacity * sizeof(int));

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);
            _nodes.Bind(i, _sets[i], 1);
            _order.Bind(i, _sets[i], 2);

        }

        WriteDepth();

        _layout = device.CreatePipelineLayout([frames.SetLayout, _setLayout], [], null);

        // As for puffs, alpha falls by the square of the opacity: a veil too thin to see must not count as smoke.
        var attachment = new VkPipelineColorBlendAttachmentState {

            BlendEnable = true,
            SrcColorBlendFactor = VkBlendFactor.One,
            DstColorBlendFactor = VkBlendFactor.SrcAlpha,
            ColorBlendOp = VkBlendOp.Add,
            SrcAlphaBlendFactor = VkBlendFactor.OneMinusSrcAlpha,
            DstAlphaBlendFactor = VkBlendFactor.SrcAlpha,
            AlphaBlendOp = VkBlendOp.Add,
            ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit,

        };

        var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &attachment };

        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,
            VertexShader = "smoke.vert",
            FragmentShader = "smoke.frag",
            Cull = VkCullModeFlags.FrontBit,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        FrontPass = new Front(this);

    }

    public string Name => "Smoke beyond exhaust";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public IRenderPass FrontPass { get; }

    public void OnResize(VkExtent2D extent) => WriteDepth();

    public void Upload(in FrameContext frame) {

        var order = _order.AsSpan<int>(frame.FrameIndex);

        _counts[frame.FrameIndex] = new int2(_trails.BehindCount, _trails.FrontCount);
        _trails.Nodes.CopyTo(_nodes.AsSpan<GpuSmokeNode>(frame.FrameIndex));
        _trails.Behind.CopyTo(order);
        _trails.Front.CopyTo(order[_trails.BehindCount..]);

    }

    public void Record(in FrameContext frame) => Draw(frame, 0, _counts[frame.FrameIndex].X);

    private void Draw(in FrameContext frame, int first, int count) {

        if (count == 0) {

            return;

        }

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _sets[frame.FrameIndex], []);
        cmd.Draw(36, count, 0, first);

    }

    private void WriteDepth() {

        foreach (var set in _sets) {

            Descriptors.WriteImage(_device, set, 0, _target.DepthView, _sampler, VkImageLayout.DepthStencilReadOnlyOptimal);

        }

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _nodes.Dispose();
        _order.Dispose();
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

    private sealed class Front(SmokeTrailRenderer owner) : IRenderPass {

        public string Name => "Smoke before exhaust";

        public RenderStage Stage => RenderStage.Transparent;

        public bool Enabled { get => owner.Enabled; set => owner.Enabled = value; }

        public void Record(in FrameContext frame) => owner.Draw(frame, owner._counts[frame.FrameIndex].X, owner._counts[frame.FrameIndex].Y);

        public void Dispose() { }

    }

}
