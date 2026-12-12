using System.Buffers.Binary;
using System.IO.Compression;
using Microsoft.Win32.SafeHandles;

namespace FullThrust.Core.Terrain;

// Border texels copied from neighbours keep bicubic lookups inside one tile; texel i's centre is U0 + (i - Border + 0.5) * Size / Interior.
public static class TerrainTileFormat {

    public const int Interior = 128;
    public const int Border = 4;
    public const int Size = Interior + 2 * Border;
    public const int Texels = Size * Size;

    // BC1 albedo with a short mip chain: 136, 68, 34 and 17 texels.
    public const int AlbedoMips = 4;

    public static readonly int AlbedoBytes = MipOffset(AlbedoMips);

    public static int MipSize(int mip) => Size >> mip;

    public static int MipBytes(int mip) {

        var blocks = (MipSize(mip) + 3) / 4;

        return blocks * blocks * 8;

    }

    public static int MipOffset(int mip) {

        var offset = 0;

        for (var i = 0; i < mip; i++) {

            offset += MipBytes(i);

        }

        return offset;

    }

}

// Positional reads let any number of threads read at once without locking or allocating.
public sealed class TerrainTilePack : IDisposable {

    public const uint Magic = 0x50545446;
    public const int Version = 1;

    private const int HeaderBytes = 64;
    private const int EntryBytes = 28;

    private readonly SafeFileHandle _file;

    private readonly ulong[] _keys;
    private readonly long[] _offsets;
    private readonly int[] _heightBytes;
    private readonly int[] _coverBytes;
    private readonly int[] _albedoBytes;
    private readonly bool[] _hasChildren;

    // Partial packs written while baking may lack the face roots.
    public TerrainTilePack(string path, bool requireRoots = true) {

        Path = path;
        _file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);

        Span<byte> header = stackalloc byte[HeaderBytes];

        RandomAccess.Read(_file, header, 0);

        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic || BinaryPrimitives.ReadInt32LittleEndian(header[4..]) != Version) {

            throw new InvalidDataException($"{path} is not a version {Version} terrain tile pack.");

        }

        if (BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != TerrainTileFormat.Interior || BinaryPrimitives.ReadInt32LittleEndian(header[12..]) != TerrainTileFormat.Border) {

            throw new InvalidDataException($"{path} was baked with a different tile layout.");

        }

        HeightScale = BinaryPrimitives.ReadDoubleLittleEndian(header[16..]);
        Radius = BinaryPrimitives.ReadDoubleLittleEndian(header[24..]);

        var count = BinaryPrimitives.ReadInt32LittleEndian(header[32..]);
        var indexOffset = BinaryPrimitives.ReadInt64LittleEndian(header[40..]);

        MinHeight = BinaryPrimitives.ReadInt16LittleEndian(header[48..]) * HeightScale;
        MaxHeight = BinaryPrimitives.ReadInt16LittleEndian(header[50..]) * HeightScale;

        var index = new byte[count * EntryBytes];

        RandomAccess.Read(_file, index, indexOffset);

        _keys = new ulong[count];
        _offsets = new long[count];
        _heightBytes = new int[count];
        _coverBytes = new int[count];
        _albedoBytes = new int[count];
        _hasChildren = new bool[count];

        for (var i = 0; i < count; i++) {

            var entry = index.AsSpan(i * EntryBytes, EntryBytes);

            _keys[i] = BinaryPrimitives.ReadUInt64LittleEndian(entry);
            _offsets[i] = BinaryPrimitives.ReadInt64LittleEndian(entry[8..]);
            _heightBytes[i] = BinaryPrimitives.ReadInt32LittleEndian(entry[16..]);
            _coverBytes[i] = BinaryPrimitives.ReadInt32LittleEndian(entry[20..]);
            _albedoBytes[i] = BinaryPrimitives.ReadInt32LittleEndian(entry[24..]);

            if (i > 0 && _keys[i] <= _keys[i - 1]) {

                throw new InvalidDataException($"{path} has an unsorted tile index.");

            }

        }

        for (var i = 0; i < count; i++) {

            var node = TerrainNode.FromKey(_keys[i]);

            if (node.Level > 0) {

                var parent = Find(node.Parent);

                if (parent >= 0) {

                    _hasChildren[parent] = true;

                }

            }

            MaxLevel = Math.Max(MaxLevel, node.Level);

        }

        for (var face = 0; face < 6 && requireRoots; face++) {

            if (Find(new TerrainNode(face, 0, 0, 0)) < 0) {

                throw new InvalidDataException($"{path} is missing the root tile of cube face {face}.");

            }

        }

    }

    public string Path { get; }

    // Metres per stored height unit.
    public double HeightScale { get; }

    public double Radius { get; }

    public double MinHeight { get; }

    public double MaxHeight { get; }

    public int MaxLevel { get; }

    public int Count => _keys.Length;

    // Index of the tile, or -1.
    public int Find(in TerrainNode node) => Array.BinarySearch(_keys, node.Key) is var i and >= 0 ? i : -1;

    // Baked children always come as complete sets of four, so a tile with any has all.
    public bool HasChildren(int index) => _hasChildren[index];

    public TerrainNode Node(int index) => TerrainNode.FromKey(_keys[index]);

    // The deepest baked tile containing the node, no deeper than the node itself.
    public int FindCovering(TerrainNode node) {

        while (true) {

            var index = Find(node);

            if (index >= 0) {

                return index;

            }

            if (node.Level == 0) {

                return -1;

            }

            node = node.Parent;

        }

    }

    // scratch must hold the largest compressed record; ScratchBytes gives a safe size.
    public void ReadHeight(int index, Span<short> height, Span<byte> scratch) {

        var compressed = scratch[.._heightBytes[index]];

        RandomAccess.Read(_file, compressed, _offsets[index]);
        TerrainTileCodec.DecodeHeight(compressed, height, scratch[_heightBytes[index]..]);

    }

    public void ReadCover(int index, Span<byte> cover, Span<byte> scratch) {

        var compressed = scratch[.._coverBytes[index]];

        RandomAccess.Read(_file, compressed, _offsets[index] + _heightBytes[index]);
        TerrainTileCodec.Decompress(compressed, cover);

    }

    // Height and cover together, with lakes the sea takes in already counted as sea, so every reader of a tile agrees on its water.
    public void ReadWater(int index, Span<short> height, Span<byte> cover, Span<byte> scratch) {

        ReadHeight(index, height, scratch);
        ReadCover(index, cover, scratch);
        TerrainWater.JoinSea(cover, height, TerrainTileFormat.Size, HeightScale);

    }

    public void ReadAlbedo(int index, Span<byte> albedo, Span<byte> scratch) {

        var compressed = scratch[.._albedoBytes[index]];

        RandomAccess.Read(_file, compressed, _offsets[index] + _heightBytes[index] + _coverBytes[index]);
        TerrainTileCodec.Decompress(compressed, albedo);

    }

    // The still-compressed record of a tile, for copying between packs; returns its length.
    public int ReadRecord(int index, Span<byte> record, out int heightBytes, out int coverBytes, out int albedoBytes) {

        heightBytes = _heightBytes[index];
        coverBytes = _coverBytes[index];
        albedoBytes = _albedoBytes[index];

        var length = heightBytes + coverBytes + albedoBytes;

        RandomAccess.Read(_file, record[..length], _offsets[index]);

        return length;

    }

    public static int ScratchBytes => 2 * TerrainTileFormat.Texels * 2 + 4096;

    public void Dispose() => _file.Dispose();

}

// Tile record encodings: heights are MED-predicted residuals split into byte planes, then everything is Brotli.
public static class TerrainTileCodec {

    public static void Decompress(ReadOnlySpan<byte> compressed, Span<byte> output) {

        if (!BrotliDecoder.TryDecompress(compressed, output, out var written) || written != output.Length) {

            throw new InvalidDataException("Corrupt terrain tile record.");

        }

    }

    // planes needs 2 * Texels bytes.
    public static void DecodeHeight(ReadOnlySpan<byte> compressed, Span<short> height, Span<byte> planes) {

        var bytes = planes[..(2 * TerrainTileFormat.Texels)];

        Decompress(compressed, bytes);

        const int Side = TerrainTileFormat.Size;

        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                var i = y * Side + x;
                var zigzag = (ushort)(bytes[i] | (bytes[TerrainTileFormat.Texels + i] << 8));
                var residual = (zigzag >> 1) ^ -(zigzag & 1);

                height[i] = (short)(Predict(height, x, y) + residual);

            }

        }

    }

    public static int EncodeHeight(ReadOnlySpan<short> height, Span<byte> output, int quality = 9) {

        const int Side = TerrainTileFormat.Size;

        var bytes = new byte[2 * TerrainTileFormat.Texels];

        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                var i = y * Side + x;
                var residual = (short)(height[i] - Predict(height, x, y));
                var zigzag = (ushort)((residual << 1) ^ (residual >> 15));

                bytes[i] = (byte)zigzag;
                bytes[TerrainTileFormat.Texels + i] = (byte)(zigzag >> 8);

            }

        }

        return Compress(bytes, output, quality);

    }

    public static int Compress(ReadOnlySpan<byte> input, Span<byte> output, int quality = 9) {

        if (!BrotliEncoder.TryCompress(input, output, out var written, quality, 22)) {

            throw new InvalidOperationException("Terrain tile record did not fit its buffer.");

        }

        return written;

    }

    // LOCO-I median edge detector: picks the left or upper neighbour across an edge and the plane through three otherwise.
    private static int Predict(ReadOnlySpan<short> height, int x, int y) {

        const int Side = TerrainTileFormat.Size;

        if (x == 0 && y == 0) {

            return 0;

        }

        if (y == 0) {

            return height[x - 1];

        }

        if (x == 0) {

            return height[(y - 1) * Side];

        }

        int a = height[y * Side + x - 1];
        int b = height[(y - 1) * Side + x];
        int c = height[(y - 1) * Side + x - 1];

        if (c >= Math.Max(a, b)) {

            return Math.Min(a, b);

        }

        if (c <= Math.Min(a, b)) {

            return Math.Max(a, b);

        }

        return a + b - c;

    }

}

// Writes a pack; tiles may arrive in any order. Not thread-safe: bakers serialise calls.
public sealed class TerrainTilePackWriter : IDisposable {

    private readonly FileStream _stream;
    private readonly List<(ulong Key, long Offset, int Height, int Cover, int Albedo)> _entries = [];
    private readonly byte[] _buffer = new byte[4 * TerrainTileFormat.Texels + 65536];
    private readonly double _heightScale;
    private readonly double _radius;

    private short _min = short.MaxValue;
    private short _max = short.MinValue;

    public TerrainTilePackWriter(string path, double heightScale, double radius) {

        _heightScale = heightScale;
        _radius = radius;

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);

        _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        _stream.Write(new byte[64]);

    }

    public int Count => _entries.Count;

    public void Add(in TerrainNode node, ReadOnlySpan<short> height, ReadOnlySpan<byte> cover, ReadOnlySpan<byte> albedo) {

        if (height.Length != TerrainTileFormat.Texels || cover.Length != TerrainTileFormat.Texels || albedo.Length != TerrainTileFormat.AlbedoBytes) {

            throw new ArgumentException("Tile layers do not match the tile format.");

        }

        foreach (var h in height) {

            _min = Math.Min(_min, h);
            _max = Math.Max(_max, h);

        }

        var offset = _stream.Position;
        var heightBytes = TerrainTileCodec.EncodeHeight(height, _buffer);

        _stream.Write(_buffer, 0, heightBytes);

        var coverBytes = TerrainTileCodec.Compress(cover, _buffer);

        _stream.Write(_buffer, 0, coverBytes);

        var albedoBytes = TerrainTileCodec.Compress(albedo, _buffer, 5);

        _stream.Write(_buffer, 0, albedoBytes);

        _entries.Add((node.Key, offset, heightBytes, coverBytes, albedoBytes));

    }

    // Copies a record read with TerrainTilePack.ReadRecord.
    public void AddRaw(in TerrainNode node, ReadOnlySpan<byte> record, int heightBytes, int coverBytes, int albedoBytes) {

        _entries.Add((node.Key, _stream.Position, heightBytes, coverBytes, albedoBytes));
        _stream.Write(record);

    }

    // Widens the recorded height range, for raw copies whose heights are not decoded.
    public void Include(double min, double max) {

        _min = Math.Min(_min, (short)Math.Round(min / _heightScale));
        _max = Math.Max(_max, (short)Math.Round(max / _heightScale));

    }

    public void Dispose() {

        _entries.Sort((a, b) => a.Key.CompareTo(b.Key));

        var indexOffset = _stream.Position;
        var entry = new byte[28];

        foreach (var e in _entries) {

            BinaryPrimitives.WriteUInt64LittleEndian(entry, e.Key);
            BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(8), e.Offset);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(16), e.Height);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(20), e.Cover);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(24), e.Albedo);
            _stream.Write(entry);

        }

        var header = new byte[64];

        BinaryPrimitives.WriteUInt32LittleEndian(header, TerrainTilePack.Magic);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), TerrainTilePack.Version);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), TerrainTileFormat.Interior);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), TerrainTileFormat.Border);
        BinaryPrimitives.WriteDoubleLittleEndian(header.AsSpan(16), _heightScale);
        BinaryPrimitives.WriteDoubleLittleEndian(header.AsSpan(24), _radius);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), _entries.Count);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(40), indexOffset);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(48), _entries.Count > 0 ? _min : (short)0);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(50), _entries.Count > 0 ? _max : (short)0);

        _stream.Position = 0;
        _stream.Write(header);
        _stream.Dispose();

    }

}
