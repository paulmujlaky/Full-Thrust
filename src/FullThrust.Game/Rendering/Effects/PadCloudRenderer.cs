using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Flight;
using FullThrust.Game.Flight.Effects;
using FullThrust.Game.Rendering.Exhaust;

namespace FullThrust.Game.Rendering.Effects;

// The smoke, steam and water of a launch pad: moves the air over it as a fluid, marches that at half size in two parts laid under the exhaust and over it, and draws the gouts of its water.
public sealed class PadCloudRenderer : IRenderPass, IFrameUploader, IResizeListener {

    private const int CellGroup = 4;
    private const int ScreenGroup = 8;

    // Odd, so that the pressure ends where it is read from.
    private const int Relaxations = 9;

    // Mirrored in Shaders/pad_cloud_project.comp.
    private const float Gather = 0;
    private const float Relax = 1;
    private const float Correct = 2;

    private const VkShaderStageFlags Compute = VkShaderStageFlags.ComputeBit;
    private const VkShaderStageFlags Fragment = VkShaderStageFlags.FragmentBit;

    private static readonly int HeaderBytes = Marshal.SizeOf<PadHeader>();

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly PadCloud _cloud;
    private readonly int _gouts;

    private readonly FrameStorage _storage;
    private readonly LaunchPad?[] _solidOf = new LaunchPad?[Renderer.FramesInFlight];
    private uint[] _solid = [];
    private LaunchPad? _pad;

    private readonly bool[] _moved = new bool[Renderer.FramesInFlight];
    private readonly bool[] _shown = new bool[Renderer.FramesInFlight];
    private readonly bool[] _wet = new bool[Renderer.FramesInFlight];

    private readonly VkSampler _linear;
    private readonly VkSampler _nearest;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;

    // Two for each frame, which read one copy of the air and write the other.
    private readonly VkDescriptorSet[] _forth = new VkDescriptorSet[Renderer.FramesInFlight];
    private readonly VkDescriptorSet[] _back = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly RenderTexture[] _velocity;
    private readonly RenderTexture[] _smoke;
    private readonly RenderTexture[] _pressure;
    private readonly RenderTexture _shade;
    private readonly RenderTexture _glow;
    private readonly RenderTexture _beyond;
    private readonly RenderTexture _before;

    private readonly ComputeKernel _advect;
    private readonly ComputeKernel _project;
    private readonly ComputeKernel _light;
    private readonly ComputeKernel _march;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _composite;
    private readonly VkPipeline _water;

    public unsafe PadCloudRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, PadCloud cloud, PlumeQuality quality) {

        _device = device;
        _target = target;
        _cloud = cloud;
        _gouts = quality switch {

            PlumeQuality.High => 7000,
            PlumeQuality.Medium => 4500,
            _ => 2500,

        };

        _linear = Sampler(VkFilter.Linear);
        _nearest = Sampler(VkFilter.Nearest);

        const VkDescriptorType Sampled = VkDescriptorType.CombinedImageSampler;
        const VkDescriptorType Stored = VkDescriptorType.StorageImage;
        const VkShaderStageFlags Vertex = VkShaderStageFlags.VertexBit;

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.StorageBuffer, Compute | Vertex | Fragment),

            Descriptors.Binding(1, Sampled, Compute),
            Descriptors.Binding(2, Sampled, Compute | Vertex),
            Descriptors.Binding(3, Sampled, Compute),
            Descriptors.Binding(4, Stored, Compute),
            Descriptors.Binding(5, Stored, Compute),
            Descriptors.Binding(6, Stored, Compute),

            Descriptors.Binding(7, Sampled, Compute | Vertex),
            Descriptors.Binding(8, Sampled, Compute),
            Descriptors.Binding(9, Stored, Compute),
            Descriptors.Binding(10, Stored, Compute),

            Descriptors.Binding(11, Sampled, Compute | Fragment),
            Descriptors.Binding(12, Stored, Compute),
            Descriptors.Binding(13, Stored, Compute),
            Descriptors.Binding(14, Sampled, Fragment),
            Descriptors.Binding(15, Sampled, Fragment),

        ]);

        const int Sets = 2 * Renderer.FramesInFlight;

        _pool = Descriptors.CreatePool(device, Sets, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Sets },
            new VkDescriptorPoolSize { Type = Sampled, DescriptorCount = 8 * Sets },
            new VkDescriptorPoolSize { Type = Stored, DescriptorCount = 7 * Sets },

        ]);

        _velocity = [Cells("PadVelocityA"), Cells("PadVelocityB")];
        _smoke = [Cells("PadSmokeA"), Cells("PadSmokeB")];
        _pressure = [Cells("PadPressureA", VkFormat.R16G16SFloat), Cells("PadPressureB", VkFormat.R16G16SFloat)];
        _shade = Cells("PadShade", shrink: 2);
        _glow = Cells("PadGlow", shrink: 2);
        _beyond = new RenderTexture(device, "PadCloudBeyond", HdrTarget.ColorFormat, Half(target.Extent.Width), Half(target.Extent.Height));
        _before = new RenderTexture(device, "PadCloudBefore", HdrTarget.ColorFormat, Half(target.Extent.Width), Half(target.Extent.Height));

        _storage = new FrameStorage(device, "PadCloud", HeaderBytes + PadCloud.CellsX * PadCloud.CellsY * PadCloud.CellsZ / 8);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _forth[i] = Describe(i, 0);
            _back[i] = Describe(i, 1);

        }

        WriteScreen();

        _advect = new ComputeKernel(device, shaders, "pad_cloud_advect.comp", frames.SetLayout, _setLayout, ByteSize.Zero);
        _project = new ComputeKernel(device, shaders, "pad_cloud_project.comp", frames.SetLayout, _setLayout, ByteSize.Of<float4>());
        _light = new ComputeKernel(device, shaders, "pad_cloud_light.comp", frames.SetLayout, _setLayout, ByteSize.Zero);
        _march = new ComputeKernel(device, shaders, "pad_cloud_march.comp", frames.SetLayout, _setLayout, ByteSize.Zero);

        _layout = device.CreatePipelineLayout([frames.SetLayout, _setLayout], [

            new VkPushConstantRange { StageFlags = Fragment, Offset = ByteSize.Zero, Size = ByteSize.Of<float4>() },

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
        var strip = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleStrip };

        _composite = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,
            VertexShader = "fullscreen.vert",
            FragmentShader = "pad_cloud_composite.frag",
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        _water = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,
            VertexShader = "pad_water.vert",
            FragmentShader = "pad_water.frag",
            InputAssembly = &strip,
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        BeyondPass = new Layer(this, "Pad cloud behind exhaust", (in FrameContext frame) => Compose(frame, 0));
        BeforePass = new Layer(this, "Pad cloud before exhaust", (in FrameContext frame) => Compose(frame, 1));
        WaterPass = new Layer(this, "Pad water", DrawWater);

    }

    private delegate void Draw(in FrameContext frame);

    public string Name => "Pad cloud";

    public RenderStage Stage => RenderStage.AfterOpaque;

    public bool Enabled { get; set; } = true;

    // Add the first two to the renderer either side of the exhaust and the last after them.
    public IRenderPass BeyondPass { get; }

    public IRenderPass BeforePass { get; }

    public IRenderPass WaterPass { get; }

    private static int Half(int size) => (size + 1) / 2;

    public void OnResize(VkExtent2D extent) {

        _beyond.Resize(Half(extent.Width), Half(extent.Height));
        _before.Resize(Half(extent.Width), Half(extent.Height));

        WriteScreen();

    }

    public void Upload(in FrameContext frame) {

        var index = frame.FrameIndex;

        _moved[index] = _shown[index] = _wet[index] = false;

        if (!_cloud.Active || _cloud.Pad is not { } pad) {

            return;

        }

        if (_pad != pad) {

            _solid = PadCloud.SolidCells(pad);
            _pad = pad;

        }

        var bytes = _storage.AsSpan<byte>(index);

        if (_solidOf[index] != pad) {

            MemoryMarshal.AsBytes(_solid.AsSpan()).CopyTo(bytes[HeaderBytes..]);
            _solidOf[index] = pad;

        }

        var header = _cloud.Take(out _moved[index]);

        MemoryMarshal.Write(bytes, header);

        _shown[index] = Frustum.FromMatrix(frame.View * frame.Projection).Intersects(_cloud.Center, 0.5f * PadCloud.Size.Length() + 0.5f * PadCloud.Size.Y);
        _wet[index] = _shown[index] && _cloud.Wet;

    }

    public void Record(in FrameContext frame) {

        var index = frame.FrameIndex;

        if (!_moved[index] && !_shown[index]) {

            return;

        }

        var cmd = frame.CommandBuffer;

        foreach (var image in Images()) {

            image.Prepare(cmd);

        }

        ReadersToCompute(cmd);

        if (_moved[index]) {

            Move(cmd, frame.FrameSet, _forth[index], _back[index]);

        }

        if (!_shown[index]) {

            return;

        }

        _light.Dispatch(cmd, frame.FrameSet, _forth[index], Groups(PadCloud.CellsX / 2), Groups(PadCloud.CellsY / 2), Groups(PadCloud.CellsZ / 2));
        ComputeToReaders(cmd);
        _march.Dispatch(cmd, frame.FrameSet, _forth[index], ComputeKernel.Groups(_before.Width, ScreenGroup), ComputeKernel.Groups(_before.Height, ScreenGroup), 1);
        ComputeToReaders(cmd);

    }

    private void Move(CommandBuffer cmd, VkDescriptorSet frameSet, VkDescriptorSet forth, VkDescriptorSet back) {

        _advect.Dispatch(cmd, frameSet, forth, Groups(PadCloud.CellsX), Groups(PadCloud.CellsY), Groups(PadCloud.CellsZ));
        ComputeToReaders(cmd);
        Project(cmd, frameSet, back, Gather);

        for (var i = 0; i < Relaxations; i++) {

            Project(cmd, frameSet, i % 2 == 0 ? forth : back, Relax);

        }

        Project(cmd, frameSet, back, Correct);

    }

    private void Project(CommandBuffer cmd, VkDescriptorSet frameSet, VkDescriptorSet set, float part) {

        _project.Dispatch(cmd, frameSet, set, new float4(part, 0, 0, 0), Groups(PadCloud.CellsX), Groups(PadCloud.CellsY), Groups(PadCloud.CellsZ));
        ComputeToReaders(cmd);

    }

    private static int Groups(int cells) => ComputeKernel.Groups(cells, CellGroup);

    private void Compose(in FrameContext frame, float layer) {

        if (!_shown[frame.FrameIndex]) {

            return;

        }

        Bind(frame, _composite);
        frame.CommandBuffer.PushConstants(_layout, Fragment, ByteSize.Zero, new float4(layer, 0, 0, 0));
        frame.CommandBuffer.Draw(3, 1, 0, 0);

    }

    private void DrawWater(in FrameContext frame) {

        if (!_wet[frame.FrameIndex]) {

            return;

        }

        Bind(frame, _water);
        frame.CommandBuffer.Draw(4, _gouts, 0, 0);

    }

    private void Bind(in FrameContext frame, VkPipeline pipeline) {

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _forth[frame.FrameIndex], []);

    }

    // The vertices of the water read the air too, which the shared barriers leave out.
    private static void ComputeToReaders(CommandBuffer cmd) {

        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit },

        ], [], []);

    }

    private static void ReadersToCompute(CommandBuffer cmd) {

        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit },

        ], [], []);

    }

    private RenderTexture[] Images() => _images ??= [.. _velocity, .. _smoke, .. _pressure, _shade, _glow, _beyond, _before];

    private RenderTexture[]? _images;

    private RenderTexture Cells(string name, VkFormat format = VkFormat.R16G16B16A16SFloat, int shrink = 1) => new(_device, name, format, PadCloud.CellsX / shrink, PadCloud.CellsY / shrink, PadCloud.CellsZ / shrink);

    private VkSampler Sampler(VkFilter filter) => _device.CreateSampler(new VkSamplerCreateInfo {

        MagFilter = filter,
        MinFilter = filter,
        MipmapMode = VkSamplerMipmapMode.Nearest,
        AddressModeU = VkSamplerAddressMode.ClampToEdge,
        AddressModeV = VkSamplerAddressMode.ClampToEdge,
        AddressModeW = VkSamplerAddressMode.ClampToEdge,

    }, null);

    private VkDescriptorSet Describe(int frame, int from) {

        var set = Descriptors.Allocate(_device, _pool, _setLayout);
        var to = 1 - from;

        _storage.Bind(frame, set, 0);

        Descriptors.WriteImage(_device, set, 1, _velocity[from].View, _linear, VkImageLayout.General);
        Descriptors.WriteImage(_device, set, 2, _smoke[from].View, _linear, VkImageLayout.General);
        Descriptors.WriteImage(_device, set, 3, _pressure[from].View, _nearest, VkImageLayout.General);
        Descriptors.WriteStorageImage(_device, set, 4, _velocity[to].View);
        Descriptors.WriteStorageImage(_device, set, 5, _smoke[to].View);
        Descriptors.WriteStorageImage(_device, set, 6, _pressure[to].View);

        Descriptors.WriteImage(_device, set, 7, _shade.View, _linear, VkImageLayout.General);
        Descriptors.WriteImage(_device, set, 8, _glow.View, _linear, VkImageLayout.General);
        Descriptors.WriteStorageImage(_device, set, 9, _shade.View);
        Descriptors.WriteStorageImage(_device, set, 10, _glow.View);

        return set;

    }

    private void WriteScreen() {

        foreach (var set in (ReadOnlySpan<VkDescriptorSet>)[.. _forth, .. _back]) {

            Descriptors.WriteImage(_device, set, 11, _target.DepthView, _nearest, VkImageLayout.DepthStencilReadOnlyOptimal);
            Descriptors.WriteStorageImage(_device, set, 12, _beyond.View);
            Descriptors.WriteStorageImage(_device, set, 13, _before.View);
            Descriptors.WriteImage(_device, set, 14, _beyond.View, _nearest, VkImageLayout.General);
            Descriptors.WriteImage(_device, set, 15, _before.View, _nearest, VkImageLayout.General);

        }

    }

    // The renderer disposes the layers with its other passes.
    public void Dispose() {

        _device.DestroyPipeline(_composite, null);
        _device.DestroyPipeline(_water, null);
        _device.DestroyPipelineLayout(_layout, null);

        _advect.Dispose();
        _project.Dispose();
        _light.Dispose();
        _march.Dispose();

        foreach (var image in Images()) {

            image.Dispose();

        }

        _storage.Dispose();
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_linear, null);
        _device.DestroySampler(_nearest, null);

    }

    private sealed class Layer(PadCloudRenderer owner, string name, Draw draw) : IRenderPass {

        public string Name => name;

        public RenderStage Stage => RenderStage.Transparent;

        public bool Enabled { get; set; } = true;

        public void Record(in FrameContext frame) {

            if (owner.Enabled) {

                draw(frame);

            }

        }

        public void Dispose() { }

    }

}
