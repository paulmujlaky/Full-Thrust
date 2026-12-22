using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Space;

namespace FullThrust.Game.Rendering.Weather;

[StructLayout(LayoutKind.Sequential)]
public struct LightningVertex {

    public float3 Position;
    public float Side;

    public float3 Tangent;
    public float HalfWidth;

    public float4 Color;

    // x along (0..1), y segment micro-crackle seed, z branch taper (0 trunk .. 1 fine tip), w end-cap extend (-1 start, +1 end).
    public float4 Detail;

}

[StructLayout(LayoutKind.Sequential)]
public struct LightningPush {

    public float4 Params;

}

public sealed class LightningPass : IRenderPass, IFrameUploader {

    private const int MaxSegments = LightningModel.MaxBolts * LightningBolt.MaxSegments;
    private const int MaxVertices = MaxSegments * 4;
    private const int MaxIndices = MaxSegments * 6;

    private readonly DeviceEx _device;
    private readonly FloatingOrigin _origin;
    private readonly WeatherSystem _weather;

    private readonly BufferEx[] _vertexBuffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _vertexMapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly BufferEx _indexBuffer;
    private readonly int[] _indexCounts = new int[Renderer.FramesInFlight];

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public unsafe LightningPass(DeviceEx device, ShaderLibrary shaders, HdrTarget target, VkDescriptorSetLayout frameLayout, FloatingOrigin origin, WeatherSystem weather) {

        _device = device;
        _origin = origin;
        _weather = weather;

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _vertexBuffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = $"LightningVertices{i}",
                BufferSize = ByteSize.Of<LightningVertex>(MaxVertices),
                BufferUsage = VkBufferUsageFlags.VertexBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _vertexMapped[i] = _vertexBuffers[i].Map();

        }

        _indexBuffer = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "LightningIndices",
            BufferSize = ByteSize.Of<uint>(MaxIndices),
            BufferUsage = VkBufferUsageFlags.IndexBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        using (var mapped = _indexBuffer.Map()) {

            var indices = mapped.AsSpan<uint>();

            for (var s = 0; s < MaxSegments; s++) {

                var v = (uint)(s * 4);
                var idx = s * 6;

                indices[idx] = v;
                indices[idx + 1] = v + 1;
                indices[idx + 2] = v + 2;
                indices[idx + 3] = v + 2;
                indices[idx + 4] = v + 1;
                indices[idx + 5] = v + 3;

            }

        }

        _layout = device.CreatePipelineLayout([frameLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<LightningPush>() },

        ], null);

        var vertexInput = new VertexInput(1, 4)
            .AddBinding<LightningVertex>(0, VkVertexInputRate.Vertex)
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

        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,
            VertexShader = "lightning.vert",
            FragmentShader = "lightning.frag",
            VertexInput = vertexInput,
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.TestOnly,
            Blend = &blend,

        });

    }

    public string Name => "Lightning";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public void Upload(in FrameContext frame) {

        var bolts = _weather.Lightning.ActiveBolts;

        if (bolts.Count == 0) {

            _indexCounts[frame.FrameIndex] = 0;

            return;

        }

        var vertices = _vertexMapped[frame.FrameIndex].AsSpan<LightningVertex>();
        var segCount = 0;

        for (var b = 0; b < bolts.Count; b++) {

            var bolt = bolts[b];
            var flash = bolt.EvaluateFlash(_weather.Time, out var leaderProgress, out var branchFade) * (1 - _weather.LightningDistance);

            if (flash <= 0.01f) {

                continue;

            }

            var segments = bolt.Segments;

            for (var s = 0; s < segments.Length && segCount < MaxSegments; s++) {

                var seg = segments[s];

                // Progressive downward/outward strike animation: hide segments ahead of the descending stepped leader.
                if (seg.StartProgress > leaderProgress) {

                    continue;

                }

                var start = _weather.BoltPointToLocal(bolt, seg.Start);
                var rawEnd = _weather.BoltPointToLocal(bolt, seg.End);
                var segSpan = MathF.Max(seg.EndProgress - seg.StartProgress, 1e-4f);
                var frac = Math.Clamp((leaderProgress - seg.StartProgress) / segSpan, 0.0f, 1.0f);
                var end = float3.Lerp(start, rawEnd, frac);
                var delta = end - start;
                var lenSq = delta.LengthSquared();

                if (lenSq < 1e-4f) {

                    continue;

                }

                var tangent = delta / MathF.Sqrt(lenSq);
                var branchDim = seg.BranchLevel == 0 ? 1.0f : branchFade;

                // Brighten the active stepped-leader tip as it races downward before impact.
                var tipBoost = leaderProgress < 0.99f && frac < 0.99f ? 1.85f : 1.0f;
                var intensity = flash * seg.Intensity * branchDim * tipBoost;
                var color = new float4(bolt.CoronaColor, intensity);
                var width = seg.Width;
                var branchNorm = Math.Clamp(seg.BranchLevel / 3.0f, 0.0f, 1.0f);
                var v = segCount * 4;

                vertices[v] = new LightningVertex { Position = start, Side = -1.0f, Tangent = tangent, HalfWidth = width, Color = color, Detail = new float4(0.0f, seg.Seed, branchNorm, -1.0f) };
                vertices[v + 1] = new LightningVertex { Position = start, Side = 1.0f, Tangent = tangent, HalfWidth = width, Color = color, Detail = new float4(0.0f, seg.Seed, branchNorm, -1.0f) };
                vertices[v + 2] = new LightningVertex { Position = end, Side = -1.0f, Tangent = tangent, HalfWidth = width * 0.94f, Color = color, Detail = new float4(frac, seg.Seed, branchNorm, 1.0f) };
                vertices[v + 3] = new LightningVertex { Position = end, Side = 1.0f, Tangent = tangent, HalfWidth = width * 0.94f, Color = color, Detail = new float4(frac, seg.Seed, branchNorm, 1.0f) };

                segCount++;

            }

        }

        _indexCounts[frame.FrameIndex] = segCount * 6;

    }

    public void Record(in FrameContext frame) {

        var count = _indexCounts[frame.FrameIndex];

        if (count == 0) {

            return;

        }

        var cmd = frame.CommandBuffer;
        var pixel = 2.0f / (MathF.Abs(frame.Projection.Y.Y) * frame.Extent.Height);

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, new LightningPush { Params = new float4(pixel, 1.0f, 0, 0) });
        cmd.BindVertexBuffer(0, _vertexBuffers[frame.FrameIndex].VkBuffer);
        cmd.BindIndexBuffer(_indexBuffer.VkBuffer, ByteSize.Zero, VkIndexType.UInt32);
        cmd.DrawIndexed(count, 1, 0, 0, 0);

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _indexBuffer.Dispose();

        for (var i = 0; i < _vertexBuffers.Length; i++) {

            _vertexMapped[i].Dispose();
            _vertexBuffers[i].Dispose();

        }

    }

}
