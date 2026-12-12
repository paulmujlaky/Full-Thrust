using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Terrain;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Terrain;

// Baked terrain tiles resident on the GPU: one array layer per tile in albedo, height and cover arrays, recycled least recently used first.
public sealed class TerrainTileAtlas : IDisposable {

    public const int UploadsPerFrame = 8;

    private const int Size = TerrainTileFormat.Size;

    private static readonly int AlbedoStride = Align(TerrainTileFormat.AlbedoBytes);
    private static readonly int HeightStride = Align(TerrainTileFormat.Texels * sizeof(float));
    private static readonly int CoverStride = Align(TerrainTileFormat.Texels);
    private static readonly int TileStride = AlbedoStride + HeightStride + CoverStride;

    private readonly DeviceEx _device;

    private readonly ImageEx _albedo;
    private readonly ImageEx _height;
    private readonly ImageEx _cover;
    private readonly ImageViewEx _albedoView;
    private readonly ImageViewEx _heightView;
    private readonly ImageViewEx _coverView;

    private readonly BufferEx[] _staging = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _stagingMapped = new MappedMemory[Renderer.FramesInFlight];

    // Resident tiles map to their layer; tiles being read on a worker map to -1.
    private readonly Dictionary<ulong, int> _layerOf;
    private readonly Layer[] _layers;
    private readonly int[] _free;

    private int _freeCount;
    private int _clock;
    private long _frame;
    private int _uploads;
    private int _frameIndex;
    private CommandBuffer _cmd;

    private struct Layer {

        public ulong Key;
        public long LastUsed;
        public bool Pinned;

    }

    public TerrainTileAtlas(DeviceEx device, GpuUploader uploader, int capacity) {

        _device = device;

        Capacity = capacity;

        RequireFormat(device, VkFormat.Bc1RGBSRGBBlock, true);
        RequireFormat(device, VkFormat.R32SFloat, true);
        RequireFormat(device, VkFormat.R8UInt, false);

        _layerOf = new Dictionary<ulong, int>(capacity * 2);
        _layers = new Layer[capacity];
        _free = new int[capacity];

        for (var i = 0; i < capacity; i++) {

            _free[i] = capacity - 1 - i;

        }

        _freeCount = capacity;

        _albedo = CreateImage(device, "TerrainTileAlbedo", VkFormat.Bc1RGBSRGBBlock, TerrainTileFormat.AlbedoMips, capacity);
        _height = CreateImage(device, "TerrainTileHeight", VkFormat.R32SFloat, 1, capacity);
        _cover = CreateImage(device, "TerrainTileCover", VkFormat.R8UInt, 1, capacity);

        _albedoView = _albedo.CreateImageView(VkImageViewType._2DArray, _albedo.GetFullRange(VkImageAspectFlags.ColorBit), null);
        _heightView = _height.CreateImageView(VkImageViewType._2DArray, _height.GetFullRange(VkImageAspectFlags.ColorBit), null);
        _coverView = _cover.CreateImageView(VkImageViewType._2DArray, _cover.GetFullRange(VkImageAspectFlags.ColorBit), null);

        // Every layer starts readable, so the descriptor is valid before any tile arrives; unloaded layers are never sampled.
        Span<VkImageMemoryBarrier> barriers = [

            Barrier(_albedo.VkImage, 0, capacity, TerrainTileFormat.AlbedoMips, VkImageLayout.Undefined, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.None, VkAccessFlags.ShaderReadBit),
            Barrier(_height.VkImage, 0, capacity, 1, VkImageLayout.Undefined, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.None, VkAccessFlags.ShaderReadBit),
            Barrier(_cover.VkImage, 0, capacity, 1, VkImageLayout.Undefined, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.None, VkAccessFlags.ShaderReadBit),

        ];

        uploader.Commands.PipelineBarrier(VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [], [], barriers);
        uploader.Flush();

        for (var i = 0; i < _staging.Length; i++) {

            _staging[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "TerrainTileStaging",
                BufferSize = new ByteSize((nuint)(UploadsPerFrame * TileStride)),
                BufferUsage = VkBufferUsageFlags.TransferSrcBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _stagingMapped[i] = _staging[i].Map();

        }

    }

    public int Capacity { get; }

    public int Resident => Capacity - _freeCount;

    public int Uploads { get; private set; }

    public VkImageView AlbedoView => _albedoView.VkImageView;

    public VkImageView HeightView => _heightView.VkImageView;

    public VkImageView CoverView => _coverView.VkImageView;

    public bool CanUpload => _uploads < UploadsPerFrame;

    public void BeginFrame(long frame, CommandBuffer cmd, int frameIndex) {

        _frame = frame;
        _cmd = cmd;
        _frameIndex = frameIndex;
        _uploads = 0;

    }

    public void EndFrame() {

        Uploads = _uploads;

    }

    // The tile's layer, marked as used this frame, or -1 when it is not resident.
    public int Use(ulong key) {

        if (!_layerOf.TryGetValue(key, out var layer) || layer < 0) {

            return -1;

        }

        _layers[layer].LastUsed = _frame;

        return layer;

    }

    // True when the tile is resident or already being read.
    public bool Knows(ulong key) => _layerOf.ContainsKey(key);

    public void MarkLoading(ulong key) => _layerOf[key] = -1;

    public void CancelLoading(ulong key) {

        if (_layerOf.TryGetValue(key, out var layer) && layer < 0) {

            _layerOf.Remove(key);

        }

    }

    // Records the copy of a tile read on a worker into a free or stale layer; false if none can be had this frame.
    public bool Upload(ulong key, bool pinned, ReadOnlySpan<byte> albedo, ReadOnlySpan<float> height, ReadOnlySpan<byte> cover) {

        if (_uploads >= UploadsPerFrame) {

            return false;

        }

        var layer = Allocate();

        if (layer < 0) {

            _layerOf.Remove(key);

            return false;

        }

        var staging = _stagingMapped[_frameIndex].AsSpan<byte>();
        var offset = _uploads * TileStride;

        albedo.CopyTo(staging.Slice(offset, TerrainTileFormat.AlbedoBytes));
        MemoryMarshal.AsBytes(height).CopyTo(staging.Slice(offset + AlbedoStride, TerrainTileFormat.Texels * sizeof(float)));
        cover.CopyTo(staging.Slice(offset + AlbedoStride + HeightStride, TerrainTileFormat.Texels));

        var buffer = _staging[_frameIndex].VkBuffer;

        // The layer was last read more than the frames in flight ago, so its old contents can be discarded without waiting.
        Span<VkImageMemoryBarrier> toCopy = [

            Barrier(_albedo.VkImage, layer, 1, TerrainTileFormat.AlbedoMips, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, VkAccessFlags.None, VkAccessFlags.TransferWriteBit),
            Barrier(_height.VkImage, layer, 1, 1, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, VkAccessFlags.None, VkAccessFlags.TransferWriteBit),
            Barrier(_cover.VkImage, layer, 1, 1, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, VkAccessFlags.None, VkAccessFlags.TransferWriteBit),

        ];

        _cmd.PipelineBarrier(VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [], [], toCopy);

        Span<VkBufferImageCopy> mips = stackalloc VkBufferImageCopy[TerrainTileFormat.AlbedoMips];

        for (var mip = 0; mip < TerrainTileFormat.AlbedoMips; mip++) {

            var size = TerrainTileFormat.MipSize(mip);

            mips[mip] = Copy(offset + TerrainTileFormat.MipOffset(mip), layer, mip, size);

        }

        _cmd.CopyBufferToImage(buffer, _albedo.VkImage, VkImageLayout.TransferDstOptimal, mips);
        _cmd.CopyBufferToImage(buffer, _height.VkImage, VkImageLayout.TransferDstOptimal, [Copy(offset + AlbedoStride, layer, 0, Size)]);
        _cmd.CopyBufferToImage(buffer, _cover.VkImage, VkImageLayout.TransferDstOptimal, [Copy(offset + AlbedoStride + HeightStride, layer, 0, Size)]);

        Span<VkImageMemoryBarrier> toRead = [

            Barrier(_albedo.VkImage, layer, 1, TerrainTileFormat.AlbedoMips, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit),
            Barrier(_height.VkImage, layer, 1, 1, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit),
            Barrier(_cover.VkImage, layer, 1, 1, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit),

        ];

        _cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [], [], toRead);

        _layers[layer] = new Layer { Key = key, LastUsed = _frame, Pinned = pinned };
        _layerOf[key] = layer;
        _uploads++;

        return true;

    }

    // A free layer, else the least recently used unpinned one that no frame in flight can still read.
    private int Allocate() {

        if (_freeCount > 0) {

            return _free[--_freeCount];

        }

        for (var i = 0; i < Capacity; i++) {

            var layer = _clock;

            _clock = (_clock + 1) % Capacity;

            ref var entry = ref _layers[layer];

            if (!entry.Pinned && entry.LastUsed < _frame - Renderer.FramesInFlight - 1) {

                _layerOf.Remove(entry.Key);

                return layer;

            }

        }

        return -1;

    }

    private static VkBufferImageCopy Copy(int offset, int layer, int mip, int size) => new() {

        BufferOffset = new ByteSize64((ulong)offset),
        ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = mip, BaseArrayLayer = layer, LayerCount = 1 },
        ImageExtent = new VkExtent3D { Width = size, Height = size, Depth = 1 },

    };

    private static VkImageMemoryBarrier Barrier(VkImage image, int layer, int layers, int mips, VkImageLayout from, VkImageLayout to, VkAccessFlags src, VkAccessFlags dst) => new() {

        SrcAccessMask = src,
        DstAccessMask = dst,
        OldLayout = from,
        NewLayout = to,
        SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
        DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
        Image = image,
        SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = mips, BaseArrayLayer = layer, LayerCount = layers },

    };

    private static ImageEx CreateImage(DeviceEx device, string name, VkFormat format, int mips, int layers) => device.CreateImage(new ImageEx.CreateInfo {

        Name = name,
        ImageType = VkImageType._2D,
        ImageFormat = format,
        ImageExtent = new VkExtent3D { Width = Size, Height = Size, Depth = 1 },
        ImageMipLevels = mips,
        ImageArrayLayers = layers,
        ImageSamples = VkSampleCountFlags._1Bit,
        ImageTiling = VkImageTiling.Optimal,
        ImageUsage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.SampledBit,
        AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

    });

    private static void RequireFormat(DeviceEx device, VkFormat format, bool filtered) {

        var features = device.PhysicalDevice.GetFormatProperties(format).OptimalTilingFeatures;
        var needed = VkFormatFeatureFlags.SampledImageBit | VkFormatFeatureFlags.TransferDstBit | (filtered ? VkFormatFeatureFlags.SampledImageFilterLinearBit : VkFormatFeatureFlags.None);

        if ((features & needed) != needed) {

            throw new NotSupportedException($"The GPU cannot sample {format} terrain tiles.");

        }

    }

    // Copies into compressed images need offsets on a block boundary; sixteen bytes suits every format here.
    private static int Align(int bytes) => (bytes + 15) & ~15;

    public void Dispose() {

        for (var i = 0; i < _staging.Length; i++) {

            _stagingMapped[i].Dispose();
            _staging[i].Dispose();

        }

        _albedoView.Dispose();
        _heightView.Dispose();
        _coverView.Dispose();
        _albedo.Dispose();
        _height.Dispose();
        _cover.Dispose();

    }

}
