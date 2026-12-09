using System.Buffers.Binary;

namespace FullThrust.TerrainBake;

// BC1 (DXT1) encoder: endpoints along the block's principal colour axis, then one least-squares refit to the chosen indices.
public static class Bc1 {

    // rgb holds 8-bit sRGB triples, width x height; output gets ceil(width / 4) x ceil(height / 4) blocks.
    public static void Encode(ReadOnlySpan<byte> rgb, int width, int height, Span<byte> output) {

        var blocksX = (width + 3) / 4;
        var blocksY = (height + 3) / 4;

        Span<float> block = stackalloc float[48];

        for (var by = 0; by < blocksY; by++) {

            for (var bx = 0; bx < blocksX; bx++) {

                for (var p = 0; p < 16; p++) {

                    var x = Math.Min(bx * 4 + (p & 3), width - 1);
                    var y = Math.Min(by * 4 + (p >> 2), height - 1);
                    var i = (y * width + x) * 3;

                    block[p * 3] = rgb[i];
                    block[p * 3 + 1] = rgb[i + 1];
                    block[p * 3 + 2] = rgb[i + 2];

                }

                EncodeBlock(block, output.Slice((by * blocksX + bx) * 8, 8));

            }

        }

    }

    private static void EncodeBlock(ReadOnlySpan<float> block, Span<byte> output) {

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

        Fit(block, e0, e1, indices);
        Refit(block, indices, e0, e1);
        Write(block, e0, e1, output);

    }

    private static void Fit(ReadOnlySpan<float> block, ReadOnlySpan<float> e0, ReadOnlySpan<float> e1, Span<int> indices) {

        Span<float> palette = stackalloc float[12];

        Palette(e0, e1, palette);

        for (var p = 0; p < 16; p++) {

            indices[p] = Closest(block.Slice(p * 3, 3), palette);

        }

    }

    // Least squares endpoints for the current assignment, with weights 1, 0, 2/3, 1/3 on e0.
    private static void Refit(ReadOnlySpan<float> block, ReadOnlySpan<int> indices, Span<float> e0, Span<float> e1) {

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

            e0[c] = Math.Clamp((ax[c] * bb - bx[c] * ab) / det, 0, 255);
            e1[c] = Math.Clamp((bx[c] * aa - ax[c] * ab) / det, 0, 255);

        }

    }

    private static void Write(ReadOnlySpan<float> block, ReadOnlySpan<float> e0, ReadOnlySpan<float> e1, Span<byte> output) {

        var c0 = To565(e0);
        var c1 = To565(e1);

        // Four-colour mode needs c0 > c1; equal endpoints mean a flat block.
        if (c0 < c1) {

            (c0, c1) = (c1, c0);

        }

        Span<float> q0 = stackalloc float[3];
        Span<float> q1 = stackalloc float[3];
        Span<float> palette = stackalloc float[12];

        From565(c0, q0);
        From565(c1, q1);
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
            var distance = dr * dr * 0.3f + dg * dg * 0.59f + db * db * 0.11f;

            if (distance < bestDistance) {

                bestDistance = distance;
                best = i;

            }

        }

        return best;

    }

    private static ushort To565(ReadOnlySpan<float> c) {

        var r = (int)MathF.Round(Math.Clamp(c[0], 0, 255) * 31 / 255);
        var g = (int)MathF.Round(Math.Clamp(c[1], 0, 255) * 63 / 255);
        var b = (int)MathF.Round(Math.Clamp(c[2], 0, 255) * 31 / 255);

        return (ushort)((r << 11) | (g << 5) | b);

    }

    private static void From565(ushort c, Span<float> rgb) {

        rgb[0] = ((c >> 11) & 31) * 255f / 31;
        rgb[1] = ((c >> 5) & 63) * 255f / 63;
        rgb[2] = (c & 31) * 255f / 31;

    }

}
