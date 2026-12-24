using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Game.Rendering.Weather;

// One segment of a channel, drawn as an instance. Mirrors the inputs of Shaders/lightning.vert.
[StructLayout(LayoutKind.Sequential)]
public struct LightningInstance {

    // xyz render-local, w half width in metres.
    public float4 Start;

    // xyz render-local, w brightness.
    public float4 End;

    // x strength of the glow round it.
    public float4 Shape;

}

// Draws the channels of flashes where they leave the cloud.
public sealed class LightningPass : IRenderPass, IFrameUploader {

    private const int Capacity = FlashVectors.Count * LightningFlash.MaxSegments;

    private readonly DeviceEx _device;
    private readonly WeatherSystem _weather;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly int[] _counts = new int[Renderer.FramesInFlight];

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public unsafe LightningPass(DeviceEx device, ShaderLibrary shaders, HdrTarget target, VkDescriptorSetLayout frameLayout, WeatherSystem weather) {

        _device = device;
        _weather = weather;

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "Lightning",
                BufferSize = ByteSize.Of<LightningInstance>(Capacity),
                BufferUsage = VkBufferUsageFlags.VertexBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();

        }

        _layout = device.CreatePipelineLayout([frameLayout], [], null);

        var input = new VertexInput(1, 3)
            .AddBinding<LightningInstance>(0, VkVertexInputRate.Instance)
            .AddAttribute(0, 0, VkFormat.R32G32B32A32SFloat, ByteSize.Zero)
            .AddAttribute(1, 0, VkFormat.R32G32B32A32SFloat, new ByteSize(16))
            .AddAttribute(2, 0, VkFormat.R32G32B32A32SFloat, new ByteSize(32));

        var attachment = new VkPipelineColorBlendAttachmentState {

            BlendEnable = true,

            SrcColorBlendFactor = VkBlendFactor.One,
            DstColorBlendFactor = VkBlendFactor.One,
            ColorBlendOp = VkBlendOp.Add,

            SrcAlphaBlendFactor = VkBlendFactor.Zero,
            DstAlphaBlendFactor = VkBlendFactor.One,
            AlphaBlendOp = VkBlendOp.Add,

            ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit,

        };

        var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &attachment };

        var assembly = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleStrip };

        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,

            VertexShader = "lightning.vert",
            FragmentShader = "lightning.frag",
            VertexInput = input,

            InputAssembly = &assembly,
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.TestOnly,
            Blend = &blend,

        });

    }

    public string Name => "Lightning";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public void Upload(in FrameContext frame) {

        var instances = _mapped[frame.FrameIndex].AsSpan<LightningInstance>();
        var count = 0;
        var near = 1 - _weather.Aloft;

        foreach (var flash in _weather.Flashes) {

            var leader = flash.Leader(_weather.Time);
            var trunk = flash.Brightness(_weather.Time) * near;
            var fork = flash.Brightness(_weather.Time, fork: true) * near;

            if (Math.Max(trunk, fork) <= 0.01f) {

                continue;

            }

            foreach (var segment in flash.Segments) {

                // Not reached by the leader yet.
                if (segment.StartProgress > leader || count == Capacity) {

                    continue;

                }

                instances[count++] = new LightningInstance {

                    Start = new float4(_weather.ToLocal(segment.Start), segment.Width),
                    End = new float4(_weather.ToLocal(segment.End), segment.Brightness * (segment.Fork == 0 ? trunk : fork)),
                    Shape = new float4(segment.Fork == 0 ? 1 : 0.4f, 0, 0, 0),

                };

            }

        }

        _counts[frame.FrameIndex] = count;

    }

    public void Record(in FrameContext frame) {

        var count = _counts[frame.FrameIndex];

        if (count == 0) {

            return;

        }

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindVertexBuffer(0, _buffers[frame.FrameIndex].VkBuffer);
        cmd.Draw(4, count, 0, 0);

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);

        for (var i = 0; i < _buffers.Length; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();

        }

    }

}
