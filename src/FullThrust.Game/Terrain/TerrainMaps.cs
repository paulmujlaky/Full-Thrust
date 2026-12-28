using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Terrain;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Terrain;

// The ground textures of every chunk slot: one array a map, one layer a slot, laid out as TerrainMapBuilder writes them.
public sealed class TerrainMaps : IDisposable {

    public const int Count = TerrainMapBuilder.Maps + 1;

    private const int Tone = TerrainMapBuilder.Maps;

    private readonly DeviceEx _device;
    private readonly ImageEx[] _images = new ImageEx[Count];
    private readonly ImageViewEx[] _views = new ImageViewEx[Count];

    private readonly List<VkImageMemoryBarrier> _before = [];
    private readonly List<VkImageMemoryBarrier> _after = [];
    private readonly VkBufferImageCopy[] _copies = new VkBufferImageCopy[TerrainMapBuilder.Levels];
    private readonly VkBufferImageCopy[] _toneCopies = new VkBufferImageCopy[TerrainMapBuilder.ToneLevels];

    public TerrainMaps(DeviceEx device, GpuUploader uploader, int slots) {

        _device = device;

        var all = new VkImageMemoryBarrier[Count];

        for (var i = 0; i < Count; i++) {

            var side = Extent(i);

            _images[i] = device.CreateImage(new ImageEx.CreateInfo {

                Name = i == Tone ? "TerrainTone" : $"TerrainMap{i}",
                ImageType = VkImageType._2D,
                ImageFormat = i == Tone ? VkFormat.R8G8B8A8UNorm : VkFormat.Bc5UNormBlock,
                ImageExtent = new VkExtent3D { Width = side, Height = side, Depth = 1 },
                ImageMipLevels = LevelsOf(i),
                ImageArrayLayers = slots,
                ImageSamples = VkSampleCountFlags._1Bit,
                ImageTiling = VkImageTiling.Optimal,
                ImageUsage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.SampledBit,

                AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

            });

            _views[i] = _images[i].CreateImageView(VkImageViewType._2DArray, _images[i].GetFullRange(VkImageAspectFlags.ColorBit), null);

            all[i] = Barrier(i, 0, slots, VkImageLayout.Undefined, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.None, VkAccessFlags.ShaderReadBit);

        }

        uploader.Commands.PipelineBarrier(VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [], [], all);

        // Clamped, though the border texels keep every read inside anyway.
        Sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,

            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

            MaxLod = TerrainMapBuilder.Levels - 1,

        }, null);

    }

    public VkSampler Sampler { get; }

    public VkImageView View(int map) => _views[map].VkImageView;

    private static int Extent(int map) => map == Tone ? TerrainMapBuilder.ToneSide : TerrainMapBuilder.Side;

    private static int LevelsOf(int map) => map == Tone ? TerrainMapBuilder.ToneLevels : TerrainMapBuilder.Levels;

    // Notes a slot whose layers this frame's Copy calls will write.
    public void Expect(int slot) {

        for (var i = 0; i < Count; i++) {

            _before.Add(Barrier(i, slot, 1, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.TransferDstOptimal, VkAccessFlags.ShaderReadBit, VkAccessFlags.TransferWriteBit));
            _after.Add(Barrier(i, slot, 1, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit));

        }

    }

    public void Begin(CommandBuffer cmd) => Flush(cmd, _before, VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.TransferBit);

    public void End(CommandBuffer cmd) => Flush(cmd, _after, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit);

    private static void Flush(CommandBuffer cmd, List<VkImageMemoryBarrier> barriers, VkPipelineStageFlags from, VkPipelineStageFlags to) {

        if (barriers.Count == 0) {

            return;

        }

        cmd.PipelineBarrier(from, to, VkDependencyFlags.None, [], [], System.Runtime.InteropServices.CollectionsMarshal.AsSpan(barriers));
        barriers.Clear();

    }

    // Copies one chunk's textures out of a buffer, where TerrainMapBuilder's bytes start at offset.
    public void Copy(CommandBuffer cmd, VkBuffer source, long offset, int slot) {

        for (var i = 0; i < Count; i++) {

            var copies = i == Tone ? _toneCopies : _copies;

            for (var level = 0; level < copies.Length; level++) {

                var side = Extent(i) >> level;

                copies[level] = new VkBufferImageCopy {

                    BufferOffset = new ByteSize64((ulong)offset),
                    ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = slot, LayerCount = 1 },
                    ImageExtent = new VkExtent3D { Width = side, Height = side, Depth = 1 },

                };

                offset += i == Tone ? TerrainMapBuilder.ToneLevelBytes(level) : TerrainMapBuilder.LevelBytes(level);

            }

            cmd.CopyBufferToImage(source, _images[i].VkImage, VkImageLayout.TransferDstOptimal, copies);

        }

    }

    private VkImageMemoryBarrier Barrier(int map, int layer, int layers, VkImageLayout from, VkImageLayout to, VkAccessFlags before, VkAccessFlags after) => new() {

        SrcAccessMask = before,
        DstAccessMask = after,

        OldLayout = from,
        NewLayout = to,

        SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
        DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,

        Image = _images[map].VkImage,
        SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = LevelsOf(map), BaseArrayLayer = layer, LayerCount = layers },

    };

    public void Dispose() {

        _device.DestroySampler(Sampler, null);

        for (var i = 0; i < Count; i++) {

            _views[i].Dispose();
            _images[i].Dispose();

        }

    }

}
