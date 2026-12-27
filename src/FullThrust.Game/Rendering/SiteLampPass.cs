using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Scene;

namespace FullThrust.Game.Rendering;

// One lamp, drawn as an instance. Mirrors the inputs of Shaders/site_lamp.vert.
[StructLayout(LayoutKind.Sequential)]
public struct SiteLampInstance {

    // xyz in its set's frame, w candela.
    public float4 Place;

    // w degrees under which it is seen red, 0 for never.
    public float4 Color;

    // xyz where its beam points, w how tight it is.
    public float4 Facing;

    // x share of its light outside the beam, y metres across.
    public float4 Shape;

}

[StructLayout(LayoutKind.Sequential)]
public struct SiteLampPush {

    // Quaternion of the set's frame, then its middle relative to the render origin and the share it is lit by.
    public float4 Turn;
    public float4 Center;

}

// Draws lit lamps as points no smaller than a pixel that keep their light, so that they hold steady from any distance.
public sealed class SiteLampPass : IRenderPass {

    private readonly DeviceEx _device;
    private readonly SiteLamps _lamps;

    private readonly BufferEx _buffer;
    private readonly (int First, int Count)[] _ranges;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public unsafe SiteLampPass(DeviceEx device, ShaderLibrary shaders, HdrTarget target, VkDescriptorSetLayout frameLayout, SiteLamps lamps) {

        _device = device;
        _lamps = lamps;
        _ranges = new (int, int)[lamps.Sets.Count];

        var total = lamps.Sets.Sum(s => s.Lamps.Count);

        _buffer = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "SiteLamps",
            BufferSize = ByteSize.Of<SiteLampInstance>(Math.Max(total, 1)),
            BufferUsage = VkBufferUsageFlags.VertexBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        using (var mapped = _buffer.Map()) {

            var instances = mapped.AsSpan<SiteLampInstance>();
            var at = 0;

            for (var i = 0; i < _ranges.Length; i++) {

                _ranges[i] = (at, lamps.Sets[i].Lamps.Count);

                foreach (var lamp in lamps.Sets[i].Lamps) {

                    instances[at++] = new SiteLampInstance {

                        Place = new float4((float)lamp.Place.X, (float)lamp.Place.Y, (float)lamp.Place.Z, lamp.Candela),
                        Color = new float4(lamp.Color, lamp.Glide),
                        Facing = new float4((float)lamp.Facing.X, (float)lamp.Facing.Y, (float)lamp.Facing.Z, lamp.Focus),
                        Shape = new float4(lamp.Spill, lamp.Size, 0, 0),

                    };

                }

            }

        }

        _layout = device.CreatePipelineLayout([frameLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit, Offset = ByteSize.Zero, Size = ByteSize.Of<SiteLampPush>() },

        ], null);

        var input = new VertexInput(1, 4)
            .AddBinding<SiteLampInstance>(0, VkVertexInputRate.Instance)
            .AddAttribute(0, 0, VkFormat.R32G32B32A32SFloat, ByteSize.Zero)
            .AddAttribute(1, 0, VkFormat.R32G32B32A32SFloat, new ByteSize(16))
            .AddAttribute(2, 0, VkFormat.R32G32B32A32SFloat, new ByteSize(32))
            .AddAttribute(3, 0, VkFormat.R32G32B32A32SFloat, new ByteSize(48));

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

            VertexShader = "site_lamp.vert",
            FragmentShader = "site_lamp.frag",
            VertexInput = input,

            InputAssembly = &assembly,
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.TestOnly,
            Blend = &blend,

        });

    }

    public string Name => "Site lamps";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public void Record(in FrameContext frame) {

        if (_lamps.Lit.Count == 0) {

            return;

        }

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindVertexBuffer(0, _buffer.VkBuffer);

        foreach (var (set, center, turn, share) in _lamps.Lit) {

            var (first, count) = _ranges[set];

            cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit, ByteSize.Zero, new SiteLampPush { Turn = new float4((float)turn.X, (float)turn.Y, (float)turn.Z, (float)turn.W), Center = new float4(center, share) });
            cmd.Draw(4, count, 0, first);

        }

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _buffer.Dispose();

    }

}
