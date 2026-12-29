using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Effects;

namespace FullThrust.Game.Rendering.Effects;

// Small and distant fires, each marched through on its own.
public sealed class BlazeRenderer : IRenderPass, IFrameUploader, IResizeListener, IFrameUniformsWriter {

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly BlazeSystem _blazes;

    private readonly FrameStorage _storage;
    private readonly int[] _counts = new int[Renderer.FramesInFlight];

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public unsafe BlazeRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, BlazeSystem blazes) {

        _device = device;
        _target = target;
        _blazes = blazes;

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

        _storage = new FrameStorage(device, "Blazes", BlazeSystem.Capacity * Marshal.SizeOf<GpuBlaze>());

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);
            _storage.Bind(i, _sets[i], 1);

        }

        WriteDepth();

        _layout = device.CreatePipelineLayout([frames.SetLayout, _setLayout], [], null);

        var attachment = new VkPipelineColorBlendAttachmentState {

            BlendEnable = true,
            SrcColorBlendFactor = VkBlendFactor.One,
            DstColorBlendFactor = VkBlendFactor.SrcAlpha,
            ColorBlendOp = VkBlendOp.Add,
            SrcAlphaBlendFactor = VkBlendFactor.Zero,
            DstAlphaBlendFactor = VkBlendFactor.SrcAlpha,
            AlphaBlendOp = VkBlendOp.Add,
            ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit,

        };

        var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &attachment };
        var strip = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleStrip };

        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,
            VertexShader = "blaze.vert",
            FragmentShader = "blaze.frag",
            InputAssembly = &strip,
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

    }

    public string Name => "Blazes";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public void OnResize(VkExtent2D extent) => WriteDepth();

    public void Fill(ref FrameUniforms uniforms, bool enabled) => _blazes.Fill(ref uniforms);

    public void Upload(in FrameContext frame) {

        var target = _storage.AsSpan<GpuBlaze>(frame.FrameIndex);

        _counts[frame.FrameIndex] = _blazes.Count;
        _blazes.Blazes.CopyTo(target);

    }

    public void Record(in FrameContext frame) {

        var count = _counts[frame.FrameIndex];

        if (count == 0) {

            return;

        }

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _sets[frame.FrameIndex], []);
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
        _storage.Dispose();
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }


}
