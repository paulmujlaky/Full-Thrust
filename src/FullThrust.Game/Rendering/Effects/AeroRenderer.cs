using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Effects;
using FullThrust.Game.Rendering.Exhaust;

namespace FullThrust.Game.Rendering.Effects;

// Raymarches the cloud air forms round fast vessels: one box for each place it forms at, drawn by its back faces so that the eye may be within it.
public sealed class AeroRenderer : IRenderPass, IFrameUploader, IResizeListener {

    // Corners of a box as one strip.
    private const int BoxVertices = 14;

    private static readonly int VaporBytes = Marshal.SizeOf<GpuVapor>();

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly AeroSystem _aero;
    private readonly int _steps;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly int[] _counts = new int[Renderer.FramesInFlight];

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public unsafe AeroRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, AeroSystem aero, PlumeQuality quality) {

        _device = device;
        _target = target;
        _aero = aero;
        _steps = quality switch {

            PlumeQuality.High => 22,
            PlumeQuality.Medium => 14,
            _ => 9,

        };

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

        var size = new ByteSize((nuint)(AeroSystem.MaxVolumes * VaporBytes));

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = $"Vapors{i}",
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

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<float4>() },

        ], null);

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
            VertexShader = "vapor.vert",
            FragmentShader = "vapor.frag",
            InputAssembly = &strip,
            Cull = VkCullModeFlags.FrontBit,
            Depth = DepthMode.None,
            Blend = &blend,

        });

    }

    public string Name => "Vapour";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public void OnResize(VkExtent2D extent) => WriteDepth();

    public void Upload(in FrameContext frame) {

        _counts[frame.FrameIndex] = _aero.VolumeCount;
        _aero.Volumes.CopyTo(_mapped[frame.FrameIndex].AsSpan<GpuVapor>());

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
        cmd.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, new float4(_steps, 0, 0, 0));
        cmd.Draw(BoxVertices, count, 0, 0);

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

}
