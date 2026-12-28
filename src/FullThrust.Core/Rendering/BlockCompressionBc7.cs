using System.Buffers.Binary;
using System.Numerics;

namespace FullThrust.Core.Rendering;

// BC5 for normal maps, and BC7 in its mode 6 alone: one line through each block with sixteen steps along it, alpha included.
public static partial class BlockCompression {

    public const int Bc5BlockBytes = 16;
    public const int Bc7BlockBytes = 16;

    // Red and green of 8-bit quadruples, each with its own endpoints.
    public static void EncodeBc5(byte[] rgba, int width, int height, byte[] output, int outputOffset) {

        var blocksX = (width + 3) / 4;
        var blocksY = (height + 3) / 4;

        Parallel.For(0, blocksY, by => {

            for (var bx = 0; bx < blocksX; bx++) {

                var block = output.AsSpan(outputOffset + (by * blocksX + bx) * Bc5BlockBytes, Bc5BlockBytes);

                EncodeChannel(rgba, 4, 0, width, height, bx, by, block[..8]);
                EncodeChannel(rgba, 4, 1, width, height, bx, by, block[8..]);

            }

        });

    }

    // Pairs of bytes, on the calling thread alone.
    public static void EncodeBc5(ReadOnlySpan<byte> pairs, int width, int height, Span<byte> output) {

        var blocksX = (width + 3) / 4;

        for (var by = 0; by < (height + 3) / 4; by++) {

            for (var bx = 0; bx < blocksX; bx++) {

                var block = output.Slice((by * blocksX + bx) * Bc5BlockBytes, Bc5BlockBytes);

                EncodeChannel(pairs, 2, 0, width, height, bx, by, block[..8]);
                EncodeChannel(pairs, 2, 1, width, height, bx, by, block[8..]);

            }

        }

    }

    public static void EncodeBc7(byte[] rgba, int width, int height, byte[] output, int outputOffset) {

        var blocksX = (width + 3) / 4;
        var blocksY = (height + 3) / 4;

        Parallel.For(0, blocksY, by => {

            Span<Vector4> pixels = stackalloc Vector4[16];

            for (var bx = 0; bx < blocksX; bx++) {

                for (var p = 0; p < 16; p++) {

                    var x = Math.Min(bx * 4 + (p & 3), width - 1);
                    var y = Math.Min(by * 4 + (p >> 2), height - 1);
                    var i = (y * width + x) * 4;

                    pixels[p] = new Vector4(rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]);

                }

                EncodeMode6(pixels, output.AsSpan(outputOffset + (by * blocksX + bx) * Bc7BlockBytes, Bc7BlockBytes));

            }

        });

    }

    private static void EncodeMode6(ReadOnlySpan<Vector4> pixels, Span<byte> output) {

        var mean = Vector4.Zero;
        var min = pixels[0];

        foreach (var p in pixels) {

            mean += p;
            min = Vector4.Min(min, p);

        }

        mean /= 16;

        Vector4 r = default, g = default, b = default, a = default;

        foreach (var p in pixels) {

            var d = p - mean;

            r += d * d.X;
            g += d * d.Y;
            b += d * d.Z;
            a += d * d.W;

        }

        // Power iteration for the principal axis, from the channel that varies most so the start is never at right angles to it.
        var axis = r;
        var most = r.X;

        if (g.Y > most) {

            axis = g;
            most = g.Y;

        }

        if (b.Z > most) {

            axis = b;
            most = b.Z;

        }

        if (a.W > most) {

            axis = a;

        }

        for (var k = 0; k < 5; k++) {

            var length = axis.Length();

            if (length < 1e-4f) {

                break;

            }

            axis /= length;
            axis = r * axis.X + g * axis.Y + b * axis.Z + a * axis.W;

        }

        var scale = axis.Length();

        axis = scale > 1e-4f ? axis / scale : Vector4.Zero;

        float lo = 0, hi = 0;

        foreach (var p in pixels) {

            var t = Vector4.Dot(p - mean, axis);

            lo = MathF.Min(lo, t);
            hi = MathF.Max(hi, t);

        }

        var e0 = mean + axis * lo;
        var e1 = mean + axis * hi;

        Refit(pixels, ref e0, ref e1);

        // Only an odd endpoint reaches 255, and opaque texels must stay exactly opaque.
        var opaque = min.W >= 255;
        var q0 = Quantise(e0, opaque, out var p0);
        var q1 = Quantise(e1, opaque, out var p1);

        Span<int> indices = stackalloc int[16];

        Assign(pixels, Expand(q0, p0), Expand(q1, p1), indices);

        // The first index is stored without its top bit, which must be zero.
        if (indices[0] >= 8) {

            (q0, q1) = (q1, q0);
            (p0, p1) = (p1, p0);

            for (var i = 0; i < 16; i++) {

                indices[i] = 15 - indices[i];

            }

        }

        var low = 1ul << 6;

        low |= (ulong)q0.X << 7 | (ulong)q1.X << 14;
        low |= (ulong)q0.Y << 21 | (ulong)q1.Y << 28;
        low |= (ulong)q0.Z << 35 | (ulong)q1.Z << 42;
        low |= (ulong)q0.W << 49 | (ulong)q1.W << 56;
        low |= (ulong)(uint)p0 << 63;

        var high = (ulong)(uint)p1 | (ulong)(uint)indices[0] << 1;

        for (var i = 1; i < 16; i++) {

            high |= (ulong)(uint)indices[i] << (i * 4);

        }

        BinaryPrimitives.WriteUInt64LittleEndian(output, low);
        BinaryPrimitives.WriteUInt64LittleEndian(output[8..], high);

    }

    // Least squares endpoints for where each texel falls along the line.
    private static void Refit(ReadOnlySpan<Vector4> pixels, ref Vector4 e0, ref Vector4 e1) {

        var span = e1 - e0;
        var squared = span.LengthSquared();

        if (squared < 1) {

            return;

        }

        float aa = 0, ab = 0, bb = 0;
        var ax = Vector4.Zero;
        var bx = Vector4.Zero;

        foreach (var p in pixels) {

            var t = MathF.Round(Math.Clamp(Vector4.Dot(p - e0, span) / squared, 0, 1) * 15) / 15;
            var s = 1 - t;

            aa += s * s;
            ab += s * t;
            bb += t * t;
            ax += p * s;
            bx += p * t;

        }

        var det = aa * bb - ab * ab;

        if (MathF.Abs(det) < 1e-4f) {

            return;

        }

        e0 = (ax * bb - bx * ab) / det;
        e1 = (bx * aa - ax * ab) / det;

    }

    // Seven bits a channel and one low bit shared by all four.
    private static Vector4 Quantise(Vector4 e, bool opaque, out int low) {

        e = Vector4.Clamp(e, Vector4.Zero, new Vector4(255));

        var odd = Vector4.Clamp(Vector4.Round((e - Vector4.One) / 2), Vector4.Zero, new Vector4(127));
        var even = Vector4.Clamp(Vector4.Round(e / 2), Vector4.Zero, new Vector4(127));

        if (opaque) {

            odd.W = 127;
            low = 1;

            return odd;

        }

        low = (Expand(odd, 1) - e).LengthSquared() < (Expand(even, 0) - e).LengthSquared() ? 1 : 0;

        return low == 1 ? odd : even;

    }

    private static Vector4 Expand(Vector4 q, int low) => q * 2 + new Vector4(low);

    private static void Assign(ReadOnlySpan<Vector4> pixels, Vector4 e0, Vector4 e1, Span<int> indices) {

        var span = e1 - e0;
        var squared = span.LengthSquared();

        for (var i = 0; i < 16; i++) {

            indices[i] = squared > 0 ? (int)MathF.Round(Math.Clamp(Vector4.Dot(pixels[i] - e0, span) / squared, 0, 1) * 15) : 0;

        }

    }

}
