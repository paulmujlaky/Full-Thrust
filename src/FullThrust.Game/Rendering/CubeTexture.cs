using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

// A compute-written cube map kept in the General layout: sampled as a cube, written as six layers.
public sealed class CubeTexture : IDisposable {

    public const int Faces = 6;

    private readonly ImageEx _image;
    private readonly ImageViewEx _view;
    private readonly ImageViewEx _layers;

    private bool _ready;

    public CubeTexture(DeviceEx device, string name, VkFormat format, int size) {

        Size = size;

        _image = device.CreateImage(new ImageEx.CreateInfo {

            Name = name,
            ImageFlags = VkImageCreateFlags.CubeCompatibleBit,
            ImageType = VkImageType._2D,
            ImageFormat = format,
            ImageExtent = new VkExtent3D { Width = size, Height = size, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = Faces,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.StorageBit | VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.TransferSrcBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _view = _image.CreateImageView(VkImageViewType.Cube, _image.GetFullRange(VkImageAspectFlags.ColorBit), null);
        _layers = _image.CreateImageView(VkImageViewType._2DArray, _image.GetFullRange(VkImageAspectFlags.ColorBit), null);

    }

    public int Size { get; }

    public VkImage Image => _image.VkImage;
    public VkImageView View => _view.VkImageView;
    public VkImageView Layers => _layers.VkImageView;

    // Moves a fresh image into the General layout; does nothing afterwards.
    public void Prepare(CommandBuffer cmd) {

        if (_ready) {

            return;

        }

        cmd.PipelineBarrier(VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.AllCommandsBit, VkDependencyFlags.None, [], [], [
            new VkImageMemoryBarrier {

                SrcAccessMask = VkAccessFlags.None,
                DstAccessMask = VkAccessFlags.MemoryReadBit | VkAccessFlags.MemoryWriteBit,

                OldLayout = VkImageLayout.Undefined,
                NewLayout = VkImageLayout.General,

                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,

                Image = _image.VkImage,
                SubresourceRange = _image.GetFullRange(VkImageAspectFlags.ColorBit),

            },
        ]);

        _ready = true;

    }

    // Fills all six faces from a tightly packed buffer.
    public void Upload(CommandBuffer cmd, VkBuffer source) {

        Prepare(cmd);

        cmd.CopyBufferToImage(source, _image.VkImage, VkImageLayout.General, [Region()]);

        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.AllCommandsBit, VkDependencyFlags.None, [
            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.MemoryReadBit | VkAccessFlags.MemoryWriteBit },
        ], [], []);

    }

    public void Download(CommandBuffer cmd, VkBuffer target) {

        cmd.PipelineBarrier(VkPipelineStageFlags.AllCommandsBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [
            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.MemoryWriteBit, DstAccessMask = VkAccessFlags.TransferReadBit },
        ], [], []);

        cmd.CopyImageToBuffer(_image.VkImage, VkImageLayout.General, target, [Region()]);

    }

    private VkBufferImageCopy Region() => new() {

        ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = Faces },
        ImageExtent = new VkExtent3D { Width = Size, Height = Size, Depth = 1 },

    };

    public void Dispose() {

        _layers.Dispose();
        _view.Dispose();
        _image.Dispose();

    }

}
