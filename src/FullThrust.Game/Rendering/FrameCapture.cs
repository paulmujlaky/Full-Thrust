using Brutal;
using Brutal.Logging;
using Brutal.StbApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

// Copies a presented swapchain image to a PNG, which stalls the GPU; a run of them is also laid out on one sheet, row by row.
public sealed class FrameCapture : IDisposable {

    // Pictures to a row of the sheet, and pixels across each at most.
    public const int Across = 5;

    private const int TileWidth = 400;

    private static readonly LogCategory Log = LogCategory.Make("Capture");

    private readonly VulkanContext _context;

    private BufferEx _readback;
    private bool _hasReadback;
    private nuint _readbackBytes;

    private string? _pendingPath;
    private string? _recordedPath;

    private VkExtent2D _recordedExtent;
    private VkFormat _recordedFormat;

    private readonly List<Task> _writing = [];
    private readonly List<byte[]> _tiles = [];

    private bool _collects;
    private int _tileWidth;
    private int _tileHeight;

    public FrameCapture(VulkanContext context) {

        _context = context;

    }

    public bool IsPending => _pendingPath is not null;

    public void Request(string path) => _pendingPath = path;

    public void Record(CommandBuffer cmd, VkImage image, VkExtent2D extent, VkFormat format) {

        if (_pendingPath is null) {

            return;

        }

        var size = ByteSize.Of<uint>(extent.Width * extent.Height);

        if (!_hasReadback || _readbackBytes < size.Bytes) {

            if (_hasReadback) {

                _readback.Dispose();

            }

            _readbackBytes = size.Bytes;
            _hasReadback = true;

            _readback = _context.Device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "CaptureReadback",
                BufferSize = size,
                BufferUsage = VkBufferUsageFlags.TransferDstBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

        }

        var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 };

        cmd.PipelineBarrier(VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [], [], [

            new VkImageMemoryBarrier {

                SrcAccessMask = VkAccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = VkAccessFlags.TransferReadBit,
                OldLayout = VkImageLayout.PresentSrcKHR,
                NewLayout = VkImageLayout.TransferSrcOptimal,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = image,
                SubresourceRange = range,

            },

        ]);

        cmd.CopyImageToBuffer(image, VkImageLayout.TransferSrcOptimal, _readback.VkBuffer, [

            new VkBufferImageCopy {

                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                ImageExtent = new VkExtent3D { Width = extent.Width, Height = extent.Height, Depth = 1 },

            },

        ]);

        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.BottomOfPipeBit, VkDependencyFlags.None, [], [], [

            new VkImageMemoryBarrier {

                SrcAccessMask = VkAccessFlags.TransferReadBit,
                DstAccessMask = VkAccessFlags.None,
                OldLayout = VkImageLayout.TransferSrcOptimal,
                NewLayout = VkImageLayout.PresentSrcKHR,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = image,
                SubresourceRange = range,

            },

        ]);

        _recordedPath = _pendingPath;
        _recordedExtent = extent;
        _recordedFormat = format;
        _pendingPath = null;

    }

    public void CompleteAfterSubmit() {

        if (_recordedPath is null || !_hasReadback) {

            return;

        }

        _context.GraphicsQueue.WaitIdle();

        var width = _recordedExtent.Width;
        var height = _recordedExtent.Height;
        var pixels = new byte[width * height * 4];

        using (var mapped = _readback.Map()) {

            mapped.AsSpan<byte>()[..pixels.Length].CopyTo(pixels);

        }

        var swapRedBlue = _recordedFormat is VkFormat.B8G8R8A8SRGB or VkFormat.B8G8R8A8UNorm;

        for (var i = 0; i < pixels.Length; i += 4) {

            if (swapRedBlue) {

                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);

            }

            pixels[i + 3] = 255;

        }

        var path = _recordedPath;

        if (_collects) {

            _tiles.Add(Shrink(pixels, (int)width, (int)height));

        }

        _writing.Add(Task.Run(() => Write(path, width, height, pixels)));
        _recordedPath = null;

    }

    // Pictures left from an earlier run there would pass for this one's.
    public void BeginRun(string directory) {

        Directory.CreateDirectory(directory);

        foreach (var old in Directory.EnumerateFiles(directory, "frame-*.png").ToArray()) {

            File.Delete(old);

        }

        _collects = true;

    }

    public void EndRun(string sheet) {

        _collects = false;
        Task.WaitAll(_writing);

        if (_tiles.Count == 0) {

            return;

        }

        var width = _tileWidth * Math.Min(_tiles.Count, Across);
        var height = _tileHeight * ((_tiles.Count + Across - 1) / Across);
        var pixels = new byte[width * height * 4];

        for (var i = 0; i < _tiles.Count; i++) {

            var left = i % Across * _tileWidth;
            var top = i / Across * _tileHeight;

            for (var y = 0; y < _tileHeight; y++) {

                _tiles[i].AsSpan(y * _tileWidth * 4, _tileWidth * 4).CopyTo(pixels.AsSpan(((top + y) * width + left) * 4));

            }

        }

        Write(sheet, width, height, pixels);
        _tiles.Clear();

    }

    private byte[] Shrink(byte[] pixels, int width, int height) {

        var by = Math.Max((width + TileWidth - 1) / TileWidth, 1);

        (_tileWidth, _tileHeight) = (width / by, height / by);

        var tile = new byte[_tileWidth * _tileHeight * 4];

        for (var i = 0; i < tile.Length; i++) {

            var (x, y) = (i / 4 % _tileWidth * by, i / 4 / _tileWidth * by);
            var sum = 0;

            for (var n = 0; n < by * by; n++) {

                sum += pixels[((y + n / by) * width + x + n % by) * 4 + i % 4];

            }

            tile[i] = (byte)(sum / (by * by));

        }

        return tile;

    }

    private static void Write(string path, int width, int height, byte[] pixels) {

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        if (!Stb.WritePng(path, width, height, 4, pixels)) {

            Log.Error($"Failed to write {path}");

        }

    }

    public void Dispose() {

        Task.WaitAll(_writing);

        if (_hasReadback) {

            _readback.Dispose();

        }

    }

}
