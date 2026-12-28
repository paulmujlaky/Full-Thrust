using System.Buffers.Binary;
using System.IO.Compression;

namespace FullThrust.TerrainBake;

// A cloud-optimised GeoTIFF whose start may be all there is of it: its directories come first, then its smallest overviews.
public sealed class Cog : IDisposable {

    private readonly Func<long, int, byte[]> _read;
    private readonly IDisposable? _owner;
    private readonly string _name;

    public sealed class Image {

        public int Width;
        public int Height;
        public int BlockWidth;
        public int BlockHeight;
        public int BytesPerSample;
        public int Format;
        public int Compression;
        public int Predictor;

        public long[] Offsets = [];
        public long[] Counts = [];

        public int Across => (Width + BlockWidth - 1) / BlockWidth;

        // Bytes from the file's start that hold all of the image.
        public long End {

            get {

                var end = 0L;

                for (var i = 0; i < Offsets.Length; i++) {

                    end = Math.Max(end, Offsets[i] + Counts[i]);

                }

                return end;

            }

        }

    }

    public Cog(string name, Func<long, int, byte[]> read, IDisposable? owner = null) {

        _name = name;
        _read = read;
        _owner = owner;

        var header = read(0, 16);
        var big = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2)) == 43;

        if (header[0] != 'I') {

            throw new InvalidDataException($"{name} is not a little-endian TIFF.");

        }

        var directory = big ? BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8)) : BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));

        while (directory != 0) {

            directory = Directory(directory, big);

        }

        // Largest first, whichever order they were written in.
        Images.Sort((a, b) => b.Width.CompareTo(a.Width));

    }

    public List<Image> Images { get; } = [];

    public static Cog Open(byte[] bytes, string name) => new(name, (offset, count) => bytes.AsSpan((int)offset, Math.Min(count, bytes.Length - (int)offset)).ToArray());

    public static Cog Open(string path) {

        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);

        return new Cog(path, (offset, count) => {

            var buffer = new byte[Math.Min(count, file.Length - offset)];

            RandomAccess.Read(file.SafeFileHandle, buffer, offset);

            return buffer;

        }, file);

    }

    private long Directory(long at, bool big) {

        var entryBytes = big ? 20 : 12;
        var count = big ? (int)BinaryPrimitives.ReadInt64LittleEndian(_read(at, 8)) : BinaryPrimitives.ReadUInt16LittleEndian(_read(at, 2));
        var start = at + (big ? 8 : 2);
        var data = _read(start, count * entryBytes + 8);
        var tags = new Dictionary<int, long[]>();

        for (var i = 0; i < count; i++) {

            var e = data.AsSpan(i * entryBytes, entryBytes);
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(e);
            var type = BinaryPrimitives.ReadUInt16LittleEndian(e[2..]);

            if (tag is not (256 or 257 or 258 or 259 or 273 or 278 or 279 or 317 or 322 or 323 or 324 or 325 or 339 or 254)) {

                continue;

            }

            var values = big ? (int)BinaryPrimitives.ReadInt64LittleEndian(e[4..]) : (int)BinaryPrimitives.ReadUInt32LittleEndian(e[4..]);
            var size = type switch { 3 => 2, 4 => 4, 16 => 8, _ => 1 };
            var inline = big ? 8 : 4;
            var bytes = values * size <= inline ? e.Slice(big ? 12 : 8, inline).ToArray() : _read(big ? BinaryPrimitives.ReadInt64LittleEndian(e[12..]) : BinaryPrimitives.ReadUInt32LittleEndian(e[8..]), values * size);

            if (bytes.Length < values * size) {

                throw new InvalidDataException($"{_name}: too little of the file is here to read its directories.");

            }

            var list = new long[values];

            for (var k = 0; k < values; k++) {

                list[k] = size switch {

                    1 => bytes[k],
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(k * 2)),
                    4 => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(k * 4)),
                    _ => BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(k * 8)),

                };

            }

            tags[tag] = list;

        }

        // Masks say nothing here.
        if ((tags.GetValueOrDefault(254)?[0] ?? 0) < 4) {

            var width = (int)tags[256][0];
            var height = (int)tags[257][0];
            var tiled = tags.ContainsKey(322);

            Images.Add(new Image {

                Width = width,
                Height = height,
                BlockWidth = tiled ? (int)tags[322][0] : width,
                BlockHeight = tiled ? (int)tags[323][0] : (int)Math.Min(tags.GetValueOrDefault(278)?[0] ?? height, height),
                BytesPerSample = (int)tags[258][0] / 8,
                Format = (int)(tags.GetValueOrDefault(339)?[0] ?? 1),
                Compression = (int)(tags.GetValueOrDefault(259)?[0] ?? 1),
                Predictor = (int)(tags.GetValueOrDefault(317)?[0] ?? 1),
                Offsets = tiled ? tags[324] : tags[273],
                Counts = tiled ? tags[325] : tags[279],

            });

        }

        return big ? BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(count * entryBytes)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(count * entryBytes));

    }

    // The bytes of a block, whole even where it hangs over the image's edge, with the predictor undone.
    public byte[] Block(Image image, int index) {

        var rowBytes = image.BlockWidth * image.BytesPerSample;
        var raw = new byte[rowBytes * image.BlockHeight];

        if (image.Counts[index] == 0) {

            return raw;

        }

        var packed = _read(image.Offsets[index], (int)image.Counts[index]);

        switch (image.Compression) {

            case 1:

                packed.AsSpan(0, Math.Min(packed.Length, raw.Length)).CopyTo(raw);
                break;

            case 5:

                Lzw.Decode(packed, raw);
                break;

            case 8 or 32946:

                using (var inflate = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress)) {

                    inflate.ReadAtLeast(raw, raw.Length, false);

                }

                break;

            default:

                throw new InvalidDataException($"{_name}: compression {image.Compression} is not supported.");

        }

        if (image.Predictor == 2) {

            if (image.BytesPerSample != 1) {

                throw new InvalidDataException($"{_name}: predictor 2 is only supported on bytes.");

            }

            for (var y = 0; y < image.BlockHeight; y++) {

                for (var x = 1; x < rowBytes; x++) {

                    raw[y * rowBytes + x] += raw[y * rowBytes + x - 1];

                }

            }

        } else if (image.Predictor == 3) {

            var row = new byte[rowBytes];

            for (var y = 0; y < image.BlockHeight; y++) {

                var line = raw.AsSpan(y * rowBytes, rowBytes);

                for (var i = 1; i < rowBytes; i++) {

                    line[i] += line[i - 1];

                }

                for (var x = 0; x < image.BlockWidth; x++) {

                    for (var b = 0; b < image.BytesPerSample; b++) {

                        row[x * image.BytesPerSample + b] = line[(image.BytesPerSample - 1 - b) * image.BlockWidth + x];

                    }

                }

                row.CopyTo(line);

            }

        }

        return raw;

    }

    // The whole image as heights.
    public float[] Heights(Image image) {

        var heights = new float[image.Width * image.Height];

        for (var index = 0; index < image.Offsets.Length; index++) {

            var block = Block(image, index);
            var bx = index % image.Across * image.BlockWidth;
            var by = index / image.Across * image.BlockHeight;

            for (var y = 0; y < Math.Min(image.BlockHeight, image.Height - by); y++) {

                for (var x = 0; x < Math.Min(image.BlockWidth, image.Width - bx); x++) {

                    var at = (y * image.BlockWidth + x) * image.BytesPerSample;

                    heights[(by + y) * image.Width + bx + x] = image.Format == 3 ? BinaryPrimitives.ReadSingleLittleEndian(block.AsSpan(at)) : BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(at));

                }

            }

        }

        return heights;

    }

    public void Dispose() => _owner?.Dispose();

    // TIFF's LZW: codes of 9 to 12 bits, high bits first, each width taken up one code early.
    private static class Lzw {

        public static void Decode(byte[] input, byte[] output) {

            var prefix = new short[4097];
            var suffix = new byte[4097];
            var stack = new byte[4097];

            for (var i = 0; i < 256; i++) {

                suffix[i] = (byte)i;
                prefix[i] = -1;

            }

            var next = 258;
            var width = 9;
            var buffer = 0L;
            var bits = 0;
            var position = 0;
            var written = 0;
            var previous = -1;

            while (written < output.Length) {

                while (bits < width) {

                    if (position >= input.Length) {

                        return;

                    }

                    buffer = buffer << 8 | input[position++];
                    bits += 8;

                }

                var code = (int)(buffer >> (bits - width) & ((1 << width) - 1));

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

                if (previous < 0) {

                    output[written++] = (byte)code;
                    previous = code;

                    continue;

                }

                var count = 0;

                for (var c = code < next ? code : previous; c >= 0; c = prefix[c]) {

                    stack[count++] = suffix[c];

                }

                var first = stack[count - 1];

                for (var k = count - 1; k >= 0 && written < output.Length; k--) {

                    output[written++] = stack[k];

                }

                if (code >= next && written < output.Length) {

                    output[written++] = first;

                }

                if (next < 4096) {

                    prefix[next] = (short)previous;
                    suffix[next++] = first;

                }

                previous = code;

                if (next + 1 >= 1 << width && width < 12) {

                    width++;

                }

            }

        }

    }

}
