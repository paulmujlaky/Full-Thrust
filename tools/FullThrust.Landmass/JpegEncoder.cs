namespace FullThrust.LandmassTool;

// Baseline JPEG, three components at full resolution, with the standard's example Huffman tables (ITU T.81, annex K).
public static class JpegEncoder {

    private static readonly byte[] ZigZag = [0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63];

    private static readonly byte[] Luminance = [16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62, 18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99];
    private static readonly byte[] Chrominance = [17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99];

    private static readonly byte[] DcCounts = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] DcSymbols = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] AcCounts = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D];
    private static readonly byte[] AcSymbols = Convert.FromHexString("01020300041105122131410613516107227114328191A1082342B1C11552D1F02433627282090A161718191A25262728292A3435363738393A434445464748494A535455565758595A636465666768696A737475767778797A838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE1E2E3E4E5E6E7E8E9EAF1F2F3F4F5F6F7F8F9FA"u8);

    public static byte[] Encode(byte[] rgb, int width, int height, int quality) {

        var scale = quality < 50 ? 5000 / quality : 200 - 2 * quality;
        var tables = new[] { Scaled(Luminance, scale), Scaled(Chrominance, scale) };
        var output = new MemoryStream();

        output.Write([0xFF, 0xD8]);

        for (var t = 0; t < 2; t++) {

            output.Write([0xFF, 0xDB, 0, 67, (byte)t]);
            output.Write(ZigZag.Select(z => tables[t][z]).ToArray());

        }

        output.Write([0xFF, 0xC0, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x11, 0, 2, 0x11, 1, 3, 0x11, 1]);
        Table(output, 0x00, DcCounts, DcSymbols);
        Table(output, 0x10, AcCounts, AcSymbols);
        output.Write([0xFF, 0xDA, 0, 12, 3, 1, 0, 2, 0, 3, 0, 0, 63, 0]);

        var dc = Codes(DcCounts, DcSymbols);
        var ac = Codes(AcCounts, AcSymbols);
        var bits = new BitWriter(output);
        var previous = new int[3];
        var block = new float[64];
        var quantized = new int[64];

        for (var by = 0; by < height; by += 8) {

            for (var bx = 0; bx < width; bx += 8) {

                for (var c = 0; c < 3; c++) {

                    for (var i = 0; i < 64; i++) {

                        var p = (Math.Min(by + i / 8, height - 1) * width + Math.Min(bx + i % 8, width - 1)) * 3;
                        float r = rgb[p], g = rgb[p + 1], b = rgb[p + 2];

                        block[i] = c switch {

                            0 => 0.299f * r + 0.587f * g + 0.114f * b - 128,
                            1 => -0.168736f * r - 0.331264f * g + 0.5f * b,
                            _ => 0.5f * r - 0.418688f * g - 0.081312f * b,

                        };

                    }

                    Transform(block, 1, 8);
                    Transform(block, 8, 1);

                    for (var i = 0; i < 64; i++) {

                        quantized[i] = (int)MathF.Round(block[ZigZag[i]] / tables[Math.Min(c, 1)][ZigZag[i]]);

                    }

                    Write(bits, quantized, ref previous[c], dc, ac);

                }

            }

        }

        bits.Flush();
        output.Write([0xFF, 0xD9]);

        return output.ToArray();

    }

    private static byte[] Scaled(byte[] table, int scale) => table.Select(q => (byte)Math.Clamp((q * scale + 50) / 100, 1, 255)).ToArray();

    private static readonly float[] Cosines = Enumerable.Range(0, 64).Select(i => (float)(Math.Cos((2 * (i % 8) + 1) * (i / 8) * Math.PI / 16) * (i / 8 == 0 ? Math.Sqrt(0.125) : 0.5))).ToArray();

    // Eight one-dimensional cosine transforms, in place.
    private static void Transform(float[] block, int step, int stride) {

        Span<float> line = stackalloc float[8];

        for (var k = 0; k < 8; k++) {

            for (var i = 0; i < 8; i++) {

                line[i] = block[k * stride + i * step];

            }

            for (var u = 0; u < 8; u++) {

                var sum = 0f;

                for (var i = 0; i < 8; i++) {

                    sum += line[i] * Cosines[u * 8 + i];

                }

                block[k * stride + u * step] = sum;

            }

        }

    }

    private static void Write(BitWriter bits, int[] values, ref int previous, (int Code, int Length)[] dc, (int Code, int Length)[] ac) {

        var change = values[0] - previous;
        var size = Size(change);

        previous = values[0];
        bits.Write(dc[size].Code, dc[size].Length);
        bits.Write(change < 0 ? change + (1 << size) - 1 : change, size);

        var zeros = 0;
        var last = Array.FindLastIndex(values, v => v != 0);

        for (var i = 1; i <= last; i++) {

            if (values[i] == 0) {

                zeros++;

                continue;

            }

            for (; zeros > 15; zeros -= 16) {

                bits.Write(ac[0xF0].Code, ac[0xF0].Length);

            }

            size = Size(values[i]);

            var symbol = zeros << 4 | size;

            bits.Write(ac[symbol].Code, ac[symbol].Length);
            bits.Write(values[i] < 0 ? values[i] + (1 << size) - 1 : values[i], size);
            zeros = 0;

        }

        if (last < 63) {

            bits.Write(ac[0].Code, ac[0].Length);

        }

    }

    private static int Size(int value) => 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Abs(value));

    private static void Table(Stream output, byte id, byte[] counts, byte[] symbols) {

        output.Write([0xFF, 0xC4, (byte)((19 + symbols.Length) >> 8), (byte)(19 + symbols.Length), id]);
        output.Write(counts);
        output.Write(symbols);

    }

    private static (int Code, int Length)[] Codes(byte[] counts, byte[] symbols) {

        var codes = new (int, int)[256];
        var code = 0;
        var k = 0;

        for (var length = 1; length <= 16; length++) {

            for (var i = 0; i < counts[length - 1]; i++) {

                codes[symbols[k++]] = (code++, length);

            }

            code <<= 1;

        }

        return codes;

    }

    private sealed class BitWriter(Stream output) {

        private uint _bits;
        private int _count;

        public void Write(int value, int length) {

            for (var i = length - 1; i >= 0; i--) {

                _bits = _bits << 1 | (uint)(value >> i & 1);

                if (++_count == 8) {

                    output.WriteByte((byte)_bits);

                    if ((byte)_bits == 0xFF) {

                        output.WriteByte(0);

                    }

                    _bits = 0;
                    _count = 0;

                }

            }

        }

        public void Flush() => Write(0x7F, (8 - _count) % 8);

    }

}
