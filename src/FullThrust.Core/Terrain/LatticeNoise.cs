using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// The noise the ground is made of, a cell's eight corners at once. Cells are found in doubles, so it stays exact down to millimetres anywhere on a planet.
public static class LatticeNoise {

    private static readonly Vector256<float> CornerX = Vector256.Create(0f, 1, 0, 1, 0, 1, 0, 1);
    private static readonly Vector256<float> CornerY = Vector256.Create(0f, 0, 1, 1, 0, 0, 1, 1);
    private static readonly Vector256<float> CornerZ = Vector256.Create(0f, 0, 0, 0, 1, 1, 1, 1);

    // The corners' shares of the hash.
    private static readonly Vector256<uint> StepX = Vector256.Create(0u, 1, 0, 1, 0, 1, 0, 1) * 0x9E3779B1u;
    private static readonly Vector256<uint> StepY = Vector256.Create(0u, 0, 1, 1, 0, 0, 1, 1) * 0x85EBCA77u;
    private static readonly Vector256<uint> StepZ = Vector256.Create(0u, 0, 0, 0, 1, 1, 1, 1) * 0xC2B2AE3Du;

    // The way from each corner of p's cell to p, the corner's share of the point, and its hash.
    private readonly ref struct Cell {

        public readonly Vector256<float> X;
        public readonly Vector256<float> Y;
        public readonly Vector256<float> Z;
        public readonly Vector256<float> Weight;
        public readonly Vector256<uint> Hash;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Cell(double3 p, uint seed) {

            var bx = Math.Floor(p.X);
            var by = Math.Floor(p.Y);
            var bz = Math.Floor(p.Z);
            var fx = (float)(p.X - bx);
            var fy = (float)(p.Y - by);
            var fz = (float)(p.Z - bz);

            X = Vector256.Create(fx) - CornerX;
            Y = Vector256.Create(fy) - CornerY;
            Z = Vector256.Create(fz) - CornerZ;

            var h = Vector256.Create((uint)(int)bx * 0x9E3779B1u) + StepX;

            h ^= Vector256.Create((uint)(int)by * 0x85EBCA77u) + StepY;
            h ^= Vector256.Create((uint)(int)bz * 0xC2B2AE3Du) + StepZ;
            h ^= Vector256.Create(seed * 0x27D4EB2Fu);
            h ^= h >>> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >>> 12;
            h *= 0x297A2D39u;
            Hash = h ^ (h >>> 15);

            Weight = Share(CornerX, fx) * Share(CornerY, fy) * Share(CornerZ, fz);

        }

        private static Vector256<float> Share(Vector256<float> corner, float t) {

            var fade = t * t * t * (t * (t * 6 - 15) + 10);

            return corner * (2 * fade - 1) + Vector256.Create(1 - fade);

        }

        // Each corner's slope runs to the middle of one of a cube's twelve edges, picked by four bits of its hash.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Sum(int shift) {

            var pick = Hash >>> shift & Vector256.Create(15u);
            var u = Vector256.ConditionalSelect(Vector256.LessThan(pick, Vector256.Create(8u)).AsSingle(), X, Y);
            var other = Vector256.Equals(pick & Vector256.Create(13u), Vector256.Create(12u)).AsSingle();
            var v = Vector256.ConditionalSelect(Vector256.LessThan(pick, Vector256.Create(4u)).AsSingle(), Y, Vector256.ConditionalSelect(other, X, Z));

            u ^= (pick << 31).AsSingle();
            v ^= ((pick >>> 1) << 31).AsSingle();

            return Vector256.Sum((u + v) * Weight);

        }

    }

    // Roughly in [-1, 1].
    public static double Gradient(double3 p, uint seed) => new Cell(p, seed).Sum(28);

    // Two such fields that have nothing to do with one another, for little more than the price of one.
    public static void Pair(double3 p, uint seed, out double a, out double b) {

        var cell = new Cell(p, seed);

        a = cell.Sum(28);
        b = cell.Sum(20);

    }

    // Fractal sum normalised to roughly [-1, 1] over all its octaves, so its size never changes with the cutoff; octaves shorter than cutoff (in units of p) fade out instead of aliasing.
    public static double Fbm(double3 p, uint seed, int octaves, double gain = 0.5, double cutoff = 0) {

        var sum = 0.0;
        var amplitude = 1.0;
        var total = 0.0;
        var wavelength = 1.0;

        for (var i = 0; i < octaves; i++) {

            var fade = Noise.Band(wavelength, cutoff);

            total += amplitude;

            if (fade > 0) {

                sum += amplitude * fade * Gradient(p, seed + (uint)i * 0x9E3779B9u);

            }

            amplitude *= gain;
            wavelength *= 0.5;
            p = Noise.Rotate(p) * 2;

        }

        return sum / total;

    }

    // Waves running along axis, in cycles per unit of p, with a hashed phase at each lattice corner: stripes that branch and merge where the phases disagree. Returns the wave in [-1, 1] and its quadrature, which times axis and tau is its gradient.
    public static double Phasor(double3 p, double3 axis, uint seed, out double quadrature) {

        var cell = new Cell(p, seed);
        var turns = cell.X * (float)axis.X + cell.Y * (float)axis.Y + cell.Z * (float)axis.Z + Vector256.ConvertToSingle((cell.Hash >>> 8).AsInt32()) * (1f / (1 << 24));

        quadrature = -Vector256.Sum(Sine(turns) * cell.Weight);

        return Vector256.Sum(Sine(turns + Vector256.Create(0.25f)) * cell.Weight);

    }

    // Of an angle in turns, to a part in a thousand.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Sine(Vector256<float> turns) {

        turns -= Vector256.Floor(turns + Vector256.Create(0.5f));

        var bow = turns * (Vector256.Create(8f) - Vector256.Abs(turns) * 16f);

        return bow * (Vector256.Create(0.775f) + Vector256.Abs(bow) * 0.225f);

    }

}
