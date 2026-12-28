using System.Runtime.Intrinsics;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// What the finer octaves add to a point of cratered ground: metres of height and 0..1 of fresh ejecta.
public struct RegolithRelief {

    public double Height;
    public float Ejecta;

}

// Craters and rolling ground below the measured data's resolution, an octave of sizes to each lattice of cells. Shaders/regolith.glsl draws the same craters where the mesh is too coarse to carry them, so the two must change together.
public sealed class RegolithField {

    // Radius in metres of the first octave's largest craters, whose cells are four radii wide; each octave halves both.
    public const double Largest = 2048;
    public const int Octaves = 11;

    // Share of an octave's cells holding a crater, on highland and on the younger maria: large ones are in the measured heights already, small ones have worn into equilibrium.
    private static readonly float[] Highland = [0, 0, 0.3f, 0.8f, 0.95f, 1, 1, 1, 1, 1, 1];
    private static readonly float[] Mare = [0, 0, 0.12f, 0.5f, 0.9f, 1, 1, 1, 1, 1, 1];

    // How crisp the freshest of an octave's craters are: small ones are worn round again long before the next one falls.
    private static readonly float[] Crisp = [1, 1, 0.95f, 0.85f, 0.7f, 0.58f, 0.5f, 0.45f, 0.42f, 0.4f, 0.4f];

    // Height of the rolling ground as a share of its octave's cells, and how much of it the measured heights leave to each octave.
    private const float HighlandRoll = 0.024f;
    private const float MareRoll = 0.009f;
    private static readonly float[] Rolling = [0, 0, 0.35f, 0.85f, 1, 1, 1, 1, 1, 1, 1];

    private static readonly Vector256<float> CornerX = Vector256.Create(0f, 1, 0, 1, 0, 1, 0, 1);
    private static readonly Vector256<float> CornerY = Vector256.Create(0f, 0, 1, 1, 0, 0, 1, 1);
    private static readonly Vector256<float> CornerZ = Vector256.Create(0f, 0, 0, 0, 1, 1, 1, 1);

    // The corners' shares of the hash.
    private static readonly Vector256<uint> StepX = Vector256.Create(0u, 1, 0, 1, 0, 1, 0, 1) * 0x9E3779B1u;
    private static readonly Vector256<uint> StepY = Vector256.Create(0u, 0, 1, 1, 0, 0, 1, 1) * 0x85EBCA77u;
    private static readonly Vector256<uint> StepZ = Vector256.Create(0u, 0, 0, 0, 1, 1, 1, 1) * 0xC2B2AE3Du;

    private readonly double _radius;
    private readonly uint _seed;

    public RegolithField(double bodyRadius, uint seed) {

        _radius = bodyRadius;
        _seed = seed;

    }

    public uint Seed => _seed;

    // Furthest all octaves together can move the ground.
    public static double Deepest => 2 * Largest * (0.4 + 12 * HighlandRoll);

    public static double Tallest => 2 * Largest * (0.08 + 12 * HighlandRoll);

    public static double Radius(int octave) => Largest / (1 << octave);

    // Craters fade in as samples come close enough to draw them.
    public static double Carried(int octave, double resolution) => Noise.SmoothStep(1.5, 4, Radius(octave) / resolution);

    // How much more the ground rolls where the measured heights rise by steepness a metre: slumped walls and hummocks rather than a mantled plain.
    public static double Ruggedness(double steepness) => 1 + 2 * Noise.SmoothStep(0.06, 0.4, steepness);

    // One octave's relief at a point on the reference sphere, whose direction is up.
    public void Apply(double3 point, float3 up, int octave, float mare, float rugged, float strength, ref RegolithRelief relief) {

        var radius = Largest / (1 << octave);
        var cell = radius * 4;
        var qx = point.X / cell - 0.5;
        var qy = point.Y / cell - 0.5;
        var qz = point.Z / cell - 0.5;
        var bx = Math.Floor(qx);
        var by = Math.Floor(qy);
        var bz = Math.Floor(qz);

        // From each corner cell's middle to the point, in cells.
        var fx = (float)(qx - bx);
        var fy = (float)(qy - by);
        var fz = (float)(qz - bz);

        var hash = Hash((int)bx, (int)by, (int)bz, octave);
        var second = Mix(hash * 0x9E3779B9u + Vector256.Create(0x7F4A7C15u));

        var tenth = Vector256.Create(1f / 1023);
        var half = Vector256.Create(0.5f);
        var quarter = Vector256.Create(0.25f);
        var one = Vector256<float>.One;

        // Craters reach half a cell at most, so the eight nearest cells hold every one that touches the point.
        var dx = Vector256.Create(fx) - CornerX + half - Bits(hash, 0, 1023) * tenth;
        var dy = Vector256.Create(fy) - CornerY + half - Bits(hash, 10, 1023) * tenth;
        var dz = Vector256.Create(fz) - CornerZ + half - Bits(hash, 20, 1023) * tenth;

        var rise = dx * up.X + dy * up.Y + dz * up.Z;
        var across = Vector256.Max(dx * dx + dy * dy + dz * dz - rise * rise, Vector256<float>.Zero);

        // Only centres near the surface count, which half of them are.
        var off = Vector256.Abs(across * (float)(cell / (2 * _radius)) - rise);
        var near = one - Smooth((off - Vector256.Create(0.18f)) * (1 / 0.07f));

        var size = quarter * (half + half * Bits(second, 0, 1023) * tenth);
        var x2 = across / (size * size);
        var density = Highland[octave] + (Mare[octave] - Highland[octave]) * mare;
        var presence = near * Smooth((Vector256.Create(1.08f * density) - Bits(second, 21, 2047) * (1f / 2047)) * (1 / 0.08f));
        var hit = Vector256.LessThan(x2, Vector256.Create(4f)) & Vector256.GreaterThan(presence, Vector256<float>.Zero);
        var height = 0f;

        if (hit != Vector256<float>.Zero) {

            var fresh = Bits(second, 10, 2047) * (1f / 2047);

            // Impacts keep softening old craters, so fresh ones are rare at every size.
            var state = fresh * fresh * fresh * Crisp[octave];
            var depth = size * (Vector256.Create(0.045f) + state * 0.335f);
            var rim = size * (Vector256.Create(0.008f) + state * 0.07f);
            var x = Vector256.Sqrt(x2);

            // A bowl, round shouldered when old, and a rim that thins to nothing at two radii.
            var soft = x2 * (one + one - x2);
            var bowl = (depth + rim) * (soft + (x2 - soft) * state) - depth;
            var outside = Vector256.Max(one + one - x, Vector256<float>.Zero);
            var profile = Vector256.ConditionalSelect(Vector256.LessThan(x2, one), bowl, rim * outside * outside * outside);

            height = Vector256.Sum(Vector256.ConditionalSelect(hit, profile * presence, Vector256<float>.Zero));

            var halo = Smooth((fresh - Vector256.Create(0.92f)) * (1 / 0.08f)) * presence * Vector256.Max(one - x * half, Vector256<float>.Zero);

            relief.Ejecta = Math.Max(relief.Ejecta, strength * Largest8(Vector256.ConditionalSelect(hit, halo, Vector256<float>.Zero)));

        }

        // The ground between them rolls with a value of each cell's own.
        var wx = Fade(fx);
        var wy = Fade(fy);
        var wz = Fade(fz);
        var sx = CornerX * wx + (one - CornerX) * (1 - wx);
        var sy = CornerY * wy + (one - CornerY) * (1 - wy);
        var sz = CornerZ * wz + (one - CornerZ) * (1 - wz);
        var value = Bits(hash ^ second, 22, 1023) * (2 * tenth) - one;

        height += Rolling[octave] * rugged * (HighlandRoll + (MareRoll - HighlandRoll) * mare) * Vector256.Sum(sx * sy * sz * value);
        relief.Height += height * cell * strength;

    }

    private Vector256<uint> Hash(int x, int y, int z, int octave) {

        var h = Vector256.Create((uint)x * 0x9E3779B1u) + StepX;

        h ^= Vector256.Create((uint)y * 0x85EBCA77u) + StepY;
        h ^= Vector256.Create((uint)z * 0xC2B2AE3Du) + StepZ;
        h ^= Vector256.Create(unchecked((uint)octave * 0x27D4EB2Fu + _seed));

        return Mix(h);

    }

    private static Vector256<uint> Mix(Vector256<uint> h) {

        h ^= h >>> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >>> 12;
        h *= 0x297A2D39u;

        return h ^ (h >>> 15);

    }

    private static Vector256<float> Bits(Vector256<uint> h, int shift, uint mask) => Vector256.ConvertToSingle(((h >>> shift) & Vector256.Create(mask)).AsInt32());

    private static Vector256<float> Smooth(Vector256<float> t) {

        t = Vector256.Min(Vector256.Max(t, Vector256<float>.Zero), Vector256<float>.One);

        return t * t * (Vector256.Create(3f) - t * 2f);

    }

    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    private static float Largest8(Vector256<float> v) {

        var four = Vector128.Max(v.GetLower(), v.GetUpper());
        var two = Vector128.Max(four, Vector128.Shuffle(four, Vector128.Create(2, 3, 0, 1)));

        return Math.Max(two[0], two[1]);

    }

}
