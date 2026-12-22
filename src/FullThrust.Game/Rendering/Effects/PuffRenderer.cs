using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Effects;

namespace FullThrust.Game.Rendering.Effects;

// Soft lit sprites for dust, steam, vapor and ice. This pass draws those behind the exhaust; FrontPass, added after the plumes, the rest.
public sealed class PuffRenderer : IRenderPass, IFrameUploader, IResizeListener {

    private static readonly int PuffBytes = Marshal.SizeOf<GpuPuff>();

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly PuffSystem _puffs;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly int2[] _counts = new int2[Renderer.FramesInFlight];

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public unsafe PuffRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, PuffSystem puffs) {

        _device = device;
        _target = target;
        _puffs = puffs;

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

        ]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight },

        ]);

        var size = new ByteSize((nuint)(PuffSystem.Capacity * PuffBytes));

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = $"Puffs{i}",
                BufferSize = size,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();
            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);

            Descriptors.WriteStorageBuffer(device, _sets[i], 1, _buffers[i].VkBuffer, size);

        }

        WriteDepth();

        _layout = device.CreatePipelineLayout([frames.SetLayout, _setLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit, Offset = ByteSize.Zero, Size = ByteSize.Of<float4>() },

        ], null);

        // Alpha falls by the square of a puff's opacity: vapour too thin to see must not count as smoke.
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
        var strip = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleStrip };

        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,
            VertexShader = "puff.vert",
            FragmentShader = "puff.frag",
            InputAssembly = &strip,
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        FrontPass = new Front(this);

    }

    public string Name => "Puffs behind exhaust";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public IRenderPass FrontPass { get; }

    public void OnResize(VkExtent2D extent) => WriteDepth();

    public void Upload(in FrameContext frame) {

        var target = _mapped[frame.FrameIndex].AsSpan<GpuPuff>();

        _counts[frame.FrameIndex] = new int2(_puffs.BehindCount, _puffs.FrontCount);
        _puffs.Behind.CopyTo(target);
        _puffs.Front.CopyTo(target[_puffs.BehindCount..]);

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
        cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit, ByteSize.Zero, new float4(first, 0, 0, 0));
        cmd.Draw(4, count, 0, 0);

    }

    private void WriteDepth() {

        foreach (var set in _sets) {

            Descriptors.WriteImage(_device, set, 0, _target.DepthView, _sampler, VkImageLayout.DepthStencilReadOnlyOptimal);

        }

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();

        }

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

    private sealed class Front(PuffRenderer owner) : IRenderPass {

        public string Name => "Puffs before exhaust";

        public RenderStage Stage => RenderStage.Transparent;

        public bool Enabled { get => owner.Enabled; set => owner.Enabled = value; }

        public void Record(in FrameContext frame) => owner.Draw(frame, owner._counts[frame.FrameIndex].X, owner._counts[frame.FrameIndex].Y);

        public void Dispose() { }

    }

}
