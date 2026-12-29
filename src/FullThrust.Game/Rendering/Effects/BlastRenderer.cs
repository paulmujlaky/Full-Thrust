using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Effects;
using FullThrust.Game.Rendering.Exhaust;

namespace FullThrust.Game.Rendering.Effects;

// A great explosion: moves the air of its cube as a fluid, marches it at half size and gathers that over frames at full size.
public sealed class BlastRenderer : IRenderPass, IFrameUploader, IResizeListener {

    private const int CellGroup = 4;
    private const int ScreenGroup = 8;

    // Odd, so that the pressure ends where it is read from.
    private const int Relaxations = 11;

    // Mirrored in Shaders/blast_project.comp.
    private const float Gather = 0;
    private const float Relax = 1;
    private const float Correct = 2;

    private const VkShaderStageFlags Compute = VkShaderStageFlags.ComputeBit;
    private const VkShaderStageFlags Fragment = VkShaderStageFlags.FragmentBit;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly BlastCloud _cloud;
    private readonly int _cells;

    private readonly FrameStorage _storage;
    private readonly bool[] _moved = new bool[Renderer.FramesInFlight];
    private readonly bool[] _shown = new bool[Renderer.FramesInFlight];

    private readonly VkSampler _linear;
    private readonly VkSampler _nearest;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;

    // Two for each frame, which read one copy of the air and write the other.
    private readonly VkDescriptorSet[] _forth = new VkDescriptorSet[Renderer.FramesInFlight];
    private readonly VkDescriptorSet[] _back = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly RenderTexture[] _velocity;
    private readonly RenderTexture[] _smoke;
    private readonly RenderTexture[] _folds;
    private readonly RenderTexture[] _pressure;
    private readonly RenderTexture _shade;
    private readonly RenderTexture _glow;
    private readonly RenderTexture _marched;
    private readonly RenderTexture _past;
    private readonly RenderTexture[] _seen = new RenderTexture[Renderer.FramesInFlight];
    private readonly RenderTexture[] _images;

    private int _lastShown = -1;
    private int _ray;

    private readonly ComputeKernel _advect;
    private readonly ComputeKernel _project;
    private readonly ComputeKernel _light;
    private readonly ComputeKernel _march;
    private readonly ComputeKernel _resolve;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _composite;

    // Cells to a side of the cube at each quality.
    public static int CellsFor(PlumeQuality quality) => quality switch {

        PlumeQuality.High => 144,
        PlumeQuality.Medium => 104,
        _ => 72,

    };

    public unsafe BlastRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, BlastCloud cloud) {

        _device = device;
        _target = target;
        _cloud = cloud;
        _cells = cloud.Cells;

        _linear = Sampler(VkFilter.Linear);
        _nearest = Sampler(VkFilter.Nearest);

        const VkDescriptorType Sampled = VkDescriptorType.CombinedImageSampler;
        const VkDescriptorType Stored = VkDescriptorType.StorageImage;

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.StorageBuffer, Compute | Fragment),

            Descriptors.Binding(1, Sampled, Compute),
            Descriptors.Binding(2, Sampled, Compute),
            Descriptors.Binding(3, Sampled, Compute),
            Descriptors.Binding(4, Sampled, Compute),
            Descriptors.Binding(5, Stored, Compute),
            Descriptors.Binding(6, Stored, Compute),
            Descriptors.Binding(7, Stored, Compute),
            Descriptors.Binding(8, Stored, Compute),

            Descriptors.Binding(9, Sampled, Compute),
            Descriptors.Binding(10, Sampled, Compute),
            Descriptors.Binding(11, Stored, Compute),
            Descriptors.Binding(12, Stored, Compute),

            Descriptors.Binding(13, Sampled, Compute),
            Descriptors.Binding(14, Stored, Compute),
            Descriptors.Binding(15, Stored, Compute),
            Descriptors.Binding(16, Sampled, Compute),
            Descriptors.Binding(17, Sampled, Compute),
            Descriptors.Binding(18, Sampled, Compute),
            Descriptors.Binding(19, Stored, Compute),
            Descriptors.Binding(20, Sampled, Fragment),

        ]);

        const int Sets = 2 * Renderer.FramesInFlight;

        _pool = Descriptors.CreatePool(device, Sets, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Sets },
            new VkDescriptorPoolSize { Type = Sampled, DescriptorCount = 11 * Sets },
            new VkDescriptorPoolSize { Type = Stored, DescriptorCount = 9 * Sets },

        ]);

        _velocity = [Cells("BlastVelocityA"), Cells("BlastVelocityB")];
        _smoke = [Cells("BlastSmokeA"), Cells("BlastSmokeB")];
        _folds = [Cells("BlastFoldsA"), Cells("BlastFoldsB")];
        _pressure = [Cells("BlastPressureA", VkFormat.R16G16SFloat), Cells("BlastPressureB", VkFormat.R16G16SFloat)];
        _shade = Cells("BlastShade", shrink: 2);
        _glow = Cells("BlastGlow", shrink: 2);
        _marched = Screen("BlastMarched");
        _past = Screen("BlastPast");

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _seen[i] = Screen($"BlastSeen{i}", 1);

        }

        _images = [.. _velocity, .. _smoke, .. _folds, .. _pressure, _shade, _glow, _marched, _past, .. _seen];
        _storage = new FrameStorage(device, "Blast", Marshal.SizeOf<BlastHeader>());

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _forth[i] = Describe(i, 0);
            _back[i] = Describe(i, 1);

        }

        WriteScreen();

        _advect = new ComputeKernel(device, shaders, "blast_advect.comp", frames.SetLayout, _setLayout, ByteSize.Zero);
        _project = new ComputeKernel(device, shaders, "blast_project.comp", frames.SetLayout, _setLayout, ByteSize.Of<float4>());
        _light = new ComputeKernel(device, shaders, "blast_light.comp", frames.SetLayout, _setLayout, ByteSize.Zero);
        _march = new ComputeKernel(device, shaders, "blast_march.comp", frames.SetLayout, _setLayout, ByteSize.Zero);
        _resolve = new ComputeKernel(device, shaders, "blast_resolve.comp", frames.SetLayout, _setLayout, ByteSize.Zero);

        _layout = device.CreatePipelineLayout([frames.SetLayout, _setLayout], [], null);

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
            FragmentShader = "blast_composite.frag",
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        CompositePass = new Layer(this);

    }

    public string Name => "Blast";

    public RenderStage Stage => RenderStage.AfterOpaque;

    public bool Enabled { get; set; } = true;

    public IRenderPass CompositePass { get; }

    public void OnResize(VkExtent2D extent) {

        foreach (var (image, shrink) in (ReadOnlySpan<(RenderTexture, int)>)[(_marched, 2), (_past, 2), .. _seen.Select(s => (s, 1))]) {

            image.Resize(ComputeKernel.Groups(extent.Width, shrink), ComputeKernel.Groups(extent.Height, shrink));

        }

        _lastShown = -1;

        WriteScreen();

    }

    public void Upload(in FrameContext frame) {

        var index = frame.FrameIndex;

        _moved[index] = _shown[index] = false;

        if (!_cloud.Active) {

            _lastShown = -1;

            return;

        }

        var header = _cloud.Take(out _moved[index]);

        _shown[index] = Frustum.FromMatrix(frame.View * frame.Projection).Intersects(_cloud.Center, _cloud.Side * 0.87f);

        header.Folds.W = _ray = (_ray + 1) % 4;
        header.Drift.W = _lastShown >= 0 && _lastShown != index ? 1 : 0;
        _lastShown = _shown[index] ? index : -1;

        MemoryMarshal.Write(_storage.AsSpan<byte>(index), header);

    }

    public void Record(in FrameContext frame) {

        var index = frame.FrameIndex;

        if (!_moved[index] && !_shown[index]) {

            return;

        }

        var cmd = frame.CommandBuffer;

        foreach (var image in _images) {

            image.Prepare(cmd);

        }

        Barrier(cmd, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.ComputeShaderBit);

        if (_moved[index]) {

            Move(cmd, frame.FrameSet, _forth[index], _back[index]);

        }

        if (!_shown[index]) {

            return;

        }

        var half = Groups(_cells / 2);

        _light.Dispatch(cmd, frame.FrameSet, _forth[index], half, half, half);
        ComputeToReaders(cmd);
        _march.Dispatch(cmd, frame.FrameSet, _forth[index], ComputeKernel.Groups(_marched.Width, ScreenGroup), ComputeKernel.Groups(_marched.Height, ScreenGroup), 1);
        ComputeToReaders(cmd);
        _resolve.Dispatch(cmd, frame.FrameSet, _forth[index], ComputeKernel.Groups(_target.Extent.Width, ScreenGroup), ComputeKernel.Groups(_target.Extent.Height, ScreenGroup), 1);
        ComputeToReaders(cmd);

    }

    private void Move(CommandBuffer cmd, VkDescriptorSet frameSet, VkDescriptorSet forth, VkDescriptorSet back) {

        _advect.Dispatch(cmd, frameSet, forth, Groups(_cells), Groups(_cells), Groups(_cells));
        ComputeToReaders(cmd);
        Project(cmd, frameSet, back, Gather);

        for (var i = 0; i < Relaxations; i++) {

            Project(cmd, frameSet, i % 2 == 0 ? forth : back, Relax);

        }

        Project(cmd, frameSet, back, Correct);

    }

    private void Project(CommandBuffer cmd, VkDescriptorSet frameSet, VkDescriptorSet set, float part) {

        _project.Dispatch(cmd, frameSet, set, new float4(part, 0, 0, 0), Groups(_cells), Groups(_cells), Groups(_cells));
        ComputeToReaders(cmd);

    }

    private static int Groups(int cells) => ComputeKernel.Groups(cells, CellGroup);

    private void Compose(in FrameContext frame) {

        if (!_shown[frame.FrameIndex]) {

            return;

        }

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _composite);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _forth[frame.FrameIndex], []);
        cmd.Draw(3, 1, 0, 0);

    }

    private static void ComputeToReaders(CommandBuffer cmd) => Barrier(cmd, VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit);

    private static void Barrier(CommandBuffer cmd, VkPipelineStageFlags from, VkPipelineStageFlags to) {

        cmd.PipelineBarrier(from, to, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit },

        ], [], []);

    }

    private RenderTexture Cells(string name, VkFormat format = VkFormat.R16G16B16A16SFloat, int shrink = 1) => new(_device, name, format, _cells / shrink, _cells / shrink, _cells / shrink);

    private RenderTexture Screen(string name, int shrink = 2) => new(_device, name, HdrTarget.ColorFormat, ComputeKernel.Groups(_target.Extent.Width, shrink), ComputeKernel.Groups(_target.Extent.Height, shrink));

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

        Read(set, 1, _velocity[from], _linear);
        Read(set, 2, _smoke[from], _linear);
        Read(set, 3, _folds[from], _linear);
        Read(set, 4, _pressure[from], _nearest);
        Descriptors.WriteStorageImage(_device, set, 5, _velocity[to].View);
        Descriptors.WriteStorageImage(_device, set, 6, _smoke[to].View);
        Descriptors.WriteStorageImage(_device, set, 7, _folds[to].View);
        Descriptors.WriteStorageImage(_device, set, 8, _pressure[to].View);

        Read(set, 9, _shade, _linear);
        Read(set, 10, _glow, _linear);
        Descriptors.WriteStorageImage(_device, set, 11, _shade.View);
        Descriptors.WriteStorageImage(_device, set, 12, _glow.View);

        return set;

    }

    private void WriteScreen() {

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            var last = (i + Renderer.FramesInFlight - 1) % Renderer.FramesInFlight;

            foreach (var set in (ReadOnlySpan<VkDescriptorSet>)[_forth[i], _back[i]]) {

                Descriptors.WriteImage(_device, set, 13, _target.DepthView, _nearest, VkImageLayout.DepthStencilReadOnlyOptimal);
                Descriptors.WriteStorageImage(_device, set, 14, _marched.View);
                Descriptors.WriteStorageImage(_device, set, 15, _past.View);
                Read(set, 16, _marched, _nearest);
                Read(set, 17, _past, _nearest);
                Read(set, 18, _seen[last], _linear);
                Descriptors.WriteStorageImage(_device, set, 19, _seen[i].View);
                Read(set, 20, _seen[i], _nearest);

            }

        }

    }

    private void Read(VkDescriptorSet set, int binding, RenderTexture image, VkSampler sampler) => Descriptors.WriteImage(_device, set, binding, image.View, sampler, VkImageLayout.General);

    // The renderer disposes the layer with its other passes.
    public void Dispose() {

        _device.DestroyPipeline(_composite, null);
        _device.DestroyPipelineLayout(_layout, null);

        _advect.Dispose();
        _project.Dispose();
        _light.Dispose();
        _march.Dispose();
        _resolve.Dispose();

        foreach (var image in _images) {

            image.Dispose();

        }

        _storage.Dispose();
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_linear, null);
        _device.DestroySampler(_nearest, null);

    }

    private sealed class Layer(BlastRenderer owner) : IRenderPass {

        public string Name => "Blast composite";

        public RenderStage Stage => RenderStage.Transparent;

        public bool Enabled { get; set; } = true;

        public void Record(in FrameContext frame) {

            if (owner.Enabled) {

                owner.Compose(frame);

            }

        }

        public void Dispose() { }

    }

}
