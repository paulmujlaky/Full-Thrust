using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering.Lighting;

// A compute-written image or volume with a mip chain, kept in the General layout: one view per level to write, one over all of them to sample.
public sealed class MipTexture : IDisposable {

    private readonly DeviceEx _device;

    private readonly string _name;
    private readonly VkFormat _format;

    private ImageEx? _image;
    private ImageViewEx _view;
    private ImageViewEx[] _levels = [];

    private bool _ready;

    public MipTexture(DeviceEx device, string name, VkFormat format, int width, int height, int maxLevels = 16, int depth = 1) {

        _device = device;
        _name = name;
        _format = format;

        MaxLevels = maxLevels;

        Create(width, height, depth);

    }

    public int MaxLevels { get; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public int Depth { get; private set; }

    public int Levels { get; private set; }

    public VkImageView View => _view.VkImageView;

    public VkImageView Level(int level) => _levels[level].VkImageView;

    // Vulkan halves each level rounding down; downsampling folds an odd last row or column into the texel beside it.
    public static int LevelSize(int size, int level) => Math.Max(1, size >> level);

    public void Resize(int width, int height) {

        if (width == Width && height == Height) {

            return;

        }

        Destroy();
        Create(width, height, Depth);

    }

    // Moves a fresh image into the General layout; does nothing afterwards.
    public void Prepare(CommandBuffer cmd) {

        if (_ready) {

            return;

        }

        cmd.PipelineBarrier(VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [], [], [

            new VkImageMemoryBarrier {

                SrcAccessMask = VkAccessFlags.None,
                DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit,
                OldLayout = VkImageLayout.Undefined,
                NewLayout = VkImageLayout.General,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = _image!.Value.VkImage,
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = Levels, LayerCount = 1 },

            },

        ]);

        _ready = true;

    }

    private void Create(int width, int height, int depth) {

        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Depth = Math.Max(1, depth);

        var largest = Math.Max(Math.Max(Width, Height), Depth);
        var volume = Depth > 1;
        var viewType = volume ? VkImageViewType._3D : VkImageViewType._2D;

        Levels = Math.Min(MaxLevels, 32 - int.LeadingZeroCount(largest));

        var image = _device.CreateImage(new ImageEx.CreateInfo {

            Name = _name,
            ImageType = volume ? VkImageType._3D : VkImageType._2D,
            ImageFormat = _format,
            ImageExtent = new VkExtent3D { Width = Width, Height = Height, Depth = Depth },
            ImageMipLevels = Levels,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.StorageBit | VkImageUsageFlags.SampledBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _image = image;
        _view = image.CreateImageView(viewType, new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = Levels, LayerCount = 1 }, null);
        _levels = new ImageViewEx[Levels];

        for (var i = 0; i < Levels; i++) {

            _levels[i] = image.CreateImageView(viewType, new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, BaseMipLevel = i, LevelCount = 1, LayerCount = 1 }, null);

        }

        _ready = false;

    }

    private void Destroy() {

        foreach (var level in _levels) {

            level.Dispose();

        }

        _view.Dispose();
        _image?.Dispose();
        _image = null;

    }

    public void Dispose() => Destroy();

}
