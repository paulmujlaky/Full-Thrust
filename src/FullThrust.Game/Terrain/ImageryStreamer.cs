using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Brutal;
using Brutal.Logging;
using Brutal.Numerics;
using Brutal.StbApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Terrain;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Terrain;

[InlineArray(ImageryStreamer.Levels)]
public struct ImageryWindows {

    private float4 _element;

}

[InlineArray((ImageryStreamer.Levels + 1) / 2)]
public struct ImageryMasks {

    private int4 _element;

}

// Web Mercator map tiles around the camera, one zoom per level of a toroidal clipmap: each level keeps a window of tiles centred below the camera.
public sealed class ImageryStreamer : IDisposable {

    public const int Levels = 6;
    public const int TilesPerSide = 8;
    public const int TileTexels = 256;
    public const int Size = TilesPerSide * TileTexels;

    private const int UploadsPerFrame = 6;
    private const int RequestsInFlight = 8;
    private const int TileBytes = TileTexels * TileTexels * 4;

    private static readonly LogCategory Log = LogCategory.Make("Imagery");

    private static readonly HttpClient Http = CreateClient();

    private readonly DeviceEx _device;
    private readonly ImageryData _source;
    private readonly string _cacheFolder;
    private readonly double _radius;

    private readonly ImageEx _image;
    private readonly ImageViewEx _view;

    private readonly BufferEx[] _staging = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _stagingMapped = new MappedMemory[Renderer.FramesInFlight];

    private readonly Level[] _levels = new Level[Levels];
    private readonly ConcurrentQueue<(TileKey Key, byte[]? Pixels)> _ready = new();
    private readonly HashSet<TileKey> _pending = [];
    private readonly HashSet<TileKey> _missing = [];
    private readonly SemaphoreSlim _requests = new(RequestsInFlight);

    private long _cacheBytes = -1;

    private readonly record struct TileKey(int Zoom, int X, int Y);

    private sealed class Level {

        public int Zoom;
        public int OriginX;
        public int OriginY;
        public bool Active;
        public bool Placed;

        public readonly TileKey?[] Slots = new TileKey?[TilesPerSide * TilesPerSide];

    }

    public ImageryStreamer(DeviceEx device, GpuUploader uploader, ImageryData? source, double radius, int bodySlot) {

        _device = device;
        _source = source ?? new ImageryData();
        _radius = radius;
        _cacheFolder = Path.Combine(CacheRoot(), "imagery", Hash(_source.Url));

        BodySlot = source is null ? -1 : bodySlot;

        for (var i = 0; i < Levels; i++) {

            _levels[i] = new Level { Zoom = _source.MaxZoom - i };

        }

        var size = source is null ? 1 : Size;

        _image = device.CreateImage(new ImageEx.CreateInfo {

            Name = "ImageryClipmap",
            ImageType = VkImageType._2D,
            ImageFormat = VkFormat.R8G8B8A8SRGB,
            ImageExtent = new VkExtent3D { Width = size, Height = size, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = Levels,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.SampledBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _view = _image.CreateImageView(VkImageViewType._2DArray, _image.GetFullRange(VkImageAspectFlags.ColorBit), null);

        // Readable from the start, so the descriptor is valid; slots are only sampled once the masks mark them loaded.
        Span<VkImageMemoryBarrier> barrier = [Barrier(0, Levels, VkImageLayout.Undefined, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.None, VkAccessFlags.ShaderReadBit)];

        uploader.Commands.PipelineBarrier(VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [], [], barrier);
        uploader.Flush();

        for (var i = 0; i < _staging.Length; i++) {

            _staging[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "ImageryStaging",
                BufferSize = new ByteSize((nuint)(UploadsPerFrame * TileBytes)),
                BufferUsage = VkBufferUsageFlags.TransferSrcBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _stagingMapped[i] = _staging[i].Map();

        }

        if (source is not null) {

            Log.Info($"Imagery: {source.Url}, zoom {source.MaxZoom - Levels + 1}..{source.MaxZoom}, cache {_cacheFolder}");

        }

    }

    // The terrain body slot the imagery covers, or -1 when there is none.
    public int BodySlot { get; }

    public VkImageView View => _view.VkImageView;

    public int Pending => _pending.Count;

    public int Resident {

        get {

            var count = 0;

            foreach (var level in _levels) {

                foreach (var slot in level.Slots) {

                    count += slot.HasValue ? 1 : 0;

                }

            }

            return count;

        }

    }

    public string Attribution => _source.Attribution;

    // Moves each level's window under the camera, given in the body-fixed frame, and asks for the tiles it lacks.
    public void Prepare(double3 camera) {

        if (BodySlot < 0) {

            return;

        }

        var distance = camera.Length();
        var altitude = distance - _radius;
        var direction = camera / Math.Max(distance, 1);
        var latitude = Math.Asin(Math.Clamp(direction.Y, -1, 1));
        var longitude = Math.Atan2(-direction.Z, direction.X);

        if (Math.Abs(latitude) > 85 * Math.PI / 180) {

            foreach (var level in _levels) {

                level.Active = false;

            }

            return;

        }

        var mercatorX = longitude / (2 * Math.PI) + 0.5;
        var mercatorY = 0.5 - Math.Log(Math.Tan(Math.PI / 4 + latitude / 2)) / (2 * Math.PI);
        var wanted = new List<(double Priority, TileKey Key)>();

        for (var i = 0; i < Levels; i++) {

            var level = _levels[i];
            var tiles = 1 << level.Zoom;
            var tileMetres = 2 * Math.PI * _radius * Math.Cos(latitude) / tiles;

            // A window seen from far above its own width resolves no better than the next coarser level.
            level.Active = altitude < tileMetres * TilesPerSide * 1.5;

            if (!level.Active) {

                continue;

            }

            var x = mercatorX * tiles;
            var y = mercatorY * tiles;
            var half = TilesPerSide / 2;

            if (!level.Placed || x < level.OriginX + 2 || x >= level.OriginX + TilesPerSide - 2 || y < level.OriginY + 2 || y >= level.OriginY + TilesPerSide - 2) {

                level.OriginX = (int)Math.Floor(x) - half;
                level.OriginY = Math.Clamp((int)Math.Floor(y) - half, 0, Math.Max(tiles - TilesPerSide, 0));
                level.Placed = true;

                // Toroidal slots keep the tiles still inside the moved window.
                for (var s = 0; s < level.Slots.Length; s++) {

                    if (level.Slots[s] is { } key && !Inside(level, key)) {

                        level.Slots[s] = null;

                    }

                }

            }

            for (var ty = level.OriginY; ty < level.OriginY + TilesPerSide && ty < tiles; ty++) {

                for (var tx = level.OriginX; tx < level.OriginX + TilesPerSide; tx++) {

                    var key = new TileKey(level.Zoom, Wrap(tx, tiles), ty);

                    if (level.Slots[Slot(tx, ty)] == key || _pending.Contains(key) || _missing.Contains(key)) {

                        continue;

                    }

                    // Coarse levels first, so every place has something before the fine ones fill in; nearest tiles first within a level.
                    var dx = tx + 0.5 - x;
                    var dy = ty + 0.5 - y;

                    wanted.Add(((Levels - i) * 1000 + Math.Sqrt(dx * dx + dy * dy), key));

                }

            }

        }

        foreach (var (_, key) in wanted.OrderBy(w => w.Priority)) {

            if (_pending.Count >= RequestsInFlight * 2) {

                break;

            }

            _pending.Add(key);
            _ = Task.Run(() => Fetch(key));

        }

    }

    // Copies tiles fetched on workers into their level's slots.
    public void Upload(CommandBuffer cmd, int frameIndex) {

        var staging = _stagingMapped[frameIndex].AsSpan<byte>();
        var uploads = 0;

        while (uploads < UploadsPerFrame && _ready.TryDequeue(out var item)) {

            _pending.Remove(item.Key);

            if (item.Pixels is null) {

                _missing.Add(item.Key);

                continue;

            }

            var level = Array.Find(_levels, l => l.Zoom == item.Key.Zoom);

            if (level is null || !level.Placed) {

                continue;

            }

            // Placed in the window's own column numbering, which may run past the antimeridian.
            var column = item.Key.X;
            var tiles = 1 << level.Zoom;

            while (column < level.OriginX) {

                column += tiles;

            }

            if (column >= level.OriginX + TilesPerSide || item.Key.Y < level.OriginY || item.Key.Y >= level.OriginY + TilesPerSide) {

                continue;

            }

            var layer = Array.IndexOf(_levels, level);
            var slot = Slot(column, item.Key.Y);
            var offset = uploads * TileBytes;

            item.Pixels.CopyTo(staging.Slice(offset, TileBytes));

            Span<VkImageMemoryBarrier> toCopy = [Barrier(layer, 1, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.TransferDstOptimal, VkAccessFlags.ShaderReadBit, VkAccessFlags.TransferWriteBit)];

            cmd.PipelineBarrier(VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [], [], toCopy);

            cmd.CopyBufferToImage(_staging[frameIndex].VkBuffer, _image.VkImage, VkImageLayout.TransferDstOptimal, [new VkBufferImageCopy {

                BufferOffset = new ByteSize64((ulong)offset),
                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = 0, BaseArrayLayer = layer, LayerCount = 1 },
                ImageOffset = new VkOffset3D { X = slot % TilesPerSide * TileTexels, Y = slot / TilesPerSide * TileTexels, Z = 0 },
                ImageExtent = new VkExtent3D { Width = TileTexels, Height = TileTexels, Depth = 1 },

            }]);

            Span<VkImageMemoryBarrier> toRead = [Barrier(layer, 1, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit)];

            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [], [], toRead);

            level.Slots[slot] = item.Key;
            uploads++;

        }

    }

    // Each level's window as (first column, first row, zoom, 1 when active), and which of its slots hold their tile.
    public void Fill(ref ImageryWindows windows, ref ImageryMasks masks, ref float4 parameters) {

        parameters = new float4((float)_source.Gain, (float)_source.Saturation, BodySlot, (float)_radius);

        for (var i = 0; i < Levels; i++) {

            var level = _levels[i];
            var bits = 0UL;

            for (var s = 0; s < level.Slots.Length; s++) {

                if (level.Slots[s] is { } key && Inside(level, key)) {

                    bits |= 1UL << s;

                }

            }

            windows[i] = new float4(level.OriginX, level.OriginY, level.Zoom, level.Active && level.Placed && BodySlot >= 0 ? 1 : 0);

            var vector = masks[i / 2];

            if (i % 2 == 0) {

                vector.X = (int)(uint)bits;
                vector.Y = (int)(uint)(bits >> 32);

            } else {

                vector.Z = (int)(uint)bits;
                vector.W = (int)(uint)(bits >> 32);

            }

            masks[i / 2] = vector;

        }

    }

    private async Task Fetch(TileKey key) {

        await _requests.WaitAsync();

        byte[]? pixels = null;

        try {

            var path = Path.Combine(_cacheFolder, key.Zoom.ToString(), key.X.ToString(), key.Y + ".img");
            byte[]? bytes = null;

            if (File.Exists(path)) {

                bytes = await File.ReadAllBytesAsync(path);
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow);

            } else {

                var url = _source.Url.Replace("{z}", key.Zoom.ToString()).Replace("{x}", key.X.ToString()).Replace("{y}", key.Y.ToString());

                using var response = await Http.GetAsync(url);

                if (response.IsSuccessStatusCode) {

                    bytes = await response.Content.ReadAsByteArrayAsync();
                    Store(path, bytes);

                }

            }

            if (bytes is not null) {

                using var image = Stb.LoadFromMemory(bytes, 4);

                if (image.Width == TileTexels && image.Height == TileTexels) {

                    pixels = image.AsSpan().ToArray();

                }

            }

        } catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException) {

            Log.Warning($"Imagery tile {key.Zoom}/{key.X}/{key.Y}: {exception.Message}");

        } finally {

            _requests.Release();

        }

        _ready.Enqueue((key, pixels));

    }

    // Written beside its final name and moved into place, so a crash never leaves a torn tile in the cache.
    private void Store(string path, byte[] bytes) {

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var temporary = path + "." + Environment.CurrentManagedThreadId + ".part";

        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, true);

        if (Interlocked.Read(ref _cacheBytes) < 0) {

            Interlocked.Exchange(ref _cacheBytes, Directory.EnumerateFiles(_cacheFolder, "*.img", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length));

        }

        if (Interlocked.Add(ref _cacheBytes, bytes.Length) > _source.CacheMegabytes * 1024 * 1024) {

            Trim();

        }

    }

    private readonly Lock _trimming = new();

    // Least recently read first, down to three quarters of the budget.
    private void Trim() {

        lock (_trimming) {

            var files = new DirectoryInfo(_cacheFolder).EnumerateFiles("*.img", SearchOption.AllDirectories).OrderBy(f => f.LastAccessTimeUtc).ToList();
            var total = files.Sum(f => f.Length);
            var limit = (long)(_source.CacheMegabytes * 0.75 * 1024 * 1024);

            foreach (var file in files) {

                if (total <= limit) {

                    break;

                }

                total -= file.Length;
                file.Delete();

            }

            Interlocked.Exchange(ref _cacheBytes, total);

        }

    }

    private static bool Inside(Level level, TileKey key) {

        var tiles = 1 << level.Zoom;
        var column = key.X;

        while (column < level.OriginX) {

            column += tiles;

        }

        return key.Zoom == level.Zoom && column < level.OriginX + TilesPerSide && key.Y >= level.OriginY && key.Y < level.OriginY + TilesPerSide;

    }

    private static int Slot(int column, int row) => Wrap(row, TilesPerSide) * TilesPerSide + Wrap(column, TilesPerSide);

    private static int Wrap(int value, int period) => (value % period + period) % period;

    // Next to the repository when run from it, so the cache sits with the other generated data; else beside the executable.
    private static string CacheRoot() {

        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent) {

            if (File.Exists(Path.Combine(folder.FullName, "FullThrust.slnx"))) {

                return Path.Combine(folder.FullName, "cache");

            }

        }

        return Path.Combine(AppContext.BaseDirectory, "cache");

    }

    private static string Hash(string text) {

        var hash = 2166136261u;

        foreach (var c in text) {

            hash = (hash ^ c) * 16777619u;

        }

        return hash.ToString("x8");

    }

    private static HttpClient CreateClient() {

        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        client.DefaultRequestHeaders.UserAgent.ParseAdd("FullThrust/1.0");

        return client;

    }

    private VkImageMemoryBarrier Barrier(int layer, int layers, VkImageLayout from, VkImageLayout to, VkAccessFlags src, VkAccessFlags dst) => new() {

        SrcAccessMask = src,
        DstAccessMask = dst,
        OldLayout = from,
        NewLayout = to,
        SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
        DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
        Image = _image.VkImage,
        SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, BaseArrayLayer = layer, LayerCount = layers },

    };

    public void Dispose() {

        for (var i = 0; i < _staging.Length; i++) {

            _stagingMapped[i].Dispose();
            _staging[i].Dispose();

        }

        _view.Dispose();
        _image.Dispose();
        _requests.Dispose();

    }

}
