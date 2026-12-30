using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Assets;
using FullThrust.Core.Rendering;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Scatter;

// The scatter models' textures: a small copy of each is always there, the whole of one only while the camera sees something wearing it up close.
public sealed class ScatterTextures : IDisposable {

    // Texels a side of the small copies: as many as anything past its first mesh level shows.
    private const int SeedSide = 128;

    private const long Budget = 224L << 20;
    private const long FrameBytes = 12L << 20;
    private const int MaxLoading = 4;

    // Frames a texture outlives its last sighting, so that looking away and back costs nothing.
    private const int Linger = 1200;

    private readonly DeviceEx _device;

    private readonly List<Entry> _entries = [];
    private readonly Dictionary<string, int> _slots = [];
    private readonly Queue<(long Frame, IDisposable Resource)> _retired = [];

    private long _resident;
    private int _loading;

    public ScatterTextures(DeviceEx device) {

        _device = device;

    }

    public int Count => _entries.Count;

    // Nothing in view still waits for its texture.
    public bool Settled { get; private set; } = true;

    public VkImageView View(int slot) {

        var entry = _entries[Math.Min(slot, _entries.Count - 1)];

        return (entry.Whole ?? entry.Seed).View;

    }

    public int Add(GpuTexture texture) {

        _entries.Add(new Entry { Seed = texture });

        return _entries.Count - 1;

    }

    // Generated plants embed the same bark and foliage in every variant; each image is held once.
    public int Add(GpuUploader uploader, CookedTexture texture) {

        if (_slots.TryGetValue(texture.Key, out var slot)) {

            return slot;

        }

        var levels = texture.Load();
        var (skipped, offset) = (0, 0);

        while (Math.Max(texture.Width, texture.Height) >> skipped > SeedSide) {

            offset += LevelBytes(texture, skipped++);

        }

        slot = Add(new GpuTexture(uploader, texture, levels.AsSpan(offset), skipped));

        if (skipped > 0) {

            _entries[slot].Source = texture;
            _entries[slot].Bytes = levels.Length;

        }

        return _slots[texture.Key] = slot;

    }

    // The camera sees this one up close in the given frame.
    public void See(int slot, long frame) => _entries[slot].Seen = frame;

    // Once a frame, before anything is drawn: drops what went unseen, takes in what was read and asks for what is missing.
    public void Update(CommandBuffer cmd, long frame) {

        while (_retired.TryPeek(out var old) && frame - old.Frame > Renderer.FramesInFlight) {

            _retired.Dequeue().Resource.Dispose();

        }

        var room = FrameBytes;
        var waiting = false;

        foreach (var entry in _entries) {

            if (entry.Source is null) {

                continue;

            }

            if (entry.Whole is not null && frame - entry.Seen > Linger) {

                Drop(entry, frame);

            }

            if (entry.Reading is { IsCompleted: true } reading && room > 0) {

                entry.Reading = null;
                _loading--;

                // A file gone or locked leaves the plant with its small copy.
                if (reading.IsCompletedSuccessfully) {

                    TakeIn(cmd, entry, reading.Result, frame);
                    room -= entry.Bytes;

                } else {

                    entry.Source = null;
                    _resident -= entry.Bytes;

                    continue;

                }

            }

            if (entry.Whole is null && entry.Reading is null && Wanted(entry, frame) && _loading < MaxLoading && MakeRoom(entry.Bytes, frame)) {

                var source = entry.Source;

                entry.Reading = Task.Run(source.Load);
                _resident += entry.Bytes;
                _loading++;

            }

            waiting |= entry.Reading is not null;

        }

        Settled = !waiting;

    }

    private static bool Wanted(Entry entry, long frame) => entry.Seen > 0 && frame - entry.Seen <= Renderer.FramesInFlight + 1;

    // Whatever has gone unseen the longest gives way first; what is in view never does.
    private bool MakeRoom(long bytes, long frame) {

        while (_resident + bytes > Budget) {

            Entry? oldest = null;

            foreach (var entry in _entries) {

                if (entry.Whole is not null && !Wanted(entry, frame) && (oldest is null || entry.Seen < oldest.Seen)) {

                    oldest = entry;

                }

            }

            if (oldest is null) {

                return false;

            }

            Drop(oldest, frame);

        }

        return true;

    }

    private void Drop(Entry entry, long frame) {

        _retired.Enqueue((frame, entry.Whole!));
        _resident -= entry.Bytes;
        entry.Whole = null;

    }

    private void TakeIn(CommandBuffer cmd, Entry entry, byte[] levels, long frame) {

        var staging = _device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "Scatter.Staging",
            BufferSize = new ByteSize((nuint)levels.Length),
            BufferUsage = VkBufferUsageFlags.TransferSrcBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        using (var mapped = staging.Map()) {

            levels.CopyTo(mapped.AsSpan<byte>());

        }

        entry.Whole = new GpuTexture(_device, staging.VkBuffer, cmd, entry.Source!);
        _retired.Enqueue((frame, staging));

    }

    private static int LevelBytes(CookedTexture texture, int level) {

        var across = (Math.Max(1, texture.Width >> level) + 3) / 4;
        var down = (Math.Max(1, texture.Height >> level) + 3) / 4;

        return across * down * BlockCompression.Bc7BlockBytes;

    }

    public void Dispose() {

        foreach (var entry in _entries) {

            entry.Seed.Dispose();
            entry.Whole?.Dispose();

        }

        foreach (var (_, resource) in _retired) {

            resource.Dispose();

        }

    }

    private sealed class Entry {

        public required GpuTexture Seed;

        // Null where the small copy is all there is.
        public CookedTexture? Source;
        public int Bytes;

        public GpuTexture? Whole;
        public Task<byte[]>? Reading;

        public long Seen;

    }

}
