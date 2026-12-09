namespace FullThrust.Core.Terrain;

// Entries are seqlocked so resident lookups take no lock and allocate nothing; readers retry if a reload raced them.
public sealed class TerrainTileCache {

    public sealed class Entry {

        public readonly short[] Height = new short[TerrainTileFormat.Texels];
        public readonly byte[] Cover = new byte[TerrainTileFormat.Texels];

        // Pack index of the tile held, -1 when empty.
        public int Tile = -1;

        // Odd while loading.
        public int Version;

        public long LastUsed;

        public bool IsCurrent(int tile, int version) {

            Interlocked.MemoryBarrier();

            return Volatile.Read(ref Version) == version && Tile == tile;

        }

    }

    [ThreadStatic]
    private static byte[]? _scratch;

    private readonly TerrainTilePack _pack;
    private readonly Entry[] _entries;
    private readonly Dictionary<int, int> _slotOf;
    private readonly Lock _lock = new();

    private long _clock;

    public TerrainTileCache(TerrainTilePack pack, int capacity) {

        _pack = pack;
        _entries = new Entry[capacity];
        _slotOf = new Dictionary<int, int>(capacity * 2);

        for (var i = 0; i < capacity; i++) {

            _entries[i] = new Entry();

        }

    }

    public long Loads { get; private set; }

    // The entry holding the tile, loading it on this thread if needed; check IsCurrent(tile, version) after reading.
    public Entry Get(int tile, out int version) {

        Entry entry;
        var load = false;

        lock (_lock) {

            if (_slotOf.TryGetValue(tile, out var slot)) {

                entry = _entries[slot];

            } else {

                slot = Victim();
                entry = _entries[slot];

                if (entry.Tile >= 0) {

                    _slotOf.Remove(entry.Tile);

                }

                Volatile.Write(ref entry.Version, entry.Version + 1);
                entry.Tile = tile;
                _slotOf[tile] = slot;
                load = true;
                Loads++;

            }

            entry.LastUsed = ++_clock;

        }

        if (load) {

            var scratch = _scratch ??= new byte[TerrainTilePack.ScratchBytes];

            try {

                _pack.ReadHeight(tile, entry.Height, scratch);
                _pack.ReadCover(tile, entry.Cover, scratch);

            } catch {

                lock (_lock) {

                    _slotOf.Remove(tile);
                    entry.Tile = -1;
                    Volatile.Write(ref entry.Version, entry.Version + 1);

                }

                throw;

            }

            Volatile.Write(ref entry.Version, entry.Version + 1);

        }

        var spin = new SpinWait();

        while (true) {

            version = Volatile.Read(ref entry.Version);

            if ((version & 1) == 0) {

                return entry;

            }

            spin.SpinOnce();

        }

    }

    // Least recently used entry that is not mid-load.
    private int Victim() {

        var best = -1;
        var oldest = long.MaxValue;

        for (var i = 0; i < _entries.Length; i++) {

            var entry = _entries[i];

            if (entry.Tile < 0) {

                return i;

            }

            if ((entry.Version & 1) == 0 && entry.LastUsed < oldest) {

                oldest = entry.LastUsed;
                best = i;

            }

        }

        return best >= 0 ? best : throw new InvalidOperationException("Every terrain tile cache entry is loading at once; raise the capacity.");

    }

}
