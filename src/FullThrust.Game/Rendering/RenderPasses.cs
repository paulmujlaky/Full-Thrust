using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

public struct AttachmentDesc {

    public VkFormat Format;

    public VkAttachmentLoadOp Load;
    public VkAttachmentStoreOp Store;

    public VkImageLayout Initial;
    public VkImageLayout Subpass;
    public VkImageLayout Final;

}

// Single-subpass render passes with broad external dependencies, so stages can be reordered freely.
public static class RenderPasses {

    private const VkPipelineStageFlags Stages = VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.EarlyFragmentTestsBit | VkPipelineStageFlags.LateFragmentTestsBit | VkPipelineStageFlags.ColorAttachmentOutputBit | VkPipelineStageFlags.TransferBit;

    private const VkAccessFlags Writes = VkAccessFlags.ColorAttachmentWriteBit | VkAccessFlags.DepthStencilAttachmentWriteBit | VkAccessFlags.ShaderWriteBit | VkAccessFlags.TransferWriteBit;

    private const VkAccessFlags Access = Writes | VkAccessFlags.ColorAttachmentReadBit | VkAccessFlags.DepthStencilAttachmentReadBit | VkAccessFlags.ShaderReadBit | VkAccessFlags.TransferReadBit;

    public static VkRenderPass Create(DeviceEx device, AttachmentDesc? color, AttachmentDesc? depth) {

        return color is { } c ? CreateMulti(device, [c], depth) : CreateMulti(device, ReadOnlySpan<AttachmentDesc>.Empty, depth);

    }

    public static unsafe VkRenderPass CreateMulti(DeviceEx device, ReadOnlySpan<AttachmentDesc> colors, AttachmentDesc? depth) {

        const int MaxColors = 4;

        if (colors.Length > MaxColors) {

            throw new ArgumentOutOfRangeException(nameof(colors), $"At most {MaxColors} colour attachments.");

        }

        var attachments = stackalloc VkAttachmentDescription[MaxColors + 1];
        var colorRefs = stackalloc VkAttachmentReference[MaxColors];
        var count = 0;

        VkAttachmentReference depthRef = default;

        foreach (var c in colors) {

            colorRefs[count] = new VkAttachmentReference { Attachment = count, Layout = c.Subpass };
            attachments[count++] = Describe(c);

        }

        if (depth is { } d) {

            depthRef = new VkAttachmentReference { Attachment = count, Layout = d.Subpass };
            attachments[count++] = Describe(d);

        }

        var subpass = new VkSubpassDescription {

            PipelineBindPoint = VkPipelineBindPoint.Graphics,
            ColorAttachmentCount = colors.Length,
            ColorAttachments = colors.Length == 0 ? null : colorRefs,
            DepthStencilAttachment = depth is null ? null : &depthRef,

        };

        var dependencies = stackalloc VkSubpassDependency[2];

        dependencies[0] = new VkSubpassDependency {

            SrcSubpass = VK.SUBPASS_EXTERNAL,
            DstSubpass = 0,
            SrcStageMask = Stages,
            DstStageMask = Stages,
            SrcAccessMask = Writes,
            DstAccessMask = Access,

        };

        dependencies[1] = new VkSubpassDependency {

            SrcSubpass = 0,
            DstSubpass = VK.SUBPASS_EXTERNAL,
            SrcStageMask = Stages,
            DstStageMask = Stages,
            SrcAccessMask = Writes,
            DstAccessMask = Access,

        };

        return device.CreateRenderPass(new VkRenderPassCreateInfo {

            AttachmentCount = count,
            Attachments = attachments,
            SubpassCount = 1,
            Subpasses = &subpass,
            DependencyCount = 2,
            Dependencies = dependencies,

        }, null);

    }

    // Colour and depth, shaded at the rates an image of texel-wide tiles gives wherever a pipeline takes them.
    public static unsafe VkRenderPass CreateAdaptive(DeviceEx device, AttachmentDesc color, AttachmentDesc depth, int texel) {

        var attachments = stackalloc VkAttachmentDescription2[3];

        attachments[0] = Describe2(color);
        attachments[1] = Describe2(depth);
        attachments[2] = Describe2(new AttachmentDesc {

            Format = HdrTarget.RateFormat,
            Load = VkAttachmentLoadOp.Load,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.General,
            Final = VkImageLayout.General,

        });

        var colorRef = new VkAttachmentReference2 { Attachment = 0, Layout = color.Subpass, AspectMask = VkImageAspectFlags.ColorBit };
        var depthRef = new VkAttachmentReference2 { Attachment = 1, Layout = depth.Subpass, AspectMask = VkImageAspectFlags.DepthBit };
        var rateRef = new VkAttachmentReference2 { Attachment = 2, Layout = VkImageLayout.General, AspectMask = VkImageAspectFlags.ColorBit };

        var rate = new VkFragmentShadingRateAttachmentInfoKHR {

            FragmentShadingRateAttachment = &rateRef,
            ShadingRateAttachmentTexelSize = new VkExtent2D { Width = texel, Height = texel },

        };

        var subpass = new VkSubpassDescription2 {

            Next = &rate,
            PipelineBindPoint = VkPipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            ColorAttachments = &colorRef,
            DepthStencilAttachment = &depthRef,

        };

        var dependencies = stackalloc VkSubpassDependency2[2];

        dependencies[0] = new VkSubpassDependency2 { SrcSubpass = VK.SUBPASS_EXTERNAL, DstSubpass = 0, SrcStageMask = Stages, DstStageMask = Stages, SrcAccessMask = Writes, DstAccessMask = Access };
        dependencies[1] = new VkSubpassDependency2 { SrcSubpass = 0, DstSubpass = VK.SUBPASS_EXTERNAL, SrcStageMask = Stages, DstStageMask = Stages, SrcAccessMask = Writes, DstAccessMask = Access };

        return device.CreateRenderPass2(new VkRenderPassCreateInfo2 {

            AttachmentCount = 3,
            Attachments = attachments,
            SubpassCount = 1,
            Subpasses = &subpass,
            DependencyCount = 2,
            Dependencies = dependencies,

        }, null);

    }

    private static VkAttachmentDescription2 Describe2(in AttachmentDesc a) {

        return new VkAttachmentDescription2 {

            Format = a.Format,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = a.Load,
            StoreOp = a.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = a.Initial,
            FinalLayout = a.Final,

        };

    }

    private static VkAttachmentDescription Describe(in AttachmentDesc a) {

        return new VkAttachmentDescription {

            Format = a.Format,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = a.Load,
            StoreOp = a.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = a.Initial,
            FinalLayout = a.Final,

        };

    }

}
