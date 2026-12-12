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
    public const int Version = 2;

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

        Radius = BinaryPrimitives.ReadDoubleLittleEndian(header[16..]);

        var count = BinaryPrimitives.ReadInt32LittleEndian(header[24..]);
        var indexOffset = BinaryPrimitives.ReadInt64LittleEndian(header[32..]);

        MinHeight = BinaryPrimitives.ReadSingleLittleEndian(header[40..]);
        MaxHeight = BinaryPrimitives.ReadSingleLittleEndian(header[44..]);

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

    // scratch must hold the largest compressed record; ScratchBytes gives a safe size; heights are metres.
    public void ReadHeight(int index, Span<float> height, Span<byte> scratch) {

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
    public void ReadWater(int index, Span<float> height, Span<byte> cover, Span<byte> scratch) {

        ReadHeight(index, height, scratch);
        ReadCover(index, cover, scratch);
        TerrainWater.JoinSea(cover, height, TerrainTileFormat.Size);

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

// Tile record encodings: heights are whole steps of the tile's own power-of-two size above its lowest, as MED-predicted residuals split into byte planes; then everything is Brotli.
public static class TerrainTileCodec {

    // The step's exponent and the lowest height in steps come before the planes.
    private const int HeightHeader = 5;

    public static void Decompress(ReadOnlySpan<byte> compressed, Span<byte> output) {

        if (!BrotliDecoder.TryDecompress(compressed, output, out var written) || written != output.Length) {

            throw new InvalidDataException("Corrupt terrain tile record.");

        }

    }

    // Heights in metres; planes needs 2 * Texels bytes.
    public static void DecodeHeight(ReadOnlySpan<byte> compressed, Span<float> height, Span<byte> planes) {

        var step = Math.ScaleB(1.0, (sbyte)compressed[0]);
        var lowest = BinaryPrimitives.ReadInt32LittleEndian(compressed[1..]);
        var bytes = planes[..(2 * TerrainTileFormat.Texels)];

        Decompress(compressed[HeightHeader..], bytes);

        for (var i = 0; i < TerrainTileFormat.Texels; i++) {

            var zigzag = At(bytes, i);
            var value = (ushort)(Predict(bytes, i) + ((zigzag >> 1) ^ -(zigzag & 1)));

            Set(bytes, i, value);
            height[i] = (float)((lowest + value) * step);

        }

    }

    // Stores each height to the nearest step of 2^exponent metres; a tile's relief must span fewer than 65536 steps.
    public static int EncodeHeight(ReadOnlySpan<float> height, int exponent, Span<byte> output, int quality = 9) {

        var step = Math.ScaleB(1.0, exponent);
        var lowest = double.MaxValue;

        foreach (var h in height) {

            lowest = Math.Min(lowest, Math.Round(h / step));

        }

        var bytes = new byte[2 * TerrainTileFormat.Texels];

        for (var i = 0; i < TerrainTileFormat.Texels; i++) {

            Set(bytes, i, checked((ushort)(Math.Round(height[i] / step) - lowest)));

        }

        // Backwards, so each prediction still reads the heights before it.
        for (var i = TerrainTileFormat.Texels - 1; i >= 0; i--) {

            var residual = (short)(At(bytes, i) - Predict(bytes, i));

            Set(bytes, i, (ushort)((residual << 1) ^ (residual >> 15)));

        }

        output[0] = (byte)checked((sbyte)exponent);
        BinaryPrimitives.WriteInt32LittleEndian(output[1..], checked((int)lowest));

        return HeightHeader + Compress(bytes, output[HeightHeader..], quality);

    }

    public static int Compress(ReadOnlySpan<byte> input, Span<byte> output, int quality = 9) {

        if (!BrotliEncoder.TryCompress(input, output, out var written, quality, 22)) {

            throw new InvalidOperationException("Terrain tile record did not fit its buffer.");

        }

        return written;

    }

    private static int At(ReadOnlySpan<byte> planes, int i) => planes[i] | (planes[TerrainTileFormat.Texels + i] << 8);

    private static void Set(Span<byte> planes, int i, ushort value) {

        planes[i] = (byte)value;
        planes[TerrainTileFormat.Texels + i] = (byte)(value >> 8);

    }

    // LOCO-I median edge detector: picks the left or upper neighbour across an edge and the plane through three otherwise.
    private static int Predict(ReadOnlySpan<byte> planes, int i) {

        const int Side = TerrainTileFormat.Size;

        if (i < Side) {

            return i == 0 ? 0 : At(planes, i - 1);

        }

        if (i % Side == 0) {

            return At(planes, i - Side);

        }

        var a = At(planes, i - 1);
        var b = At(planes, i - Side);
        var c = At(planes, i - Side - 1);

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
    private readonly double _radius;

    private float _min = float.MaxValue;
    private float _max = float.MinValue;

    public TerrainTilePackWriter(string path, double radius) {

        _radius = radius;

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);

        _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        _stream.Write(new byte[64]);

    }

    public int Count => _entries.Count;

    // Heights in metres, kept to the nearest 2^heightExponent.
    public void Add(in TerrainNode node, ReadOnlySpan<float> height, int heightExponent, ReadOnlySpan<byte> cover, ReadOnlySpan<byte> albedo) {

        if (height.Length != TerrainTileFormat.Texels || cover.Length != TerrainTileFormat.Texels || albedo.Length != TerrainTileFormat.AlbedoBytes) {

            throw new ArgumentException("Tile layers do not match the tile format.");

        }

        foreach (var h in height) {

            _min = Math.Min(_min, h);
            _max = Math.Max(_max, h);

        }

        var offset = _stream.Position;
        var heightBytes = TerrainTileCodec.EncodeHeight(height, heightExponent, _buffer);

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

        _min = Math.Min(_min, (float)min);
        _max = Math.Max(_max, (float)max);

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
        BinaryPrimitives.WriteDoubleLittleEndian(header.AsSpan(16), _radius);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), _entries.Count);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(32), indexOffset);
        BinaryPrimitives.WriteSingleLittleEndian(header.AsSpan(40), _entries.Count > 0 ? _min : 0);
        BinaryPrimitives.WriteSingleLittleEndian(header.AsSpan(44), _entries.Count > 0 ? _max : 0);

        _stream.Position = 0;
        _stream.Write(header);
        _stream.Dispose();

    }

}
