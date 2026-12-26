using Brutal.StbApi;

namespace FullThrust.ModelGen.Ksp;

// A DXT1 or DXT5 texture decoded to RGBA8, taken from the largest mip level no bigger than a size limit.
public sealed class DdsImage {

    public required int Width { get; init; }

    public required int Height { get; init; }

    // Rows in file order, which KSP stores bottom row first; texture coordinates written for it already account for that.
    public required byte[] Pixels { get; init; }

    public static DdsImage Load(string path, int maxSize) {

        var data = File.ReadAllBytes(path);

        if (data.Length < 128 || BitConverter.ToUInt32(data, 0) != 0x20534444) {

            throw new InvalidDataException($"{path} is not a DDS texture.");

        }

        var height = BitConverter.ToInt32(data, 12);
        var width = BitConverter.ToInt32(data, 16);
        var mips = Math.Max(BitConverter.ToInt32(data, 28), 1);
        var format = System.Text.Encoding.ASCII.GetString(data, 84, 4);
        var blockBytes = format switch {

            "DXT1" => 8,
            "DXT5" => 16,
            _ => throw new InvalidDataException($"{path}: unsupported DDS format '{format}'."),

        };

        var offset = 128;

        for (var level = 0; level + 1 < mips && Math.Max(width, height) > maxSize; level++) {

            offset += Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * blockBytes;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);

        }

        var pixels = new byte[width * height * 4];
        Span<byte> block = stackalloc byte[64];

        for (var by = 0; by < (height + 3) / 4; by++) {

            for (var bx = 0; bx < (width + 3) / 4; bx++) {

                var source = data.AsSpan(offset, blockBytes);

                offset += blockBytes;
                DecodeColor(source[(blockBytes - 8)..], block, blockBytes == 8);

                if (blockBytes == 16) {

                    DecodeAlpha(source, block);

                }

                for (var y = 0; y < 4 && by * 4 + y < height; y++) {

                    for (var x = 0; x < 4 && bx * 4 + x < width; x++) {

                        block.Slice((y * 4 + x) * 4, 4).CopyTo(pixels.AsSpan(((by * 4 + y) * width + bx * 4 + x) * 4, 4));

                    }

                }

            }

        }

        return new DdsImage { Width = width, Height = height, Pixels = pixels };

    }

    // A PNG brought to the same row order and size limit; its sizes are powers of two.
    public static DdsImage LoadPng(string path, int maxSize) {

        using var image = Stb.Load(path, 4);

        var step = 1;

        while (Math.Max(image.Width, image.Height) / step > maxSize) {

            step *= 2;

        }

        var source = image.AsSpan();
        var width = image.Width / step;
        var height = image.Height / step;
        var pixels = new byte[width * height * 4];

        for (var y = 0; y < height; y++) {

            for (var x = 0; x < width; x++) {

                for (var c = 0; c < 4; c++) {

                    var sum = 0;

                    for (var k = 0; k < step * step; k++) {

                        sum += source[(((height - 1 - y) * step + k / step) * image.Width + x * step + k % step) * 4 + c];

                    }

                    pixels[(y * width + x) * 4 + c] = (byte)(sum / (step * step));

                }

            }

        }

        return new DdsImage { Width = width, Height = height, Pixels = pixels };

    }

    // KSP's own bitmap: a tag, width, height, whether it is a normal map and bits a pixel, then the rows from the bottom up, as a .dds of its keeps them.
    public static DdsImage LoadMbm(string path, int maxSize) {

        const int Header = 20;

        var data = File.ReadAllBytes(path);
        var (wide, high) = (BitConverter.ToInt32(data, 4), BitConverter.ToInt32(data, 8));
        var bytes = BitConverter.ToInt32(data, 16) / 8;
        var step = 1;

        while (Math.Max(wide, high) / step > maxSize) {

            step *= 2;

        }

        var (width, height) = (wide / step, high / step);
        var pixels = new byte[width * height * 4];

        for (var i = 0; i < width * height; i++) {

            for (var c = 0; c < 4; c++) {

                var sum = c < bytes ? 0 : 255 * step * step;

                for (var k = 0; c < bytes && k < step * step; k++) {

                    sum += data[Header + ((i / width * step + k / step) * wide + i % width * step + k % step) * bytes + c];

                }

                pixels[i * 4 + c] = (byte)(sum / (step * step));

            }

        }

        return new DdsImage { Width = width, Height = height, Pixels = pixels };

    }

    private static void DecodeColor(ReadOnlySpan<byte> source, Span<byte> block, bool punchThrough) {

        var c0 = (ushort)(source[0] | source[1] << 8);
        var c1 = (ushort)(source[2] | source[3] << 8);
        Span<byte> palette = stackalloc byte[16];

        Expand(c0, palette[..4]);
        Expand(c1, palette[4..8]);

        for (var channel = 0; channel < 3; channel++) {

            int a = palette[channel];
            int b = palette[4 + channel];

            if (c0 > c1 || !punchThrough) {

                palette[8 + channel] = (byte)((2 * a + b + 1) / 3);
                palette[12 + channel] = (byte)((a + 2 * b + 1) / 3);

            } else {

                palette[8 + channel] = (byte)((a + b) / 2);
                palette[12 + channel] = 0;

            }

        }

        palette[11] = 255;
        palette[15] = (byte)(c0 > c1 || !punchThrough ? 255 : 0);

        var bits = (uint)(source[4] | source[5] << 8 | source[6] << 16 | source[7] << 24);

        for (var i = 0; i < 16; i++) {

            palette.Slice((int)(bits >> (i * 2) & 3) * 4, 4).CopyTo(block.Slice(i * 4, 4));

        }

    }

    private static void Expand(ushort color, Span<byte> rgba) {

        var r = color >> 11 & 31;
        var g = color >> 5 & 63;
        var b = color & 31;

        rgba[0] = (byte)(r << 3 | r >> 2);
        rgba[1] = (byte)(g << 2 | g >> 4);
        rgba[2] = (byte)(b << 3 | b >> 2);
        rgba[3] = 255;

    }

    private static void DecodeAlpha(ReadOnlySpan<byte> source, Span<byte> block) {

        Span<byte> alpha = stackalloc byte[8];

        alpha[0] = source[0];
        alpha[1] = source[1];

        for (var i = 1; i < 7; i++) {

            alpha[i + 1] = alpha[0] > alpha[1]
                ? (byte)(((7 - i) * alpha[0] + i * alpha[1] + 3) / 7)
                : i < 5 ? (byte)(((5 - i) * alpha[0] + i * alpha[1] + 2) / 5) : (byte)(i == 5 ? 0 : 255);

        }

        ulong bits = 0;

        for (var i = 0; i < 6; i++) {

            bits |= (ulong)source[2 + i] << (8 * i);

        }

        for (var i = 0; i < 16; i++) {

            block[i * 4 + 3] = alpha[(int)(bits >> (i * 3) & 7)];

        }

    }

}
