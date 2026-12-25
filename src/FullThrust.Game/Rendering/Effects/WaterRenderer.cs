using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Game.Flight.Effects;

namespace FullThrust.Game.Rendering.Effects;

// Mirrors WaterJet in Shaders/water_common.glsl.
[StructLayout(LayoutKind.Sequential)]
public struct WaterJet {

    public float4 Place;
    public float4 Speed;
    public float4 Feed;

}

[InlineArray(Samples)]
public struct WaterHistory {

    public const int Samples = 64;

    private float4 _element;

}

// Mirrors the head of Water in Shaders/water_common.glsl (std430).
[StructLayout(LayoutKind.Sequential)]
public struct WaterHeader {

    public float4 Center;
    public float4 Turn;
    public float4 State;
    public float4 Wind;
    public TrenchBed Bed;
    public WaterHistory History;

}

// The water thrown over the nearest launch pad: sheets that tear as they fall and the drops they break into. This pass draws what lies behind the exhaust; FrontPass, added after the plumes, the rest.
public sealed class WaterRenderer : IRenderPass, IFrameUploader, IResizeListener, IFrameUniformsWriter {

    private const int MaxJets = 64;

    // Mirrored in Shaders/water_common.glsl and Shaders/water.vert.
    private const double Sample = 0.0625;
    private const int SheetVertices = 8 * 30 * 6;
    private const int Layers = 3;
    private const int DropsPerJet = 190;

    // Systems whose pressure fits beside the exhaust's.
    private const int MaxSystems = 3;

    private static readonly int HeaderBytes = Marshal.SizeOf<WaterHeader>();
    private static readonly int JetBytes = Marshal.SizeOf<WaterJet>();

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly PuffSystem _puffs;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly int[] _jets = new int[Renderer.FramesInFlight];

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    private WaterHistory _history;
    private LaunchPad? _pad;
    private double _sampled;

    public unsafe WaterRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, PuffSystem puffs) {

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

            Descriptors.Binding(0, VkDescriptorType.StorageBuffer, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = Renderer.FramesInFlight },

        ]);

        var size = new ByteSize((nuint)(HeaderBytes + MaxJets * JetBytes));

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = $"PadWater{i}",
                BufferSize = size,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();
            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);

            Descriptors.WriteStorageBuffer(device, _sets[i], 0, _buffers[i].VkBuffer, size);

        }

        WriteDepth();

        _layout = device.CreatePipelineLayout([frames.SetLayout, _setLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<float4>() },

        ], null);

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
            VertexShader = "water.vert",
            FragmentShader = "water.frag",
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        FrontPass = new Front(this);

    }

    public string Name => "Pad water behind exhaust";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public IRenderPass FrontPass { get; }

    // What the water has done to the ground, for the shaders that draw it.
    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        var pad = enabled ? _puffs.PadSteam.Pad : null;

        uniforms.PadPlace = pad is { Wetness: > 0 } ? new float4(_puffs.PadFrame.Center, (float)pad.Spread) : float4.Zero;
        uniforms.PadWater = pad is null ? float4.Zero : new float4((float)pad.Wetness, (float)pad.Runoff, 0, 0);

    }

    public void OnResize(VkExtent2D extent) => WriteDepth();

    public void Upload(in FrameContext frame) {

        _jets[frame.FrameIndex] = 0;

        if (_puffs.PadSteam.Pad is not { } pad) {

            _pad = null;

            return;

        }

        Remember(pad);

        if (!Runs(pad)) {

            return;

        }

        var bytes = _mapped[frame.FrameIndex].AsSpan<byte>();
        var jets = MemoryMarshal.Cast<byte, WaterJet>(bytes[HeaderBytes..]);
        var (center, turn) = _puffs.PadFrame;
        var count = 0;

        for (var s = 0; s < pad.Data.Water.Count && s < MaxSystems; s++) {

            var system = pad.Data.Water[s];

            foreach (var jet in system.Jets) {

                if (count == MaxJets) {

                    break;

                }

                jets[count] = new WaterJet {

                    Place = new float4(SpaceMath.ToFloat(LaunchPad.Vector(jet.Position)), (float)jet.HalfWidth),
                    Speed = new float4(SpaceMath.ToFloat(LaunchPad.Vector(jet.Velocity)), (float)system.Shape),
                    Feed = new float4(s, count * 0.618f % 1, 0, 0),

                };

                count++;

            }

        }

        MemoryMarshal.Write(bytes, new WaterHeader {

            Center = new float4(center, _puffs.Seconds),
            Turn = new float4(turn.X, turn.Y, turn.Z, turn.W),
            State = new float4((float)_puffs.BlastOn(pad), (float)(_puffs.Seconds - _sampled), (float)pad.Data.Trench!.Rim, count),
            Wind = new float4(floatQuat.Conjugate(turn) * _puffs.Wind, 0),
            Bed = TrenchBed.Of(pad),
            History = _history,

        });

        _jets[frame.FrameIndex] = count;

    }

    public void Record(in FrameContext frame) => Draw(frame, 0);

    private void Draw(in FrameContext frame, float before) {

        var jets = _jets[frame.FrameIndex];

        if (jets == 0) {

            return;

        }

        const VkShaderStageFlags Both = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _sets[frame.FrameIndex], []);
        cmd.PushConstants(_layout, Both, ByteSize.Zero, new float4(0, before, 0, 0));
        cmd.Draw(SheetVertices, jets * Layers, 0, 0);
        cmd.PushConstants(_layout, Both, ByteSize.Zero, new float4(1, before, 0, 0));
        cmd.Draw(6, jets * DropsPerJet, 0, 0);

    }

    private bool Runs(LaunchPad pad) {

        for (var i = 0; i < WaterHistory.Samples; i++) {

            if (_history[i].X + _history[i].Y + _history[i].Z > 0.01f) {

                return true;

            }

        }

        return pad.Flow() > 0.01;

    }

    // Keeps what the nozzles threw these last seconds, as that is what still hangs in the air.
    private void Remember(LaunchPad pad) {

        var now = _puffs.Seconds;
        var steps = (int)Math.Floor((now - _sampled) / Sample);

        if (pad != _pad || steps < 0 || steps > WaterHistory.Samples) {

            _pad = pad;
            _sampled = now;

            for (var i = 0; i < WaterHistory.Samples; i++) {

                _history[i] = Pressure(pad, now);

            }

            return;

        }

        if (steps > 0) {

            Span<float4> samples = _history;

            samples[..^steps].CopyTo(samples[steps..]);
            _sampled += steps * Sample;

            for (var i = 0; i < steps; i++) {

                samples[i] = Pressure(pad, _sampled - i * Sample);

            }

        }

    }

    private float4 Pressure(LaunchPad pad, double time) {

        var pressure = new float4(0, 0, 0, (float)Math.Min(_puffs.BlastOn(pad), 1));

        for (var i = 0; i < pad.Data.Water.Count && i < MaxSystems; i++) {

            // Air is driven out of the pipes ahead of the water, so it coughs until they run full.
            var flow = pad.Flow(i);
            var cough = Math.Max(Math.Sin(time * 9.1 + i * 2.3) * 0.6 + Math.Sin(time * 23.7 + i) * 0.4, 0) * Math.Clamp(1.2 - flow * 1.5, 0, 1);

            pressure[i] = (float)(flow * (1 - 0.75 * cough));

        }

        return pressure;

    }

    private void WriteDepth() {

        foreach (var set in _sets) {

            Descriptors.WriteImage(_device, set, 1, _target.DepthView, _sampler, VkImageLayout.DepthStencilReadOnlyOptimal);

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

    private sealed class Front(WaterRenderer owner) : IRenderPass {

        public string Name => "Pad water before exhaust";

        public RenderStage Stage => RenderStage.Transparent;

        public bool Enabled { get => owner.Enabled; set => owner.Enabled = value; }

        public void Record(in FrameContext frame) => owner.Draw(frame, 1);

        public void Dispose() { }

    }

}
