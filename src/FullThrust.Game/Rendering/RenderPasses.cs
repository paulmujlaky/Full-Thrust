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
