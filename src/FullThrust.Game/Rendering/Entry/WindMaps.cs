using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Entry;

namespace FullThrust.Game.Rendering.Entry;

// Draws each glowing vessel as the oncoming air sees it and works out where its shock stands and how its wake spreads, from nothing but that.
public sealed class WindMaps : IRenderPass, IFrameUploader, IFrameUniformsWriter {

    // The two views of each vessel follow the point lights in the shadow matrices.
    public const int FirstMatrix = LightShadowMaps.FirstMatrix + LightShadowMaps.MapCount;
    public const int ViewCount = PlasmaSystem.MaxPlasmas * 2;

    // Mirrors plasma_common.glsl.
    public const int WakeLevels = 5;

    private const int Width = PlasmaSystem.MapWidth;
    private const int Height = PlasmaSystem.MapHeight;
    private const int GroupSize = 8;

    // Bindings of the kernels: what they read and write differs, their layout does not.
    private const int Buffer = 0;
    private const int First = 1;
    private const int Second = 2;
    private const int Result = 3;
    private const int OtherResult = 4;
    private const int Volume = 5;
    private const int VolumeResult = 6;

    private static readonly ByteSize BufferBytes = new((nuint)(PlasmaSystem.MaxPlasmas * Marshal.SizeOf<GpuPlasma>()));

    private readonly DeviceEx _device;
    private readonly PlasmaSystem _plasma;
    private readonly VkRenderPass _depthPass;

    private readonly ImageEx _depth;
    private readonly ImageViewEx _depthView;
    private readonly ImageViewEx[] _layers = new ImageViewEx[ViewCount];
    private readonly VkFramebuffer[] _framebuffers = new VkFramebuffer[ViewCount];

    private readonly RenderTexture[] _gathered = new RenderTexture[2];
    private readonly RenderTexture _seeds;
    private readonly RenderTexture _sums;
    private readonly RenderTexture _halfSeeds;
    private readonly RenderTexture _halfSums;
    private readonly RenderTexture _shape;
    private readonly RenderTexture _halfOutline;
    private readonly RenderTexture _outline;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;

    // By frame in flight, then by which of the gathered maps is written.
    private readonly VkDescriptorSet[,] _gatherSets = new VkDescriptorSet[Renderer.FramesInFlight, 2];
    private readonly VkDescriptorSet[,] _reliefSets = new VkDescriptorSet[Renderer.FramesInFlight, 2];
    private readonly VkDescriptorSet[,] _outlineSets = new VkDescriptorSet[Renderer.FramesInFlight, 2];

    // By frame in flight, then by the side of the maps the pass runs along; the outline's first is above.
    private readonly VkDescriptorSet[,] _shockSets = new VkDescriptorSet[Renderer.FramesInFlight, 2];
    private readonly VkDescriptorSet[] _wakeSets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly ComputeKernel _gather;
    private readonly ComputeKernel _reliefKernel;
    private readonly ComputeKernel _shock;
    private readonly ComputeKernel _wake;

    private readonly List<IDepthCaster> _casters = [];

    private int _turn;

    public unsafe WindMaps(DeviceEx device, ShaderLibrary shaders, FrameResources frames, VkRenderPass depthOnlyPass, PlasmaSystem plasma) {

        _device = device;
        _plasma = plasma;
        _depthPass = depthOnlyPass;

        _depth = device.CreateImage(new ImageEx.CreateInfo {

            Name = "WindDepth",
            ImageType = VkImageType._2D,
            ImageFormat = ShadowMaps.Format,
            ImageExtent = new VkExtent3D { Width = Width, Height = Height, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = ViewCount,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.DepthStencilAttachmentBit | VkImageUsageFlags.SampledBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _depthView = _depth.CreateImageView(VkImageViewType._2DArray, _depth.GetFullRange(VkImageAspectFlags.DepthBit), null);

        for (var i = 0; i < ViewCount; i++) {

            _layers[i] = _depth.CreateImageView(VkImageViewType._2D, new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.DepthBit, LevelCount = 1, BaseArrayLayer = i, LayerCount = 1 }, null);

            var view = _layers[i].VkImageView;

            _framebuffers[i] = device.CreateFramebuffer(new VkFramebufferCreateInfo {

                RenderPass = _depthPass,
                AttachmentCount = 1,
                Attachments = &view,
                Width = Width,
                Height = Height,
                Layers = 1,

            }, null);

        }

        RenderTexture Map(string name) => new(device, name, VkFormat.R32G32B32A32SFloat, Width, Height, layers: PlasmaSystem.MaxPlasmas);

        _gathered[0] = Map("WindGathered0");
        _gathered[1] = Map("WindGathered1");
        _seeds = Map("WindSeeds");
        _sums = Map("WindSums");
        _halfSeeds = Map("WindHalfSeeds");
        _halfSums = Map("WindHalfSums");
        _shape = Map("WindShape");
        _halfOutline = new RenderTexture(device, "WindHalfOutline", VkFormat.R16SFloat, Width / 2, Height / 2, WakeLevels * PlasmaSystem.MaxPlasmas);
        _outline = new RenderTexture(device, "WindOutline", VkFormat.R16SFloat, Width / 2, Height / 2, WakeLevels * PlasmaSystem.MaxPlasmas);
        Textures = [_gathered[0], _gathered[1], _seeds, _sums, _halfSeeds, _halfSums, _shape, _halfOutline, _outline];

        Sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(Buffer, VkDescriptorType.StorageBuffer, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(First, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(Second, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(Result, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(OtherResult, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(Volume, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(VolumeResult, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        const int Sets = Renderer.FramesInFlight * 9;

        _pool = Descriptors.CreatePool(device, Sets, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Sets },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = Sets * 3 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = Sets * 3 },

        ]);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = $"Plasma{i}",
                BufferSize = BufferBytes,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();

            for (var turn = 0; turn < 2; turn++) {

                _gatherSets[i, turn] = Allocate(i);
                Descriptors.WriteImage(device, _gatherSets[i, turn], First, _depthView.VkImageView, Sampler);
                Read(_gatherSets[i, turn], Second, _gathered[1 - turn]);
                Write(_gatherSets[i, turn], Result, _gathered[turn]);

                _reliefSets[i, turn] = Allocate(i);
                Read(_reliefSets[i, turn], First, _gathered[turn]);
                Write(_reliefSets[i, turn], Result, _seeds);
                Write(_reliefSets[i, turn], OtherResult, _sums);

                _outlineSets[i, turn] = Allocate(i);
                Read(_outlineSets[i, turn], First, _gathered[turn]);
                Read(_outlineSets[i, turn], Volume, _outline);
                Write(_outlineSets[i, turn], VolumeResult, _halfOutline);

            }

            _shockSets[i, 0] = Allocate(i);
            Read(_shockSets[i, 0], First, _seeds);
            Read(_shockSets[i, 0], Second, _sums);
            Write(_shockSets[i, 0], Result, _halfSeeds);
            Write(_shockSets[i, 0], OtherResult, _halfSums);

            _shockSets[i, 1] = Allocate(i);
            Read(_shockSets[i, 1], First, _halfSeeds);
            Read(_shockSets[i, 1], Second, _halfSums);
            Write(_shockSets[i, 1], Result, _shape);
            Write(_shockSets[i, 1], OtherResult, _sums);

            _wakeSets[i] = Allocate(i);
            Read(_wakeSets[i], First, _shape);
            Read(_wakeSets[i], Volume, _halfOutline);
            Write(_wakeSets[i], VolumeResult, _outline);

        }

        ComputeKernel Kernel(string shader) => new(device, shaders, shader, frames.SetLayout, _setLayout, ByteSize.Of<int4>());

        _gather = Kernel("wind_gather.comp");
        _reliefKernel = Kernel("wind_relief.comp");
        _shock = Kernel("wind_shock.comp");
        _wake = Kernel("wind_wake.comp");

    }

    public string Name => "Wind maps";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    private RenderTexture[] Textures { get; }

    public VkSampler Sampler { get; }

    // Depth of the shock and of the skirt under it, depth where the gas leaves the body, and the body's size there: wind_shock.comp.
    public VkImageView Shape => _shape.View;

    // The body's outline, ever more blurred: wind_wake.comp.
    public VkImageView Outline => _outline.View;

    public void AddCaster(IDepthCaster caster) => _casters.Add(caster);

    public void WriteBuffer(int frameIndex, VkDescriptorSet set, int binding) => Descriptors.WriteStorageBuffer(_device, set, binding, _buffers[frameIndex].VkBuffer, BufferBytes);

    public void Upload(in FrameContext frame) {

        if (_plasma.Any) {

            _plasma.Plasmas.CopyTo(_mapped[frame.FrameIndex].AsSpan<GpuPlasma>());

        }

    }

    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        if (!_plasma.Any) {

            return;

        }

        for (var i = 0; i < ViewCount; i++) {

            uniforms.ShadowViewProjection[FirstMatrix + i] = _plasma.Views[i];

        }

    }

    public void Record(in FrameContext frame) {

        if (!_plasma.Any) {

            return;

        }

        var cmd = frame.CommandBuffer;

        for (var i = 0; i < PlasmaSystem.MaxPlasmas; i++) {

            if (_plasma.Glows(i)) {

                DrawDepth(frame, i * 2);
                DrawDepth(frame, i * 2 + 1);

            }

        }

        foreach (var texture in Textures) {

            texture.Prepare(cmd);

        }

        _turn = 1 - _turn;

        Barriers.ShadersToCompute(cmd);
        Run(frame, _gather, _gatherSets[frame.FrameIndex, _turn], 0, 1);
        Run(frame, _reliefKernel, _reliefSets[frame.FrameIndex, _turn], 0, 1);
        Run(frame, _shock, _shockSets[frame.FrameIndex, 0], 0, 1);
        Run(frame, _shock, _shockSets[frame.FrameIndex, 1], 1, 1);
        Run(frame, _wake, _outlineSets[frame.FrameIndex, _turn], 0, 2);
        Run(frame, _wake, _wakeSets[frame.FrameIndex], 1, 2);

    }

    // One kernel over the maps of every glowing vessel; those of the wake are half as fine and hold all its levels.
    private void Run(in FrameContext frame, ComputeKernel kernel, VkDescriptorSet set, int side, int coarseness) {

        for (var i = 0; i < PlasmaSystem.MaxPlasmas; i++) {

            if (_plasma.Glows(i)) {

                kernel.Dispatch(frame.CommandBuffer, frame.FrameSet, set, new int4(i, side, _plasma.Extent(i, side), 0), Width / coarseness / GroupSize, Height / coarseness / GroupSize, coarseness > 1 ? WakeLevels : 1);

            }

        }

        Barriers.ComputeToShaders(frame.CommandBuffer);

    }

    private unsafe void DrawDepth(in FrameContext frame, int view) {

        var cmd = frame.CommandBuffer;
        var clear = new VkClearValue { DepthStencil = new VkClearDepthStencilValue { Depth = 0.0f } };
        var area = new VkRect2D(new VkExtent2D { Width = Width, Height = Height });

        cmd.BeginRenderPass(new VkRenderPassBeginInfo {

            RenderPass = _depthPass,
            Framebuffer = _framebuffers[view],
            RenderArea = area,
            ClearValueCount = 1,
            ClearValues = &clear,

        }, VkSubpassContents.Inline);

        cmd.SetViewport(0, [new VkViewport { X = 0, Y = 0, Width = Width, Height = Height, MinDepth = 0, MaxDepth = 1 }]);
        cmd.SetScissor(0, [area]);
        cmd.SetDepthBias(0.0f, 0.0f, 0.0f);

        var context = new DepthContext(cmd, frame.FrameSet, DepthView.Light, FirstMatrix + view, Frustum.FromMatrix(_plasma.Views[view]), ViewDetail.ForTexel(_plasma.Texel(view / 2)));

        foreach (var caster in _casters) {

            if (caster.CastsDepth) {

                caster.RecordDepth(context);

            }

        }

        cmd.EndRenderPass();

    }

    private VkDescriptorSet Allocate(int frameIndex) {

        var set = Descriptors.Allocate(_device, _pool, _setLayout);

        WriteBuffer(frameIndex, set, Buffer);

        return set;

    }

    private void Read(VkDescriptorSet set, int binding, RenderTexture texture) => Descriptors.WriteImage(_device, set, binding, texture.View, Sampler, VkImageLayout.General);

    private void Write(VkDescriptorSet set, int binding, RenderTexture texture) => Descriptors.WriteStorageImage(_device, set, binding, texture.View);

    public void Dispose() {

        foreach (var kernel in (ReadOnlySpan<ComputeKernel>)[_gather, _reliefKernel, _shock, _wake]) {

            kernel.Dispose();

        }

        foreach (var texture in Textures) {

            texture.Dispose();

        }

        for (var i = 0; i < ViewCount; i++) {

            _device.DestroyFramebuffer(_framebuffers[i], null);
            _layers[i].Dispose();

        }

        _depthView.Dispose();
        _depth.Dispose();

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();

        }

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(Sampler, null);

    }

}
