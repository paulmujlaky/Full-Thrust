using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Flight;
using FullThrust.Game.Flight.Effects;

namespace FullThrust.Game.Rendering.Effects;

[InlineArray(Knots)]
public struct TrenchBed {

    public const int Knots = 12;

    private float4 _element;

    // Distance from the ridge and height of each knot, the last one repeated.
    public static TrenchBed Of(LaunchPad pad) {

        var bed = new TrenchBed();
        var profile = pad.Data.Trench!.Profile;
        var run = 0.0;

        for (var i = 0; i < Knots; i++) {

            var knot = profile[Math.Min(i, profile.Count - 1)];
            var last = profile[Math.Clamp(i - 1, 0, profile.Count - 1)];

            run += double.Hypot(knot[0] - last[0], knot[1] - last[1]);
            bed[i] = new float4((float)knot[0], (float)knot[1], (float)run, 0);

        }

        return bed;

    }

}

// Mirrors SteamHeader in Shaders/steam_common.glsl (std430).
[StructLayout(LayoutKind.Sequential)]
public struct SteamHeader {

    public float4 Center;
    public float4 Turn;
    public float4 State;
    public TrenchBed Bed;

}

// Marches the steam about the nearest launch pad at half size, in two parts that are laid under the exhaust and over it.
public sealed class SteamRenderer : IRenderPass, IFrameUploader, IResizeListener {

    private const int GroupSize = 8;
    private const int CellGroupSize = 4;

    // Exhaust on the pad too weak to show fire.
    private const double FaintestBlast = 0.03;

    private static readonly int HeaderBytes = Marshal.SizeOf<SteamHeader>();
    private static readonly int2[] Places = [new(0, 0), new(1, 1), new(1, 0), new(0, 1)];

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly PuffSystem _puffs;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly bool[] _shown = new bool[Renderer.FramesInFlight];

    private readonly VkSampler _linear;
    private readonly VkSampler _nearest;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly ComputeKernel _grid;
    private readonly ComputeKernel _march;
    private readonly RenderTexture _body;
    private readonly RenderTexture _flow;
    private readonly RenderTexture _glow;
    private readonly RenderTexture _beyond;
    private readonly RenderTexture _before;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _composite;

    private int _place;

    public unsafe SteamRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, PuffSystem puffs) {

        _device = device;
        _target = target;
        _puffs = puffs;
        _linear = Sampler(VkFilter.Linear);
        _nearest = Sampler(VkFilter.Nearest);

        const VkShaderStageFlags Both = VkShaderStageFlags.ComputeBit | VkShaderStageFlags.FragmentBit;

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.StorageBuffer, Both),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(3, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, Both),
            Descriptors.Binding(5, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(6, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(7, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(8, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(9, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(10, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(11, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 6 * Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 5 * Renderer.FramesInFlight },

        ]);

        _body = Cells("SteamBody");
        _flow = Cells("SteamFlow");
        _glow = Cells("SteamGlow");
        _beyond = new RenderTexture(device, "SteamBeyond", HdrTarget.ColorFormat, Half(target.Extent.Width), Half(target.Extent.Height));
        _before = new RenderTexture(device, "SteamBefore", HdrTarget.ColorFormat, Half(target.Extent.Width), Half(target.Extent.Height));

        var size = new ByteSize((nuint)(HeaderBytes + SteamGrid.Count * Marshal.SizeOf<SteamCell>()));

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = $"PadSteam{i}",
                BufferSize = size,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();
            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);

            Descriptors.WriteStorageBuffer(device, _sets[i], 0, _buffers[i].VkBuffer, size);
            Descriptors.WriteImage(device, _sets[i], 1, _body.View, _linear, VkImageLayout.General);
            Descriptors.WriteImage(device, _sets[i], 2, _flow.View, _linear, VkImageLayout.General);
            Descriptors.WriteImage(device, _sets[i], 3, _glow.View, _linear, VkImageLayout.General);
            Descriptors.WriteStorageImage(device, _sets[i], 7, _body.View);
            Descriptors.WriteStorageImage(device, _sets[i], 8, _flow.View);
            Descriptors.WriteStorageImage(device, _sets[i], 9, _glow.View);

        }

        WriteScreen();

        _grid = new ComputeKernel(device, shaders, "steam_grid.comp", frames.SetLayout, _setLayout, ByteSize.Zero);
        _march = new ComputeKernel(device, shaders, "steam_march.comp", frames.SetLayout, _setLayout, ByteSize.Zero);

        _layout = device.CreatePipelineLayout([frames.SetLayout, _setLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<float4>() },

        ], null);

        // Alpha holds how much of the scene still shows through, by which anti-aliasing and motion blur know smoke.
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

        _composite = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,
            VertexShader = "fullscreen.vert",
            FragmentShader = "steam_composite.frag",
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        BeyondPass = new Layer(this, "Pad steam behind exhaust", 0);
        BeforePass = new Layer(this, "Pad steam before exhaust", 1);

    }

    public string Name => "Pad steam";

    public RenderStage Stage => RenderStage.AfterOpaque;

    public bool Enabled { get; set; } = true;

    // Add them to the renderer either side of the exhaust.
    public IRenderPass BeyondPass { get; }

    public IRenderPass BeforePass { get; }

    private static int Half(int size) => (size + 1) / 2;

    public void OnResize(VkExtent2D extent) {

        _beyond.Resize(Half(extent.Width), Half(extent.Height));
        _before.Resize(Half(extent.Width), Half(extent.Height));

        WriteScreen();

    }

    public void Upload(in FrameContext frame) {

        var pad = _puffs.PadSteam.Pad;
        var blast = pad is null ? 0 : _puffs.BlastOn(pad);

        _shown[frame.FrameIndex] = pad is not null && (_puffs.PadSteam.Active || blast > FaintestBlast);

        if (pad is null || !_shown[frame.FrameIndex]) {

            return;

        }

        // A different pixel of each two by two every frame, for anti-aliasing to gather into the full picture.
        _place = (_place + 1) % Places.Length;

        var bytes = _mapped[frame.FrameIndex].AsSpan<byte>();
        var (center, turn) = _puffs.PadFrame;

        MemoryMarshal.Write(bytes, new SteamHeader {

            Center = new float4(center, _puffs.Seconds),
            Turn = new float4(turn.X, turn.Y, turn.Z, turn.W),
            State = new float4((float)blast, (float)pad.Boiling(), Places[_place].X, Places[_place].Y),
            Bed = TrenchBed.Of(pad),

        });

        _puffs.PadSteam.Cells.CopyTo(MemoryMarshal.Cast<byte, SteamCell>(bytes[HeaderBytes..]));

    }

    public void Record(in FrameContext frame) {

        if (!_shown[frame.FrameIndex]) {

            return;

        }

        var cmd = frame.CommandBuffer;
        var set = _sets[frame.FrameIndex];

        foreach (var image in (ReadOnlySpan<RenderTexture>)[_body, _flow, _glow, _beyond, _before]) {

            image.Prepare(cmd);

        }

        Barriers.ShadersToCompute(cmd);
        _grid.Dispatch(cmd, frame.FrameSet, set, ComputeKernel.Groups(SteamGrid.CellsX, CellGroupSize), ComputeKernel.Groups(SteamGrid.CellsY, CellGroupSize), ComputeKernel.Groups(SteamGrid.CellsZ, CellGroupSize));
        Barriers.ComputeToShaders(cmd);
        _march.Dispatch(cmd, frame.FrameSet, set, ComputeKernel.Groups(_before.Width, GroupSize), ComputeKernel.Groups(_before.Height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

    }

    private void Compose(in FrameContext frame, float layer) {

        if (!Enabled || !_shown[frame.FrameIndex]) {

            return;

        }

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _composite);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _sets[frame.FrameIndex], []);
        cmd.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, new float4(layer, 0, 0, 0));
        cmd.Draw(3, 1, 0, 0);

    }

    private RenderTexture Cells(string name) => new(_device, name, VkFormat.R16G16B16A16SFloat, SteamGrid.CellsX, SteamGrid.CellsY, SteamGrid.CellsZ);

    private VkSampler Sampler(VkFilter filter) => _device.CreateSampler(new VkSamplerCreateInfo {

        MagFilter = filter,
        MinFilter = filter,
        MipmapMode = VkSamplerMipmapMode.Nearest,
        AddressModeU = VkSamplerAddressMode.ClampToEdge,
        AddressModeV = VkSamplerAddressMode.ClampToEdge,
        AddressModeW = VkSamplerAddressMode.ClampToEdge,

    }, null);

    private void WriteScreen() {

        foreach (var set in _sets) {

            Descriptors.WriteImage(_device, set, 4, _target.DepthView, _nearest, VkImageLayout.DepthStencilReadOnlyOptimal);
            Descriptors.WriteStorageImage(_device, set, 5, _beyond.View);
            Descriptors.WriteStorageImage(_device, set, 6, _before.View);
            Descriptors.WriteImage(_device, set, 10, _beyond.View, _nearest, VkImageLayout.General);
            Descriptors.WriteImage(_device, set, 11, _before.View, _nearest, VkImageLayout.General);

        }

    }

    // The renderer disposes the two layers with its other passes.
    public void Dispose() {

        _device.DestroyPipeline(_composite, null);
        _device.DestroyPipelineLayout(_layout, null);
        _grid.Dispose();
        _march.Dispose();

        foreach (var image in (ReadOnlySpan<RenderTexture>)[_body, _flow, _glow, _beyond, _before]) {

            image.Dispose();

        }

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();

        }

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_linear, null);
        _device.DestroySampler(_nearest, null);

    }

    private sealed class Layer(SteamRenderer owner, string name, float layer) : IRenderPass {

        public string Name => name;

        public RenderStage Stage => RenderStage.Transparent;

        public bool Enabled { get; set; } = true;

        public void Record(in FrameContext frame) => owner.Compose(frame, layer);

        public void Dispose() { }

    }

}
