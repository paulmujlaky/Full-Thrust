using System.IO.MemoryMappedFiles;
using System.Text;

namespace FullThrust.Core.Terrain;

// A place whose ground was measured finer than the rest: within Radius of the line between two points the tiles reach Level, easing to the pack below over Blend.
public readonly record struct ReliefRegion(string Name, int Level, double Latitude, double Longitude, double ToLatitude, double ToLongitude, double Radius, double Blend);

// A file of terrain tiles, found by node. Packs lie over one another: the world's, then those of single regions.
public sealed class ReliefPack : IDisposable {

    public const uint Magic = 0x4C525446;
    public const int Version = 1;

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;

    private ReliefPack(string path, MemoryMappedFile file, MemoryMappedViewAccessor view, IReadOnlyList<ReliefRegion> regions, IReadOnlyList<(ulong Key, long Offset, int Length)> tiles, int level) {

        Path = path;
        Regions = regions;
        Tiles = tiles;
        Level = level;
        _file = file;
        _view = view;

    }

    public string Path { get; }

    // The level the pack holds wherever there is land; its regions go deeper.
    public int Level { get; }

    public IReadOnlyList<ReliefRegion> Regions { get; }

    public IReadOnlyList<(ulong Key, long Offset, int Length)> Tiles { get; }

    public static ReliefPack Open(string path) {

        var length = new FileInfo(path).Length;
        var file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

        using var stream = file.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
        using var reader = new BinaryReader(stream, Encoding.UTF8);

        if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version) {

            throw new InvalidDataException($"{path} is not a terrain pack this version reads. Make it again with tools/fetch-terrain.sh.");

        }

        var index = reader.ReadInt64();

        if (index <= 0 || index >= length) {

            throw new InvalidDataException($"{path} was never finished. Make it again with tools/fetch-terrain.sh.");

        }

        stream.Position = index;

        var level = reader.ReadInt32();
        var regions = new ReliefRegion[reader.ReadInt32()];

        for (var i = 0; i < regions.Length; i++) {

            regions[i] = new ReliefRegion(reader.ReadString(), reader.ReadInt32(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());

        }

        var tiles = new (ulong, long, int)[reader.ReadInt32()];

        for (var i = 0; i < tiles.Length; i++) {

            tiles[i] = (reader.ReadUInt64(), reader.ReadInt64(), reader.ReadInt32());

        }

        return new ReliefPack(path, file, view, regions, tiles, level);

    }

    public unsafe void Read(long offset, int length, ReliefTile tile, ref byte[] scratch) {

        byte* start = null;

        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);

        try {

            tile.Unpack(new ReadOnlySpan<byte>(start + _view.PointerOffset + offset, length), ref scratch);

        } finally {

            _view.SafeMemoryMappedViewHandle.ReleasePointer();

        }

    }

    public void Dispose() {

        _view.Dispose();
        _file.Dispose();

    }

}

// Tiles are added in any order and from any thread; the index is written last, so a broken bake never passes for a whole one.
public sealed class ReliefPackWriter : IDisposable {

    private readonly string _path;
    private readonly int _level;
    private readonly IReadOnlyList<ReliefRegion> _regions;
    private readonly FileStream _stream;
    private readonly List<(ulong Key, long Offset, int Length)> _tiles = [];

    public ReliefPackWriter(string path, int level, IReadOnlyList<ReliefRegion> regions) {

        _path = path;
        _level = level;
        _regions = regions;
        _stream = new FileStream(path + ".part", FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 20);
        _stream.Write(new byte[16]);

    }

    public int Count => _tiles.Count;

    public long Bytes => _stream.Position;

    public void Add(in TerrainNode node, byte[] packed) {

        lock (_tiles) {

            _tiles.Add((node.Key, _stream.Position, packed.Length));
            _stream.Write(packed);

        }

    }

    public void Finish() {

        var index = _stream.Position;

        using (var writer = new BinaryWriter(_stream, Encoding.UTF8, true)) {

            writer.Write(_level);
            writer.Write(_regions.Count);

            foreach (var r in _regions) {

                writer.Write(r.Name);
                writer.Write(r.Level);
                writer.Write(r.Latitude);
                writer.Write(r.Longitude);
                writer.Write(r.ToLatitude);
                writer.Write(r.ToLongitude);
                writer.Write(r.Radius);
                writer.Write(r.Blend);

            }

            writer.Write(_tiles.Count);

            foreach (var (key, offset, length) in _tiles.OrderBy(t => t.Key)) {

                writer.Write(key);
                writer.Write(offset);
                writer.Write(length);

            }

            writer.Flush();
            _stream.Position = 0;
            writer.Write(ReliefPack.Magic);
            writer.Write(ReliefPack.Version);
            writer.Write(index);

        }

        _stream.Dispose();
        File.Move(_path + ".part", _path, true);

    }

    public void Dispose() => _stream.Dispose();

}
