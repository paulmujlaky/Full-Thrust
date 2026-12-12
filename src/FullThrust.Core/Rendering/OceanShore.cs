namespace FullThrust.Core.Rendering;

// Shore geometry of a square bathymetry map around the camera, for the waves and surf drawn over it; texels are sea where their sea share passes one half.
public static class OceanShore {

    // Bed depth past which swell runs in from the open sea unhindered.
    public const double OpenDepth = 12;

    // Bed depth below which water counts as sheltered flats, whatever its share of sea.
    public const double ShelteredDepth = 4;

    private const float Straight = 1;
    private const float Diagonal = 1.41421356f;

    // Metres from each sea texel to the nearest land texel's edge, capped; zero on land. A two-pass chamfer transform, so a map costs two sweeps.
    public static void Offshore(ReadOnlySpan<float> sea, int side, double texel, double cap, Span<float> offshore) {

        var steps = new float[side * side];

        for (var i = 0; i < steps.Length; i++) {

            steps[i] = sea[i] >= 0.5f ? float.MaxValue : 0;

        }

        for (var y = 0; y < side; y++) {

            for (var x = 0; x < side; x++) {

                var i = y * side + x;
                var d = steps[i];

                if (d == 0) {

                    continue;

                }

                d = x > 0 ? Math.Min(d, steps[i - 1] + Straight) : d;
                d = y > 0 ? Math.Min(d, steps[i - side] + Straight) : d;
                d = x > 0 && y > 0 ? Math.Min(d, steps[i - side - 1] + Diagonal) : d;
                d = x + 1 < side && y > 0 ? Math.Min(d, steps[i - side + 1] + Diagonal) : d;

                steps[i] = d;

            }

        }

        for (var y = side - 1; y >= 0; y--) {

            for (var x = side - 1; x >= 0; x--) {

                var i = y * side + x;
                var d = steps[i];

                if (d == 0) {

                    continue;

                }

                d = x + 1 < side ? Math.Min(d, steps[i + 1] + Straight) : d;
                d = y + 1 < side ? Math.Min(d, steps[i + side] + Straight) : d;
                d = x + 1 < side && y + 1 < side ? Math.Min(d, steps[i + side + 1] + Diagonal) : d;
                d = x > 0 && y + 1 < side ? Math.Min(d, steps[i + side - 1] + Diagonal) : d;

                steps[i] = d;

            }

        }

        for (var i = 0; i < steps.Length; i++) {

            offshore[i] = steps[i] == 0 ? 0 : (float)Math.Min(Math.Max(steps[i] - 0.5, 0) * texel, cap);

        }

    }

    // How open each sea texel lies to the swell, 0 to 1: the deepest bed reachable within reach texels without crossing land, so a lagoon behind a barrier island stays calm however deep the sea beyond it.
    public static void Exposure(ReadOnlySpan<float> depth, ReadOnlySpan<float> sea, int side, int reach, Span<float> exposure) {

        var current = new float[side * side];
        var next = new float[side * side];

        for (var i = 0; i < current.Length; i++) {

            current[i] = sea[i] >= 0.5f ? depth[i] : 0;

        }

        for (var step = 0; step < reach; step++) {

            for (var y = 0; y < side; y++) {

                for (var x = 0; x < side; x++) {

                    var i = y * side + x;

                    if (sea[i] < 0.5f) {

                        next[i] = 0;

                        continue;

                    }

                    var d = current[i];

                    d = x > 0 ? Math.Max(d, current[i - 1]) : d;
                    d = x + 1 < side ? Math.Max(d, current[i + 1]) : d;
                    d = y > 0 ? Math.Max(d, current[i - side]) : d;
                    d = y + 1 < side ? Math.Max(d, current[i + side]) : d;

                    next[i] = d;

                }

            }

            (current, next) = (next, current);

        }

        for (var i = 0; i < current.Length; i++) {

            exposure[i] = sea[i] >= 0.5f ? (float)SmoothStep(ShelteredDepth, OpenDepth, current[i]) : 0;

        }

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
