using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Entry;
using FullThrust.Game.Rendering.Exhaust;

namespace FullThrust.Game.Rendering.Entry;

// Marches the glowing gas of PlasmaSystem through the maps of WindMaps at half size and spreads it over the scene. Costs nothing while nothing glows.
public sealed class PlasmaRenderer : IRenderPass, IFrameUploader, IResizeListener {

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly PlasmaSystem _plasma;
    private readonly int _steps;

    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;

    private readonly VkRenderPass _halfPass;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _march;
    private readonly VkPipeline _composite;

    // The part of the half-size image each plasma falls in this frame, empty for none.
    private readonly VkRect2D[] _bounds = new VkRect2D[PlasmaSystem.MaxPlasmas];

    private VkExtent2D _halfExtent;
    private ImageEx? _half;
    private ImageViewEx _halfView;
    private VkFramebuffer _halfFramebuffer;

    public unsafe PlasmaRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, PlasmaSystem plasma, WindMaps maps, PlumeQuality quality) {

        _device = device;
        _target = target;
        _plasma = plasma;

        _steps = quality switch {

            PlumeQuality.High => 110,
            PlumeQuality.Medium => 72,
            _ => 44,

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

            Descriptors.Binding(0, VkDescriptorType.StorageBuffer, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(3, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 4 * Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight },

        ]);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);

            maps.WriteBuffer(i, _sets[i], 0);
            Descriptors.WriteImage(device, _sets[i], 3, maps.Shape, maps.Sampler, VkImageLayout.General);
            Descriptors.WriteImage(device, _sets[i], 4, maps.Outline, maps.Sampler, VkImageLayout.General);

        }

        _halfPass = RenderPasses.Create(device, new AttachmentDesc {

            Format = HdrTarget.ColorFormat,
            Load = VkAttachmentLoadOp.Clear,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.Undefined,
            Subpass = VkImageLayout.ColorAttachmentOptimal,
            Final = VkImageLayout.ShaderReadOnlyOptimal,

        }, null);

        CreateHalf(target.Extent);
        WriteImages();

        _layout = device.CreatePipelineLayout([frames.SetLayout, _setLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<int4>() },

        ], null);

        // As the exhaust's: alpha holds how much of the scene still shows through.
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

        var desc = new PipelineDesc {

            RenderPass = _halfPass,
            Layout = _layout,
            VertexShader = "fullscreen.vert",
            FragmentShader = "plasma.frag",
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        };

        _march = Pipelines.Create(device, shaders, desc);

        desc.RenderPass = target.TransparentPass;
        desc.FragmentShader = "plasma_composite.frag";

        _composite = Pipelines.Create(device, shaders, desc);

        MarchPass = new March(this);

    }

    // Add it to the renderer too: it draws the half-size gas ahead of the transparent stage.
    public IRenderPass MarchPass { get; }

    public string Name => "Plasma";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public void OnResize(VkExtent2D extent) {

        DestroyHalf();
        CreateHalf(extent);
        WriteImages();

    }

    public void Upload(in FrameContext frame) {

        var toClip = frame.View * frame.Projection;

        for (var i = 0; i < PlasmaSystem.MaxPlasmas; i++) {

            _bounds[i] = _plasma.Glows(i) ? Bounds(_plasma.Plasmas[i], toClip) : default;

        }

    }

    // Where the box round a plasma falls in the half-size image.
    private VkRect2D Bounds(in GpuPlasma plasma, in float4x4 toClip) {

        var low = new float2(1);
        var high = new float2(-1);

        for (var i = 0; i < 8; i++) {

            var corner = plasma.Center.XYZ
                + plasma.Gas.XYZ * ((i & 1) == 0 ? -plasma.Gas.W : plasma.Center.W)
                + plasma.Across.XYZ * ((i & 2) == 0 ? -plasma.Across.W : plasma.Across.W)
                + plasma.Beside.XYZ * ((i & 4) == 0 ? -plasma.Beside.W : plasma.Beside.W);

            var clip = float4.Transform(new float4(corner, 1), toClip);

            // A box that reaches behind the eye may show anywhere.
            if (clip.W < 0.05f) {

                return new VkRect2D(_halfExtent);

            }

            low = float2.Min(low, clip.XY / clip.W);
            high = float2.Max(high, clip.XY / clip.W);

        }

        var size = new float2(_halfExtent.Width, _halfExtent.Height);
        var from = float2.Clamp((low * 0.5f + new float2(0.5f)) * size - new float2(2), float2.Zero, size);
        var to = float2.Clamp((high * 0.5f + new float2(0.5f)) * size + new float2(3), float2.Zero, size);

        return new VkRect2D {

            Offset = new VkOffset2D { X = (int)from.X, Y = (int)from.Y },
            Extent = new VkExtent2D { Width = Math.Max((int)to.X - (int)from.X, 0), Height = Math.Max((int)to.Y - (int)from.Y, 0) },

        };

    }

    private static bool Shows(in VkRect2D bounds) => bounds.Extent.Width > 0 && bounds.Extent.Height > 0;

    public void Record(in FrameContext frame) {

        // The marched plasmas already lie over one another, so each pixel is spread once.
        var left = int.MaxValue;
        var top = int.MaxValue;
        var right = 0;
        var bottom = 0;

        foreach (ref readonly var bounds in _bounds.AsSpan()) {

            if (!Shows(bounds)) {

                continue;

            }

            left = Math.Min(left, bounds.Offset.X * 2);
            top = Math.Min(top, bounds.Offset.Y * 2);
            right = Math.Max(right, (bounds.Offset.X + (int)bounds.Extent.Width) * 2);
            bottom = Math.Max(bottom, (bounds.Offset.Y + (int)bounds.Extent.Height) * 2);

        }

        right = Math.Min(right, (int)frame.Extent.Width);
        bottom = Math.Min(bottom, (int)frame.Extent.Height);

        if (right <= left || bottom <= top) {

            return;

        }

        var cmd = frame.CommandBuffer;

        Bind(frame, _composite);
        cmd.SetScissor(0, [new VkRect2D { Offset = new VkOffset2D { X = left, Y = top }, Extent = new VkExtent2D { Width = right - left, Height = bottom - top } }]);
        cmd.Draw(3, 1, 0, 0);
        cmd.SetScissor(0, [new VkRect2D(frame.Extent)]);

    }

    private unsafe void RecordMarch(in FrameContext frame) {

        if (!_plasma.Any) {

            return;

        }

        var cmd = frame.CommandBuffer;
        var clear = new VkClearValue { Color = new VkClearColorValue { Float32 = new float4(0, 0, 0, 1) } };

        cmd.BeginRenderPass(new VkRenderPassBeginInfo {

            RenderPass = _halfPass,
            Framebuffer = _halfFramebuffer,
            RenderArea = new VkRect2D(_halfExtent),
            ClearValueCount = 1,
            ClearValues = &clear,

        }, VkSubpassContents.Inline);

        cmd.SetViewport(0, [new VkViewport { X = 0, Y = 0, Width = _halfExtent.Width, Height = _halfExtent.Height, MinDepth = 0, MaxDepth = 1 }]);
        Bind(frame, _march);

        for (var i = 0; i < PlasmaSystem.MaxPlasmas; i++) {

            if (!Shows(_bounds[i])) {

                continue;

            }

            cmd.SetScissor(0, [_bounds[i]]);
            cmd.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, new int4(i, _steps, 0, 0));
            cmd.Draw(3, 1, 0, 0);

        }

        cmd.EndRenderPass();

    }

    private void Bind(in FrameContext frame, VkPipeline pipeline) {

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _sets[frame.FrameIndex], []);

    }

    private unsafe void CreateHalf(VkExtent2D extent) {

        _halfExtent = new VkExtent2D { Width = (extent.Width + 1) / 2, Height = (extent.Height + 1) / 2 };

        var image = _device.CreateImage(new ImageEx.CreateInfo {

            Name = "HalfPlasma",
            ImageType = VkImageType._2D,
            ImageFormat = HdrTarget.ColorFormat,
            ImageExtent = new VkExtent3D { Width = _halfExtent.Width, Height = _halfExtent.Height, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _half = image;
        _halfView = image.CreateImageView(VkImageViewType._2D, image.GetFullRange(VkImageAspectFlags.ColorBit), null);

        var view = _halfView.VkImageView;

        _halfFramebuffer = _device.CreateFramebuffer(new VkFramebufferCreateInfo {

            RenderPass = _halfPass,
            AttachmentCount = 1,
            Attachments = &view,
            Width = _halfExtent.Width,
            Height = _halfExtent.Height,
            Layers = 1,

        }, null);

    }

    private void DestroyHalf() {

        if (_half is null) {

            return;

        }

        _device.DestroyFramebuffer(_halfFramebuffer, null);
        _halfView.Dispose();
        _half?.Dispose();
        _half = null;

    }

    private void WriteImages() {

        foreach (var set in _sets) {

            Descriptors.WriteImage(_device, set, 1, _target.DepthView, _sampler, VkImageLayout.DepthStencilReadOnlyOptimal);
            Descriptors.WriteImage(_device, set, 2, _halfView.VkImageView, _sampler);

        }

    }

    public void Dispose() {

        _device.DestroyPipeline(_march, null);
        _device.DestroyPipeline(_composite, null);
        DestroyHalf();
        _device.DestroyRenderPass(_halfPass, null);
        _device.DestroyPipelineLayout(_layout, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

    private sealed class March(PlasmaRenderer owner) : IRenderPass {

        public string Name => "Plasma march";

        public RenderStage Stage => RenderStage.AfterOpaque;

        public bool Enabled { get => owner.Enabled; set => owner.Enabled = value; }

        public void Record(in FrameContext frame) => owner.RecordMarch(frame);

        public void Dispose() { }

    }

}
