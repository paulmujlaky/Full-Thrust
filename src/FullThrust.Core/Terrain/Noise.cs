using System.Runtime.CompilerServices;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Gradient noise on a hashed integer lattice, in doubles: it never repeats at planetary scale and stays exact down to millimetres.
public static class Noise {

    // Roughly in [-1, 1], with its gradient per unit of p.
    public static double Gradient(double3 p, uint seed, out double3 derivative) {

        var fx = Math.Floor(p.X);
        var fy = Math.Floor(p.Y);
        var fz = Math.Floor(p.Z);

        var x = p.X - fx;
        var y = p.Y - fy;
        var z = p.Z - fz;

        var ux = Fade(x);
        var uy = Fade(y);
        var uz = Fade(z);

        var dx = FadeDerivative(x);
        var dy = FadeDerivative(y);
        var dz = FadeDerivative(z);

        ulong x0, y0, z0, x1, y1, z1;

        unchecked {

            x0 = (ulong)(long)fx * HashX;
            y0 = (ulong)(long)fy * HashY;
            z0 = (ulong)(long)fz * HashZ ^ seed * HashSeed;
            x1 = x0 + HashX;
            y1 = y0 + HashY;
            z1 = ((ulong)(long)fz * HashZ + HashZ) ^ seed * HashSeed;

        }

        var ga = Corner(Finish(x0 ^ y0 ^ z0));
        var gb = Corner(Finish(x1 ^ y0 ^ z0));
        var gc = Corner(Finish(x0 ^ y1 ^ z0));
        var gd = Corner(Finish(x1 ^ y1 ^ z0));
        var ge = Corner(Finish(x0 ^ y0 ^ z1));
        var gf = Corner(Finish(x1 ^ y0 ^ z1));
        var gg = Corner(Finish(x0 ^ y1 ^ z1));
        var gh = Corner(Finish(x1 ^ y1 ^ z1));

        var va = double3.Dot(ga, new double3(x, y, z));
        var vb = double3.Dot(gb, new double3(x - 1, y, z));
        var vc = double3.Dot(gc, new double3(x, y - 1, z));
        var vd = double3.Dot(gd, new double3(x - 1, y - 1, z));
        var ve = double3.Dot(ge, new double3(x, y, z - 1));
        var vf = double3.Dot(gf, new double3(x - 1, y, z - 1));
        var vg = double3.Dot(gg, new double3(x, y - 1, z - 1));
        var vh = double3.Dot(gh, new double3(x - 1, y - 1, z - 1));

        var k1 = vb - va;
        var k2 = vc - va;
        var k3 = ve - va;
        var k4 = va - vb - vc + vd;
        var k5 = va - vc - ve + vg;
        var k6 = va - vb - ve + vf;
        var k7 = -va + vb + vc - vd + ve - vf - vg + vh;

        var gradient = ga + ux * (gb - ga) + uy * (gc - ga) + uz * (ge - ga) + ux * uy * (ga - gb - gc + gd) + uy * uz * (ga - gc - ge + gg) + uz * ux * (ga - gb - ge + gf) + ux * uy * uz * (-ga + gb + gc - gd + ge - gf - gg + gh);

        derivative = gradient + new double3(
            dx * (k1 + k4 * uy + k6 * uz + k7 * uy * uz),
            dy * (k2 + k5 * uz + k4 * ux + k7 * uz * ux),
            dz * (k3 + k6 * ux + k5 * uy + k7 * ux * uy));

        return va + k1 * ux + k2 * uy + k3 * uz + k4 * ux * uy + k5 * uy * uz + k6 * uz * ux + k7 * ux * uy * uz;

    }

    // The value alone: the same noise, without the derivative work, and hashing each axis once rather than per corner.
    public static double Gradient(double3 p, uint seed) {

        var fx = Math.Floor(p.X);
        var fy = Math.Floor(p.Y);
        var fz = Math.Floor(p.Z);

        var x = p.X - fx;
        var y = p.Y - fy;
        var z = p.Z - fz;

        unchecked {

            var x0 = (ulong)(long)fx * HashX;
            var y0 = (ulong)(long)fy * HashY;
            var z0 = (ulong)(long)fz * HashZ ^ seed * HashSeed;
            var x1 = x0 + HashX;
            var y1 = y0 + HashY;
            var z1 = ((ulong)(long)fz * HashZ + HashZ) ^ seed * HashSeed;

            var va = Dot(Finish(x0 ^ y0 ^ z0), x, y, z);
            var vb = Dot(Finish(x1 ^ y0 ^ z0), x - 1, y, z);
            var vc = Dot(Finish(x0 ^ y1 ^ z0), x, y - 1, z);
            var vd = Dot(Finish(x1 ^ y1 ^ z0), x - 1, y - 1, z);
            var ve = Dot(Finish(x0 ^ y0 ^ z1), x, y, z - 1);
            var vf = Dot(Finish(x1 ^ y0 ^ z1), x - 1, y, z - 1);
            var vg = Dot(Finish(x0 ^ y1 ^ z1), x, y - 1, z - 1);
            var vh = Dot(Finish(x1 ^ y1 ^ z1), x - 1, y - 1, z - 1);

            var ux = Fade(x);
            var uy = Fade(y);
            var uz = Fade(z);

            var a = va + ux * (vb - va);
            var b = vc + ux * (vd - vc);
            var c = ve + ux * (vf - ve);
            var d = vg + ux * (vh - vg);
            var e = a + uy * (b - a);

            return e + uz * (c + uy * (d - c) - e);

        }

    }

    private const ulong HashX = 0x9E3779B97F4A7C15UL;
    private const ulong HashY = 0xC2B2AE3D27D4EB4FUL;
    private const ulong HashZ = 0x165667B19E3779F9UL;
    private const ulong HashSeed = 0x27D4EB2F165667C5UL;

    private static ulong Finish(ulong h) {

        unchecked {

            h ^= h >> 33;
            h *= 0xFF51AFD7ED558CCDUL;
            h ^= h >> 33;
            h *= 0xC4CEB9FE1A85EC53UL;
            h ^= h >> 33;

            return h;

        }

    }

    // The dot product of Corner's gradient for a hash with an offset, without building the vector.
    private static double Dot(ulong hash, double x, double y, double z) => (hash >> 60) switch {

        0 or 12 => x + y,
        1 or 13 => -x + y,
        2 => x - y,
        3 => -x - y,
        4 => x + z,
        5 => -x + z,
        6 => x - z,
        7 => -x - z,
        8 => y + z,
        9 or 14 => -y + z,
        10 => y - z,
        _ => -y - z,

    };

    // Fractal sum normalised to roughly [-1, 1] over all its octaves, so its size never changes with the cutoff; octaves shorter than cutoff (in units of p) fade out instead of aliasing.
    public static double Fbm(double3 p, uint seed, int octaves, double gain = 0.5, double cutoff = 0) {

        var sum = 0.0;
        var amplitude = 1.0;
        var total = gain == 1 ? octaves : (1 - Math.Pow(gain, octaves)) / (1 - gain);
        var wavelength = 1.0;

        for (var i = 0; i < octaves; i++) {

            var fade = Band(wavelength, cutoff);

            if (fade <= 0) {

                break;

            }

            sum += amplitude * fade * Gradient(p, seed + (uint)i * 0x9E3779B9u);
            amplitude *= gain;
            wavelength *= 0.5;
            p = Rotate(p) * 2;

        }

        return total > 0 ? sum / total : 0;

    }

    // Fbm as above, plus the same sum cut off no finer than coarse, and the gradient per unit of p of the octaves no shorter than finest whatever the cutoff: both stay the same at every sample spacing finer than them.
    public static double Fbm(double3 p, uint seed, int octaves, double gain, double cutoff, double coarse, double finest, out double broad, out double3 slope) {

        var sum = 0.0;
        var broadSum = 0.0;
        var slopeSum = double3.Zero;
        var amplitude = 1.0;
        var total = gain == 1 ? octaves : (1 - Math.Pow(gain, octaves)) / (1 - gain);
        var wavelength = 1.0;
        var coarseCutoff = Math.Max(cutoff, coarse);

        for (var i = 0; i < octaves; i++) {

            var fade = Band(wavelength, cutoff);
            var sloped = wavelength >= finest;

            if (fade <= 0 && !sloped) {

                break;

            }

            var octaveSeed = seed + (uint)i * 0x9E3779B9u;
            double n;

            if (sloped) {

                n = Gradient(p, octaveSeed, out var derivative);
                slopeSum += RotateBack(derivative, i) * (amplitude / wavelength);

            } else {

                n = Gradient(p, octaveSeed);

            }

            sum += amplitude * fade * n;
            broadSum += amplitude * Band(wavelength, coarseCutoff) * n;
            amplitude *= gain;
            wavelength *= 0.5;
            p = Rotate(p) * 2;

        }

        broad = total > 0 ? broadSum / total : 0;
        slope = total > 0 ? slopeSum / total : double3.Zero;

        return total > 0 ? sum / total : 0;

    }

    // A smooth vector field for warping, from the gradients of one fractal: a third of the cost of three separate fractals, with about the same spread as one Fbm.
    public static double3 Swirl(double3 p, uint seed, int octaves, double gain = 0.5) {

        var sum = double3.Zero;
        var amplitude = 0.18;

        for (var i = 0; i < octaves; i++) {

            Gradient(p, seed + (uint)i * 0x9E3779B9u, out var derivative);
            sum += RotateBack(derivative, i) * amplitude;
            amplitude *= gain;
            p = Rotate(p) * 2;

        }

        return sum;

    }

    // 1 for wavelengths of six sample spacings, 0 at three: a triangle mesh draws anything shorter as sawteeth along its diagonals.
    public static double Band(double wavelength, double cutoff) {

        if (cutoff <= 0) {

            return 1;

        }

        var t = Math.Clamp((wavelength / cutoff - 3) / 3, 0, 1);

        return t * t * (3 - 2 * t);

    }

    // Waves running along axis, in cycles per unit of p, with a hashed phase at each lattice corner: stripes that branch and merge where the phases disagree. Returns the wave in [-1, 1] and its quadrature, which times axis and tau is its gradient.
    public static double Phasor(double3 p, double3 axis, uint seed, out double quadrature) {

        var fx = Math.Floor(p.X);
        var fy = Math.Floor(p.Y);
        var fz = Math.Floor(p.Z);

        var x = p.X - fx;
        var y = p.Y - fy;
        var z = p.Z - fz;

        var ux = Fade(x);
        var uy = Fade(y);
        var uz = Fade(z);

        // One sine for the cell and one per axis: stepping to a corner turns the wave back by that axis's share of a cycle.
        var (s0, c0) = Math.SinCos(Math.Tau * (x * axis.X + y * axis.Y + z * axis.Z));
        var (sx, cx) = Math.SinCos(Math.Tau * axis.X);
        var (sy, cy) = Math.SinCos(Math.Tau * axis.Y);
        var (sz, cz) = Math.SinCos(Math.Tau * axis.Z);

        var cosine = 0.0;
        var sine = 0.0;

        for (var corner = 0; corner < 8; corner++) {

            var ox = corner & 1;
            var oy = (corner >> 1) & 1;
            var oz = corner >> 2;

            var c = c0;
            var s = s0;

            if (ox != 0) {

                (c, s) = (c * cx + s * sx, s * cx - c * sx);

            }

            if (oy != 0) {

                (c, s) = (c * cy + s * sy, s * cy - c * sy);

            }

            if (oz != 0) {

                (c, s) = (c * cz + s * sz, s * cz - c * sz);

            }

            var phase = (int)(Mix((long)fx + ox, (long)fy + oy, (long)fz + oz, seed) >> 56) * 2;
            var pc = Phases[phase];
            var ps = Phases[phase + 1];
            var weight = (ox == 0 ? 1 - ux : ux) * (oy == 0 ? 1 - uy : uy) * (oz == 0 ? 1 - uz : uz);

            cosine += weight * (c * pc - s * ps);
            sine += weight * (s * pc + c * ps);

        }

        quadrature = -sine;

        return cosine;

    }

    // Cosine and sine of 256 evenly spaced phases.
    private static readonly double[] Phases = BuildPhases();

    private static double[] BuildPhases() {

        var table = new double[512];

        for (var i = 0; i < 256; i++) {

            (table[2 * i + 1], table[2 * i]) = Math.SinCos(Math.Tau * i / 256);

        }

        return table;

    }

    // Turns each octave off the lattice axes of the last, so their grids never line up.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double3 Rotate(double3 p) => new(0.00 * p.X + 0.80 * p.Y + 0.60 * p.Z + 31.4, -0.80 * p.X + 0.36 * p.Y - 0.48 * p.Z + 12.7, -0.60 * p.X - 0.48 * p.Y + 0.64 * p.Z + 57.1);

    // Rotate's linear part, for carrying gradients back through it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double3 RotateBack(double3 g) => new(0.00 * g.X - 0.80 * g.Y - 0.60 * g.Z, 0.80 * g.X + 0.36 * g.Y - 0.48 * g.Z, 0.60 * g.X - 0.48 * g.Y + 0.64 * g.Z);

    // RotateBack applied turns times, from a table: an octave loop carries every gradient back to the first octave's frame.
    public static double3 RotateBack(double3 g, int turns) {

        var m = Turns.AsSpan(9 * Math.Min(turns, MaxTurns), 9);

        return new double3(m[0] * g.X + m[1] * g.Y + m[2] * g.Z, m[3] * g.X + m[4] * g.Y + m[5] * g.Z, m[6] * g.X + m[7] * g.Y + m[8] * g.Z);

    }

    private const int MaxTurns = 32;

    private static readonly double[] Turns = BuildTurns();

    private static double[] BuildTurns() {

        var table = new double[9 * (MaxTurns + 1)];

        for (var c = 0; c < 3; c++) {

            var column = new double3(c == 0 ? 1 : 0, c == 1 ? 1 : 0, c == 2 ? 1 : 0);

            for (var t = 0; t <= MaxTurns; t++) {

                table[9 * t + c] = column.X;
                table[9 * t + 3 + c] = column.Y;
                table[9 * t + 6 + c] = column.Z;
                column = RotateBack(column);

            }

        }

        return table;

    }

    // Uniform in [0, 1) from integer cell coordinates.
    public static double Hash(long x, long y, long z, uint seed) => (Mix(x, y, z, seed) >> 11) * (1.0 / (1UL << 53));

    public static ulong Mix(long x, long y, long z, uint seed) {

        unchecked {

            return Finish((ulong)x * HashX ^ (ulong)y * HashY ^ (ulong)z * HashZ ^ seed * HashSeed);

        }

    }

    public static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double3 Corner(ulong hash) {

        // Twelve cube edge directions plus four repeats, so every gradient has the same length.
        return (hash >> 60) switch {

            0 => new double3(1, 1, 0),
            1 => new double3(-1, 1, 0),
            2 => new double3(1, -1, 0),
            3 => new double3(-1, -1, 0),
            4 => new double3(1, 0, 1),
            5 => new double3(-1, 0, 1),
            6 => new double3(1, 0, -1),
            7 => new double3(-1, 0, -1),
            8 => new double3(0, 1, 1),
            9 => new double3(0, -1, 1),
            10 => new double3(0, 1, -1),
            11 => new double3(0, -1, -1),
            12 => new double3(1, 1, 0),
            13 => new double3(-1, 1, 0),
            14 => new double3(0, -1, 1),
            _ => new double3(0, -1, -1),

        };

    }

    private static double Fade(double t) => t * t * t * (t * (t * 6 - 15) + 10);

    private static double FadeDerivative(double t) => 30 * t * t * (t * (t - 2) + 1);

}
