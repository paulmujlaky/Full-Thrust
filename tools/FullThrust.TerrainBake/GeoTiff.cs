using System.Buffers.Binary;
using System.IO.Compression;

namespace FullThrust.TerrainBake;

// Decoded blocks stay in a small LRU, so row-ordered scans of compressed rasters stay cheap.
public sealed class GeoTiff : IDisposable {

    private readonly FileStream _file;
    private readonly long[] _offsets;
    private readonly long[] _counts;
    private readonly int _compression;
    private readonly int _predictor;
    private readonly int _bytesPerSample;
    private readonly int _format;
    private readonly bool _tiled;
    private readonly Dictionary<int, (float[] Data, long Used)> _blocks = [];
    private readonly int _blockCapacity;

    // Decoded samples one cache may hold: every baking thread keeps its own of each raster, and a block can be a million samples.
    private const int CacheSamples = 16 << 20;

    private long _clock;

    public GeoTiff(string path, int blockCapacity = 256) {

        Path = path;
        _blockCapacity = blockCapacity;
        _file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);

        var header = Read(0, 16);

        if (header[0] != 'I' || header[1] != 'I') {

            throw new InvalidDataException($"{path}: only little-endian TIFF is supported.");

        }

        var magic = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
        var big = magic == 43;

        if (magic != 42 && !big) {

            throw new InvalidDataException($"{path} is not a TIFF.");

        }

        var ifd = big ? BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8)) : BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        var countBytes = big ? 8 : 2;
        var entryBytes = big ? 20 : 12;
        var entryCount = big ? (long)BinaryPrimitives.ReadUInt64LittleEndian(Read(ifd, 8)) : BinaryPrimitives.ReadUInt16LittleEndian(Read(ifd, 2));
        var entries = Read(ifd + countBytes, (int)(entryCount * entryBytes));
        var tags = new Dictionary<int, long[]>();
        var doubles = new Dictionary<int, double[]>();

        for (var i = 0; i < entryCount; i++) {

            var e = entries.AsSpan(i * entryBytes, entryBytes);
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(e);
            var type = BinaryPrimitives.ReadUInt16LittleEndian(e[2..]);
            var count = big ? (long)BinaryPrimitives.ReadUInt64LittleEndian(e[4..]) : BinaryPrimitives.ReadUInt32LittleEndian(e[4..]);
            var size = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 => 4, _ => 8 };
            var inline = big ? 8 : 4;
            var valueBytes = count * size;
            var data = valueBytes <= inline ? e.Slice(big ? 12 : 8, (int)valueBytes).ToArray() : Read(big ? BinaryPrimitives.ReadInt64LittleEndian(e[12..]) : BinaryPrimitives.ReadUInt32LittleEndian(e[8..]), (int)valueBytes);

            if (type is 11 or 12) {

                var values = new double[count];

                for (var k = 0; k < count; k++) {

                    values[k] = type == 11 ? BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(k * 4)) : BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(k * 8));

                }

                doubles[tag] = values;

            } else if (type == 2) {

                Text[tag] = System.Text.Encoding.ASCII.GetString(data).TrimEnd('\0');

            } else {

                var values = new long[count];

                for (var k = 0; k < count; k++) {

                    values[k] = size switch {

                        1 => data[k],
                        2 => type == 8 ? BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(k * 2)) : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(k * 2)),
                        4 => type == 9 ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(k * 4)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(k * 4)),
                        _ => BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(k * 8)),

                    };

                }

                tags[tag] = values;

            }

        }

        Width = (int)tags[256][0];
        Height = (int)tags[257][0];
        _bytesPerSample = (int)(tags.GetValueOrDefault(258)?[0] ?? 8) / 8;
        _compression = (int)(tags.GetValueOrDefault(259)?[0] ?? 1);
        _predictor = (int)(tags.GetValueOrDefault(317)?[0] ?? 1);
        _format = (int)(tags.GetValueOrDefault(339)?[0] ?? 1);

        if ((tags.GetValueOrDefault(277)?[0] ?? 1) != 1) {

            throw new InvalidDataException($"{path}: only single-band rasters are supported.");

        }

        _tiled = tags.ContainsKey(322);

        if (_tiled) {

            BlockWidth = (int)tags[322][0];
            BlockHeight = (int)tags[323][0];
            _offsets = tags[324];
            _counts = tags[325];

        } else {

            BlockWidth = Width;
            BlockHeight = (int)Math.Min(tags.GetValueOrDefault(278)?[0] ?? Height, Height);
            _offsets = tags[273];
            _counts = tags[279];

        }

        var scale = doubles.GetValueOrDefault(33550) ?? throw new InvalidDataException($"{path} has no ModelPixelScale.");
        var tie = doubles.GetValueOrDefault(33922) ?? throw new InvalidDataException($"{path} has no ModelTiepoint.");
        var point = false;

        if (tags.TryGetValue(34735, out var keys)) {

            for (var k = 4; k + 3 < keys.Length; k += 4) {

                if (keys[k] == 1025) {

                    point = keys[k + 3] == 2;

                }

            }

        }

        PixelWidth = scale[0];
        PixelHeight = scale[1];
        // Corner of pixel (0, 0) in degrees; pixel-is-point rasters put the tie point on the pixel centre.
        West = tie[3] - tie[0] * PixelWidth - (point ? PixelWidth / 2 : 0);
        North = tie[4] + tie[1] * PixelHeight + (point ? PixelHeight / 2 : 0);

        NoData = Text.TryGetValue(42113, out var noData) && double.TryParse(noData, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : double.NaN;

    }

    public string Path { get; }

    public Dictionary<int, string> Text { get; } = [];

    public int Width { get; }

    public int Height { get; }

    public int BlockWidth { get; }

    public int BlockHeight { get; }

    public double PixelWidth { get; }

    public double PixelHeight { get; }

    public double West { get; }

    public double North { get; }

    public double NoData { get; }

    public string Describe() => $"{System.IO.Path.GetFileName(Path)}: {Width}x{Height}, {_bytesPerSample * 8}-bit format {_format}, compression {_compression}, predictor {_predictor}, {(_tiled ? "tiles" : "strips")} {BlockWidth}x{BlockHeight}, west {West}, north {North}, pixel {PixelWidth}x{PixelHeight}, nodata {NoData}";

    // File offset of the first sample when the raster is stored uncompressed and contiguously, else -1, so it can be mapped directly.
    public long ContiguousOffset() {

        if (_compression != 1 || _tiled) {

            return -1;

        }

        var stride = (long)Width * _bytesPerSample * BlockHeight;

        for (var i = 1; i < _offsets.Length; i++) {

            if (_offsets[i] != _offsets[0] + i * stride) {

                return -1;

            }

        }

        return _offsets[0];

    }

    public float Pixel(int x, int y) {

        var bx = x / BlockWidth;
        var by = y / BlockHeight;
        var blocksAcross = (Width + BlockWidth - 1) / BlockWidth;
        var block = Block(by * blocksAcross + bx);

        return block[(y - by * BlockHeight) * BlockWidth + x - bx * BlockWidth];

    }

    private float[] Block(int index) {

        if (_blocks.TryGetValue(index, out var cached)) {

            _blocks[index] = (cached.Data, ++_clock);

            return cached.Data;

        }

        if (_blocks.Count >= Math.Clamp(CacheSamples / (BlockWidth * BlockHeight), 4, _blockCapacity)) {

            var oldest = _blocks.MinBy(pair => pair.Value.Used).Key;

            _blocks.Remove(oldest);

        }

        var data = Decode(index);

        _blocks[index] = (data, ++_clock);

        return data;

    }

    private float[] Decode(int index) {

        var samples = BlockWidth * BlockHeight;
        var raw = new byte[samples * _bytesPerSample];
        var values = new float[samples];

        if (_counts[index] == 0) {

            Array.Fill(values, float.IsNaN((float)NoData) ? 0 : (float)NoData);

            return values;

        }

        var compressed = Read(_offsets[index], (int)_counts[index]);

        switch (_compression) {

            case 1:
                compressed.AsSpan(0, Math.Min(raw.Length, compressed.Length)).CopyTo(raw);
                break;

            case 8 or 32946:
                using (var inflate = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress)) {

                    inflate.ReadAtLeast(raw, raw.Length, false);

                }

                break;

            case 5:
                Lzw.Decode(compressed, raw);
                break;

            default:
                throw new InvalidDataException($"{Path}: unsupported TIFF compression {_compression}.");

        }

        var rowBytes = BlockWidth * _bytesPerSample;

        if (_predictor == 2) {

            for (var y = 0; y < BlockHeight; y++) {

                var row = raw.AsSpan(y * rowBytes, rowBytes);

                for (var x = 1; x < BlockWidth; x++) {

                    switch (_bytesPerSample) {

                        case 1:
                            row[x] += row[x - 1];
                            break;

                        case 2:
                            BinaryPrimitives.WriteUInt16LittleEndian(row[(x * 2)..], (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]) + BinaryPrimitives.ReadUInt16LittleEndian(row[((x - 1) * 2)..])));
                            break;

                        default:
                            BinaryPrimitives.WriteUInt32LittleEndian(row[(x * 4)..], BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]) + BinaryPrimitives.ReadUInt32LittleEndian(row[((x - 1) * 4)..]));
                            break;

                    }

                }

            }

        } else if (_predictor == 3) {

            // Floating-point predictor: byte deltas across the row, then bytes stored most significant plane first.
            var shuffled = new byte[rowBytes];

            for (var y = 0; y < BlockHeight; y++) {

                var row = raw.AsSpan(y * rowBytes, rowBytes);

                for (var i = 1; i < rowBytes; i++) {

                    row[i] += row[i - 1];

                }

                for (var x = 0; x < BlockWidth; x++) {

                    for (var b = 0; b < _bytesPerSample; b++) {

                        shuffled[x * _bytesPerSample + b] = row[(_bytesPerSample - 1 - b) * BlockWidth + x];

                    }

                }

                shuffled.CopyTo(row);

            }

        }

        for (var i = 0; i < samples; i++) {

            values[i] = (_format, _bytesPerSample) switch {

                (3, 4) => BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(i * 4)),
                (2, 2) => BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(i * 2)),
                (_, 2) => BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 2)),
                (2, 1) => (sbyte)raw[i],
                (_, 1) => raw[i],
                (2, 4) => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i * 4)),
                _ => BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i * 4)),

            };

        }

        return values;

    }

    private byte[] Read(long offset, int count) {

        var buffer = new byte[count];

        RandomAccess.Read(_file.SafeFileHandle, buffer, offset);

        return buffer;

    }

    public void Dispose() => _file.Dispose();

    // TIFF LZW: MSB-first codes of 9 to 12 bits, with the early code-width change TIFF uses.
    private static class Lzw {

        public static void Decode(byte[] input, byte[] output) {

            var prefix = new short[4096];
            var suffix = new byte[4096];
            var length = new short[4096];
            var stack = new byte[4097];

            for (var i = 0; i < 256; i++) {

                suffix[i] = (byte)i;
                length[i] = 1;
                prefix[i] = -1;

            }

            var next = 258;
            var width = 9;
            var bitBuffer = 0L;
            var bits = 0;
            var position = 0;
            var written = 0;
            var previous = -1;

            while (written < output.Length) {

                while (bits < width) {

                    if (position >= input.Length) {

                        return;

                    }

                    bitBuffer = (bitBuffer << 8) | input[position++];
                    bits += 8;

                }

                var code = (int)((bitBuffer >> (bits - width)) & ((1 << width) - 1));

                bits -= width;

                if (code == 257) {

                    return;

                }

                if (code == 256) {

                    next = 258;
                    width = 9;
                    previous = -1;

                    continue;

                }

                int first;

                if (previous < 0) {

                    output[written++] = (byte)code;
                    previous = code;

                    continue;

                }

                var emit = code < next ? code : previous;
                var count = 0;

                for (var c = emit; c >= 0; c = prefix[c]) {

                    stack[count++] = suffix[c];

                }

                first = stack[count - 1];

                for (var k = count - 1; k >= 0 && written < output.Length; k--) {

                    output[written++] = stack[k];

                }

                if (code >= next && written < output.Length) {

                    output[written++] = (byte)first;

                }

                if (next < 4096) {

                    prefix[next] = (short)previous;
                    suffix[next] = (byte)first;
                    length[next] = (short)(length[previous] + 1);
                    next++;

                }

                previous = code;

                if (next + 1 >= 1 << width && width < 12) {

                    width++;

                }

            }

        }

    }

}
