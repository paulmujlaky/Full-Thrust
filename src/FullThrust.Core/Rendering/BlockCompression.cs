using System.Buffers.Binary;
using Brutal.Numerics;

namespace FullThrust.Core.Rendering;

// BC1 and BC3 encoders: colour endpoints along the block's weighted principal axis, refitted once by least squares; BC3 alpha spans the block's range.
public static partial class BlockCompression {

    public const int Bc1BlockBytes = 8;

    public const int Bc3BlockBytes = 16;

    public const int Bc4BlockBytes = 8;

    public static readonly float3 Luminance = new(0.3f, 0.59f, 0.11f);

    public static int Bytes(int width, int height, int blockBytes) => (width + 3) / 4 * ((height + 3) / 4) * blockBytes;

    // rgb holds 8-bit triples, width x height; output gets ceil(width / 4) x ceil(height / 4) blocks.
    public static void EncodeBc1(ReadOnlySpan<byte> rgb, int width, int height, Span<byte> output) {

        var blocksX = (width + 3) / 4;
        var blocksY = (height + 3) / 4;

        for (var by = 0; by < blocksY; by++) {

            for (var bx = 0; bx < blocksX; bx++) {

                EncodeColour(rgb, 3, width, height, bx, by, Luminance, output.Slice((by * blocksX + bx) * Bc1BlockBytes, Bc1BlockBytes));

            }

        }

    }

    // rgba holds 8-bit quadruples; weights rate each colour channel's error, so packed data can favour its most important channel.
    public static void EncodeBc3(byte[] rgba, int width, int height, float3 weights, byte[] output, int outputOffset) {

        var blocksX = (width + 3) / 4;
        var blocksY = (height + 3) / 4;

        Parallel.For(0, blocksY, by => {

            for (var bx = 0; bx < blocksX; bx++) {

                var block = output.AsSpan(outputOffset + (by * blocksX + bx) * Bc3BlockBytes, Bc3BlockBytes);

                EncodeChannel(rgba, 4, 3, width, height, bx, by, block[..8]);
                EncodeColour(rgba, 4, width, height, bx, by, weights, block[8..]);

            }

        });

    }

    // One byte a pixel.
    public static byte[] EncodeBc4(byte[] values, int width, int height) {

        var blocksX = (width + 3) / 4;
        var output = new byte[Bytes(width, height, Bc4BlockBytes)];

        Parallel.For(0, (height + 3) / 4, by => {

            for (var bx = 0; bx < blocksX; bx++) {

                EncodeChannel(values, 1, 0, width, height, bx, by, output.AsSpan((by * blocksX + bx) * Bc4BlockBytes, Bc4BlockBytes));

            }

        });

        return output;

    }

    private static void EncodeChannel(ReadOnlySpan<byte> pixels, int stride, int channel, int width, int height, int bx, int by, Span<byte> output) {

        Span<byte> values = stackalloc byte[16];
        byte lo = 255;
        byte hi = 0;

        for (var p = 0; p < 16; p++) {

            var x = Math.Min(bx * 4 + (p & 3), width - 1);
            var y = Math.Min(by * 4 + (p >> 2), height - 1);
            var a = pixels[(y * width + x) * stride + channel];

            values[p] = a;
            lo = Math.Min(lo, a);
            hi = Math.Max(hi, a);

        }

        // a0 > a1 selects the eight-value mode: the endpoints, then six even steps between them.
        output[0] = hi;
        output[1] = lo;

        var bits = 0ul;

        if (hi > lo) {

            for (var p = 0; p < 16; p++) {

                var step = (int)MathF.Round((hi - values[p]) * 7f / (hi - lo));
                var index = step == 0 ? 0 : step == 7 ? 1 : step + 1;

                bits |= (ulong)index << (p * 3);

            }

        }

        for (var i = 0; i < 6; i++) {

            output[2 + i] = (byte)(bits >> (i * 8));

        }

    }

    private static void EncodeColour(ReadOnlySpan<byte> pixels, int stride, int width, int height, int bx, int by, float3 weights, Span<byte> output) {

        // The fit runs in a space scaled by the square root of each weight, where Euclidean error is the weighted error.
        Span<float> scale = [MathF.Sqrt(weights.X), MathF.Sqrt(weights.Y), MathF.Sqrt(weights.Z)];
        Span<float> block = stackalloc float[48];

        for (var p = 0; p < 16; p++) {

            var x = Math.Min(bx * 4 + (p & 3), width - 1);
            var y = Math.Min(by * 4 + (p >> 2), height - 1);
            var i = (y * width + x) * stride;

            for (var c = 0; c < 3; c++) {

                block[p * 3 + c] = pixels[i + c] * scale[c];

            }

        }

        float mr = 0, mg = 0, mb = 0;

        for (var p = 0; p < 16; p++) {

            mr += block[p * 3];
            mg += block[p * 3 + 1];
            mb += block[p * 3 + 2];

        }

        mr /= 16;
        mg /= 16;
        mb /= 16;

        float crr = 0, crg = 0, crb = 0, cgg = 0, cgb = 0, cbb = 0;

        for (var p = 0; p < 16; p++) {

            var r = block[p * 3] - mr;
            var g = block[p * 3 + 1] - mg;
            var b = block[p * 3 + 2] - mb;

            crr += r * r;
            crg += r * g;
            crb += r * b;
            cgg += g * g;
            cgb += g * b;
            cbb += b * b;

        }

        // Power iteration for the principal axis; luminance is a good start for natural imagery.
        float ar = 0.3f, ag = 0.59f, ab = 0.11f;

        for (var k = 0; k < 6; k++) {

            var nr = crr * ar + crg * ag + crb * ab;
            var ng = crg * ar + cgg * ag + cgb * ab;
            var nb = crb * ar + cgb * ag + cbb * ab;
            var length = MathF.Sqrt(nr * nr + ng * ng + nb * nb);

            if (length < 1e-6f) {

                break;

            }

            ar = nr / length;
            ag = ng / length;
            ab = nb / length;

        }

        float lo = float.MaxValue, hi = float.MinValue;

        for (var p = 0; p < 16; p++) {

            var t = (block[p * 3] - mr) * ar + (block[p * 3 + 1] - mg) * ag + (block[p * 3 + 2] - mb) * ab;

            lo = MathF.Min(lo, t);
            hi = MathF.Max(hi, t);

        }

        // Inset the extremes slightly: the endpoints are rarely the best fit for the interpolated colours.
        var inset = (hi - lo) / 32;

        lo += inset;
        hi -= inset;

        Span<float> e0 = [mr + ar * hi, mg + ag * hi, mb + ab * hi];
        Span<float> e1 = [mr + ar * lo, mg + ag * lo, mb + ab * lo];
        Span<int> indices = stackalloc int[16];
        Span<float> palette = stackalloc float[12];

        Palette(e0, e1, palette);

        for (var p = 0; p < 16; p++) {

            indices[p] = Closest(block.Slice(p * 3, 3), palette);

        }

        Refit(block, indices, scale, e0, e1);
        Write(block, scale, e0, e1, output);

    }

    // Least squares endpoints for the current assignment, with weights 1, 0, 2/3, 1/3 on e0.
    private static void Refit(ReadOnlySpan<float> block, ReadOnlySpan<int> indices, ReadOnlySpan<float> scale, Span<float> e0, Span<float> e1) {

        ReadOnlySpan<float> weights = [1f, 0f, 2f / 3, 1f / 3];

        float aa = 0, ab = 0, bb = 0;
        Span<float> ax = stackalloc float[3];
        Span<float> bx = stackalloc float[3];

        for (var p = 0; p < 16; p++) {

            var a = weights[indices[p]];
            var b = 1 - a;

            aa += a * a;
            ab += a * b;
            bb += b * b;

            for (var c = 0; c < 3; c++) {

                ax[c] += a * block[p * 3 + c];
                bx[c] += b * block[p * 3 + c];

            }

        }

        var det = aa * bb - ab * ab;

        if (MathF.Abs(det) < 1e-4f) {

            return;

        }

        for (var c = 0; c < 3; c++) {

            e0[c] = Math.Clamp((ax[c] * bb - bx[c] * ab) / det, 0, 255 * scale[c]);
            e1[c] = Math.Clamp((bx[c] * aa - ax[c] * ab) / det, 0, 255 * scale[c]);

        }

    }

    private static void Write(ReadOnlySpan<float> block, ReadOnlySpan<float> scale, ReadOnlySpan<float> e0, ReadOnlySpan<float> e1, Span<byte> output) {

        var c0 = To565(e0, scale);
        var c1 = To565(e1, scale);

        // Four-colour mode needs c0 > c1 in BC1; equal endpoints mean a flat block.
        if (c0 < c1) {

            (c0, c1) = (c1, c0);

        }

        Span<float> q0 = stackalloc float[3];
        Span<float> q1 = stackalloc float[3];
        Span<float> palette = stackalloc float[12];

        From565(c0, scale, q0);
        From565(c1, scale, q1);
        Palette(q0, q1, palette);

        var bits = 0u;

        if (c0 != c1) {

            for (var p = 0; p < 16; p++) {

                bits |= (uint)Closest(block.Slice(p * 3, 3), palette) << (p * 2);

            }

        }

        BinaryPrimitives.WriteUInt16LittleEndian(output, c0);
        BinaryPrimitives.WriteUInt16LittleEndian(output[2..], c1);
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..], bits);

    }

    private static void Palette(ReadOnlySpan<float> e0, ReadOnlySpan<float> e1, Span<float> palette) {

        for (var c = 0; c < 3; c++) {

            palette[c] = e0[c];
            palette[3 + c] = e1[c];
            palette[6 + c] = (2 * e0[c] + e1[c]) / 3;
            palette[9 + c] = (e0[c] + 2 * e1[c]) / 3;

        }

    }

    private static int Closest(ReadOnlySpan<float> colour, ReadOnlySpan<float> palette) {

        var best = 0;
        var bestDistance = float.MaxValue;

        for (var i = 0; i < 4; i++) {

            var dr = colour[0] - palette[i * 3];
            var dg = colour[1] - palette[i * 3 + 1];
            var db = colour[2] - palette[i * 3 + 2];
            var distance = dr * dr + dg * dg + db * db;

            if (distance < bestDistance) {

                bestDistance = distance;
                best = i;

            }

        }

        return best;

    }

    private static ushort To565(ReadOnlySpan<float> c, ReadOnlySpan<float> scale) {

        var r = (int)MathF.Round(Math.Clamp(c[0] / scale[0], 0, 255) * 31 / 255);
        var g = (int)MathF.Round(Math.Clamp(c[1] / scale[1], 0, 255) * 63 / 255);
        var b = (int)MathF.Round(Math.Clamp(c[2] / scale[2], 0, 255) * 31 / 255);

        return (ushort)((r << 11) | (g << 5) | b);

    }

    private static void From565(ushort c, ReadOnlySpan<float> scale, Span<float> rgb) {

        rgb[0] = ((c >> 11) & 31) * 255f / 31 * scale[0];
        rgb[1] = ((c >> 5) & 63) * 255f / 63 * scale[1];
        rgb[2] = (c & 31) * 255f / 31 * scale[2];

    }

}
