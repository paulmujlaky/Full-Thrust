using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

// Linear HDR colour and depth; between passes both rest in sampleable layouts.
public sealed class HdrTarget : IDisposable {

    public const VkFormat ColorFormat = VkFormat.R16G16B16A16SFloat;
    public const VkFormat DepthFormat = VkFormat.D32SFloat;
    public const VkFormat VelocityFormat = VkFormat.R16G16SFloat;
    public const VkFormat RateFormat = VkFormat.R8UInt;
    public const VkFormat GroundFormat = VkFormat.R32UInt;

    private readonly DeviceEx _device;

    private ImageEx? _color;
    private ImageViewEx _colorView;

    private ImageEx? _depth;
    private ImageViewEx _depthView;

    private RenderTexture? _rate;
    private RenderTexture? _groundRate;

    private ImageEx? _velocity;
    private ImageViewEx _velocityView;

    private ImageEx? _ground;
    private ImageViewEx _groundView;

    public HdrTarget(DeviceEx device, VkExtent2D extent, VkExtent2D output, int rateTexel) {

        _device = device;
        RateTexel = rateTexel;

        DepthPass = RenderPasses.CreateMulti(device, [Prepass(VelocityFormat), Prepass(GroundFormat)], new AttachmentDesc {

            Format = DepthFormat,
            Load = VkAttachmentLoadOp.Clear,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.Undefined,
            Subpass = VkImageLayout.DepthStencilAttachmentOptimal,
            Final = VkImageLayout.DepthStencilReadOnlyOptimal,

        });

        GroundPass = CreateScenePass(new AttachmentDesc {

            Format = ColorFormat,
            Load = VkAttachmentLoadOp.Clear,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.Undefined,
            Subpass = VkImageLayout.ColorAttachmentOptimal,
            Final = VkImageLayout.ColorAttachmentOptimal,

        }, new AttachmentDesc {

            Format = DepthFormat,
            Load = VkAttachmentLoadOp.Load,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.DepthStencilReadOnlyOptimal,
            Subpass = VkImageLayout.DepthStencilReadOnlyOptimal,
            Final = VkImageLayout.DepthStencilReadOnlyOptimal,

        });

        OpaquePass = CreateScenePass(new AttachmentDesc {

            Format = ColorFormat,
            Load = VkAttachmentLoadOp.Load,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.ColorAttachmentOptimal,
            Subpass = VkImageLayout.ColorAttachmentOptimal,
            Final = VkImageLayout.ShaderReadOnlyOptimal,

        }, new AttachmentDesc {

            Format = DepthFormat,
            Load = VkAttachmentLoadOp.Load,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.DepthStencilReadOnlyOptimal,
            Subpass = VkImageLayout.DepthStencilAttachmentOptimal,
            Final = VkImageLayout.DepthStencilReadOnlyOptimal,

        });

        TransparentPass = CreateScenePass(new AttachmentDesc {

            Format = ColorFormat,
            Load = VkAttachmentLoadOp.Load,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.ShaderReadOnlyOptimal,
            Subpass = VkImageLayout.ColorAttachmentOptimal,
            Final = VkImageLayout.ShaderReadOnlyOptimal,

        }, new AttachmentDesc {

            Format = DepthFormat,
            Load = VkAttachmentLoadOp.Load,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.DepthStencilReadOnlyOptimal,
            Subpass = VkImageLayout.DepthStencilReadOnlyOptimal,
            Final = VkImageLayout.DepthStencilReadOnlyOptimal,

        });

        OutputExtent = output;

        Create(extent);

    }

    private VkRenderPass CreateScenePass(AttachmentDesc color, AttachmentDesc depth) => RateTexel > 0 ? RenderPasses.CreateAdaptive(_device, color, depth, RateTexel) : RenderPasses.Create(_device, color, depth);

    private static AttachmentDesc Prepass(VkFormat format) => new() {

        Format = format,
        Load = VkAttachmentLoadOp.Clear,
        Store = VkAttachmentStoreOp.Store,
        Initial = VkImageLayout.Undefined,
        Subpass = VkImageLayout.ColorAttachmentOptimal,
        Final = VkImageLayout.ShaderReadOnlyOptimal,

    };

    // Pixels across a tile of the shading rate image, or zero when every pixel is shaded on its own.
    public int RateTexel { get; }

    public RenderTexture? Rate => _rate;

    // The ground's own rates: it is smooth between the trees that need every pixel.
    public RenderTexture? GroundRate => _groundRate;

    // Depth plus screen-space velocity for temporal reprojection, and which terrain triangle each pixel shows.
    public VkRenderPass DepthPass { get; }

    // Clears the colour and lays the terrain down over read-only depth.
    public VkRenderPass GroundPass { get; }

    // Colour and depth; pipelines built against it also work in TransparentPass.
    public VkRenderPass OpaquePass { get; }

    public VkRenderPass TransparentPass { get; }

    public VkFramebuffer DepthFramebuffer { get; private set; }

    public VkFramebuffer Framebuffer { get; private set; }

    public VkFramebuffer GroundFramebuffer { get; private set; }

    // The scene's resolution; temporal anti-aliasing resolves it to OutputExtent, which the effects after it work at.
    public VkExtent2D Extent { get; private set; }

    public VkExtent2D OutputExtent { get; private set; }

    public VkImageView ColorView => _colorView.VkImageView;

    public VkImageView DepthView => _depthView.VkImageView;

    public VkImageView VelocityView => _velocityView.VkImageView;

    public VkImageView GroundView => _groundView.VkImageView;

    // What tonemapping and its inputs read: the scene colour, or the output of the last effect chained after it.
    public VkImageView PostView { get; private set; }

    public VkImageLayout PostLayout { get; private set; }

    // Effects chain in pass order, each reading the current PostView before publishing its own output here.
    public void SetPost(VkImageView view, VkImageLayout layout) {

        PostView = view;
        PostLayout = layout;

    }

    public void Resize(VkExtent2D extent, VkExtent2D output) {

        OutputExtent = output;

        DestroyTargets();
        Create(extent);

    }

    private unsafe void Create(VkExtent2D extent) {

        Extent = extent;

        var color = CreateImage("HdrColor", ColorFormat, VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit | VkImageUsageFlags.StorageBit | VkImageUsageFlags.TransferSrcBit);
        var depth = CreateImage("HdrDepth", DepthFormat, VkImageUsageFlags.DepthStencilAttachmentBit | VkImageUsageFlags.SampledBit);

        _color = color;
        _colorView = color.CreateImageView(VkImageViewType._2D, color.GetFullRange(VkImageAspectFlags.ColorBit), null);

        _depth = depth;
        _depthView = depth.CreateImageView(VkImageViewType._2D, depth.GetFullRange(VkImageAspectFlags.DepthBit), null);

        var velocity = CreateImage("HdrVelocity", VelocityFormat, VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit);

        _velocity = velocity;
        _velocityView = velocity.CreateImageView(VkImageViewType._2D, velocity.GetFullRange(VkImageAspectFlags.ColorBit), null);

        var ground = CreateImage("HdrGround", GroundFormat, VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit);

        _ground = ground;
        _groundView = ground.CreateImageView(VkImageViewType._2D, ground.GetFullRange(VkImageAspectFlags.ColorBit), null);

        SetPost(_colorView.VkImageView, VkImageLayout.ShaderReadOnlyOptimal);

        if (RateTexel > 0) {

            _rate = CreateRate("ShadingRate");
            _groundRate = CreateRate("GroundShadingRate");

        }

        var attachments = stackalloc VkImageView[3];

        attachments[0] = _colorView.VkImageView;
        attachments[1] = _depthView.VkImageView;
        attachments[2] = _rate?.View ?? default;

        Framebuffer = _device.CreateFramebuffer(new VkFramebufferCreateInfo {

            RenderPass = OpaquePass,
            AttachmentCount = _rate is null ? 2 : 3,
            Attachments = attachments,
            Width = extent.Width,
            Height = extent.Height,
            Layers = 1,

        }, null);

        attachments[2] = _groundRate?.View ?? default;

        GroundFramebuffer = _device.CreateFramebuffer(new VkFramebufferCreateInfo {

            RenderPass = GroundPass,
            AttachmentCount = _groundRate is null ? 2 : 3,
            Attachments = attachments,
            Width = extent.Width,
            Height = extent.Height,
            Layers = 1,

        }, null);

        attachments[0] = _velocityView.VkImageView;
        attachments[1] = _groundView.VkImageView;
        attachments[2] = _depthView.VkImageView;

        DepthFramebuffer = _device.CreateFramebuffer(new VkFramebufferCreateInfo {

            RenderPass = DepthPass,
            AttachmentCount = 3,
            Attachments = attachments,
            Width = extent.Width,
            Height = extent.Height,
            Layers = 1,

        }, null);

    }

    private RenderTexture CreateRate(string name) => new(_device, name, RateFormat, (Extent.Width + RateTexel - 1) / RateTexel, (Extent.Height + RateTexel - 1) / RateTexel, extraUsage: VkImageUsageFlags.FragmentShadingRateAttachmentBitKHR);

    private ImageEx CreateImage(string name, VkFormat format, VkImageUsageFlags usage) {

        return _device.CreateImage(new ImageEx.CreateInfo {

            Name = name,
            ImageType = VkImageType._2D,
            ImageFormat = format,
            ImageExtent = new VkExtent3D { Width = Extent.Width, Height = Extent.Height, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = usage,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

    }

    private void DestroyTargets() {

        _device.DestroyFramebuffer(Framebuffer, null);
        _device.DestroyFramebuffer(GroundFramebuffer, null);
        _device.DestroyFramebuffer(DepthFramebuffer, null);

        _colorView.Dispose();
        _color?.Dispose();
        _depthView.Dispose();
        _depth?.Dispose();
        _velocityView.Dispose();
        _velocity?.Dispose();
        _groundView.Dispose();
        _ground?.Dispose();
        _rate?.Dispose();
        _groundRate?.Dispose();

        _velocity = null;
        _ground = null;
        _color = null;
        _depth = null;

    }

    public void Dispose() {

        DestroyTargets();

        _device.DestroyRenderPass(DepthPass, null);
        _device.DestroyRenderPass(OpaquePass, null);
        _device.DestroyRenderPass(GroundPass, null);
        _device.DestroyRenderPass(TransparentPass, null);

    }

}
