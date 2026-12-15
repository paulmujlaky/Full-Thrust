namespace FullThrust.Core.Rendering;

// Shore geometry of a square bathymetry map around the camera, for the waves and surf drawn over it; texels are sea where their sea share passes one half.
public static class OceanShore {

    // Bed depth past which swell runs in from the open sea unhindered.
    public const double OpenDepth = 12;

    // Bed depth below which water counts as sheltered flats, whatever its share of sea.
    public const double ShelteredDepth = 4;

    // Least magnitude a texel's height is pushed to, so its sign agrees with its sea share.
    private const float LevelEpsilon = 1e-5f;

    // Exact sub-texel Euclidean vector distance transform: eliminates octagonal chamfer corners so refracted shore waves bend smoothly around curved bays and headlands.
    public static void Offshore(ReadOnlySpan<float> sea, ReadOnlySpan<float> height, int side, double texel, double cap, Span<float> offshore) {

        var count = side * side;
        var nearestX = new float[count];
        var nearestY = new float[count];
        var distSq = new float[count];

        for (var i = 0; i < count; i++) {

            nearestX[i] = float.NaN;
            nearestY[i] = float.NaN;
            distSq[i] = float.MaxValue;

        }

        for (var y = 0; y < side; y++) {

            for (var x = 0; x < side; x++) {

                var i = y * side + x;

                if (x + 1 < side) {

                    Cross(sea, height, i, i + 1, x, y, x + 1, y, nearestX, nearestY, distSq);

                }

                if (y + 1 < side) {

                    Cross(sea, height, i, i + side, x, y, x, y + 1, nearestX, nearestY, distSq);

                }

            }

        }

        SweepEuclidean(nearestX, nearestY, distSq, side);

        for (var i = 0; i < count; i++) {

            var dist = distSq[i] < float.MaxValue ? MathF.Sqrt(distSq[i]) : float.MaxValue;
            var metres = (float)Math.Min(dist * texel, cap);

            offshore[i] = sea[i] >= 0.5f ? metres : -metres;

        }

    }

    private static void Cross(ReadOnlySpan<float> sea, ReadOnlySpan<float> height, int a, int b, int ax, int ay, int bx, int by, float[] nearestX, float[] nearestY, float[] distSq) {

        var wetA = sea[a] >= 0.5f;
        var wetB = sea[b] >= 0.5f;

        if (wetA == wetB) {

            return;

        }

        var levelA = Level(height[a], wetA);
        var levelB = Level(height[b], wetB);
        var share = levelA / (levelA - levelB);
        var cx = ax + (bx - ax) * share;
        var cy = ay + (by - ay) * share;

        TryUpdate(a, ax, ay, cx, cy, nearestX, nearestY, distSq);
        TryUpdate(b, bx, by, cx, cy, nearestX, nearestY, distSq);

    }

    private static float Level(float height, bool wet) => wet ? Math.Min(height, -LevelEpsilon) : Math.Max(height, LevelEpsilon);

    private static void TryUpdate(int i, int x, int y, float cx, float cy, float[] nearestX, float[] nearestY, float[] distSq) {

        if (float.IsNaN(cx)) {

            return;

        }

        var dx = x - cx;
        var dy = y - cy;
        var d2 = dx * dx + dy * dy;

        if (d2 < distSq[i]) {

            distSq[i] = d2;
            nearestX[i] = cx;
            nearestY[i] = cy;

        }

    }

    private static void SweepEuclidean(float[] nearestX, float[] nearestY, float[] distSq, int side) {

        for (var y = 0; y < side; y++) {

            for (var x = 0; x < side; x++) {

                var i = y * side + x;

                if (x > 0) {

                    TryUpdate(i, x, y, nearestX[i - 1], nearestY[i - 1], nearestX, nearestY, distSq);

                }

                if (y > 0) {

                    TryUpdate(i, x, y, nearestX[i - side], nearestY[i - side], nearestX, nearestY, distSq);

                    if (x > 0) {

                        TryUpdate(i, x, y, nearestX[i - side - 1], nearestY[i - side - 1], nearestX, nearestY, distSq);

                    }

                    if (x + 1 < side) {

                        TryUpdate(i, x, y, nearestX[i - side + 1], nearestY[i - side + 1], nearestX, nearestY, distSq);

                    }

                }

            }

            // Reverse horizontal pass within the row catches horizontal propagation in one sweep.
            for (var x = side - 2; x >= 0; x--) {

                var i = y * side + x;

                TryUpdate(i, x, y, nearestX[i + 1], nearestY[i + 1], nearestX, nearestY, distSq);

            }

        }

        for (var y = side - 1; y >= 0; y--) {

            for (var x = side - 1; x >= 0; x--) {

                var i = y * side + x;

                if (x + 1 < side) {

                    TryUpdate(i, x, y, nearestX[i + 1], nearestY[i + 1], nearestX, nearestY, distSq);

                }

                if (y + 1 < side) {

                    TryUpdate(i, x, y, nearestX[i + side], nearestY[i + side], nearestX, nearestY, distSq);

                    if (x + 1 < side) {

                        TryUpdate(i, x, y, nearestX[i + side + 1], nearestY[i + side + 1], nearestX, nearestY, distSq);

                    }

                    if (x > 0) {

                        TryUpdate(i, x, y, nearestX[i + side - 1], nearestY[i + side - 1], nearestX, nearestY, distSq);

                    }

                }

            }

            for (var x = 1; x < side; x++) {

                var i = y * side + x;

                TryUpdate(i, x, y, nearestX[i - 1], nearestY[i - 1], nearestX, nearestY, distSq);

            }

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

    // Directions each sea texel looks along for open water, turned by a different offset at every texel so the gaps between them blur out rather than fan into stripes.
    private const int Bearings = 32;

    // Openness below which a sea has no fetch for swell, and above which an open coast has it all: a straight beach sees half its horizon.
    private const double ClosedOpenness = 0.12;
    private const double OpenOpenness = 0.3;

    // Texels inland that take the value of the water beside them.
    private const int ShoreSpread = 3;

    // Texels either side that each water texel's openness is averaged over.
    private const int BlurRadius = 3;

    // Share of bearings from each sea texel along which water runs reach metres without meeting land; rays leaving the map count as open.
    public static void Openness(ReadOnlySpan<float> sea, int side, double texel, double reach, Span<float> openness) {

        var mask = sea.ToArray();
        var result = new float[side * side];
        var steps = Math.Max((int)Math.Ceiling(reach / texel), 1);

        Parallel.For(0, side, y => {

            for (var x = 0; x < side; x++) {

                var i = y * side + x;

                if (mask[i] < 0.5f) {

                    continue;

                }

                var open = 0;

                for (var b = 0; b < Bearings; b++) {

                    var angle = Math.Tau * (b + Jitter(x, y)) / Bearings;
                    var dx = Math.Cos(angle);
                    var dy = Math.Sin(angle);
                    var blocked = false;

                    for (var s = 1; s <= steps; s++) {

                        var mx = (int)Math.Floor(x + 0.5 + dx * s);
                        var my = (int)Math.Floor(y + 0.5 + dy * s);

                        if (mx < 0 || my < 0 || mx >= side || my >= side) {

                            break;

                        }

                        if (mask[my * side + mx] < 0.5f) {

                            blocked = true;

                            break;

                        }

                    }

                    open += blocked ? 0 : 1;

                }

                result[i] = (float)open / Bearings;

            }

        });

        BlurWater(result, mask, side).CopyTo(openness);
        SpreadOntoLand(openness, mask, side);

    }

    // Land takes its neighbouring water's value, so a shoreline sampled between texels reads its own sea rather than the land behind.
    public static void SpreadOntoLand(Span<float> values, ReadOnlySpan<float> sea, int side) {

        var result = values.ToArray();

        for (var pass = 0; pass < ShoreSpread; pass++) {

            var spread = (float[])result.Clone();

            for (var y = 0; y < side; y++) {

                for (var x = 0; x < side; x++) {

                    var i = y * side + x;

                    if (sea[i] >= 0.5f) {

                        continue;

                    }

                    for (var oy = Math.Max(y - 1, 0); oy <= Math.Min(y + 1, side - 1); oy++) {

                        for (var ox = Math.Max(x - 1, 0); ox <= Math.Min(x + 1, side - 1); ox++) {

                            spread[i] = Math.Max(spread[i], result[oy * side + ox]);

                        }

                    }

                }

            }

            result = spread;

        }

        result.CopyTo(values);

    }

    // A coarser grid sharing a map's centre, read bilinearly at each of the map's texels.
    public static void Resample(int side, double texel, ReadOnlySpan<float> grid, int gridSide, double gridTexel, Span<float> result) {

        for (var y = 0; y < side; y++) {

            for (var x = 0; x < side; x++) {

                var u = (x + 0.5 - side * 0.5) * texel / gridTexel + gridSide * 0.5 - 0.5;
                var v = (y + 0.5 - side * 0.5) * texel / gridTexel + gridSide * 0.5 - 0.5;

                result[y * side + x] = (float)Bilinear(grid, gridSide, u, v);

            }

        }

    }

    // How open each texel of a map lies to the swell, 0 for enclosed water such as a lagoon or pond however deep, 1 for an open coast; from an openness grid sharing its centre.
    public static void Shelter(int side, double texel, ReadOnlySpan<float> openness, int opennessSide, double opennessTexel, Span<float> open) {

        Resample(side, texel, openness, opennessSide, opennessTexel, open);

        for (var i = 0; i < side * side; i++) {

            open[i] = (float)SmoothStep(ClosedOpenness, OpenOpenness, open[i]);

        }

    }

    // A fraction of a bearing's turn, fixed per texel.
    private static double Jitter(int x, int y) {

        var h = (uint)(x * 73856093) ^ (uint)(y * 19349663);

        h ^= h >> 13;
        h *= 0x5bd1e995;
        h ^= h >> 15;

        return (h & 0xffff) / 65536.0;

    }


    // Averages each water texel with the water around it, so neighbours' different bearings settle into one smooth openness; land neither gives nor takes.
    private static float[] BlurWater(float[] values, float[] mask, int side) {

        var across = new float[values.Length];
        var result = new float[values.Length];

        for (var pass = 0; pass < 2; pass++) {

            var source = pass == 0 ? values : across;
            var target = pass == 0 ? across : result;

            for (var y = 0; y < side; y++) {

                for (var x = 0; x < side; x++) {

                    var i = y * side + x;

                    if (mask[i] < 0.5f) {

                        continue;

                    }

                    var sum = 0f;
                    var count = 0;

                    for (var o = -BlurRadius; o <= BlurRadius; o++) {

                        var sx = pass == 0 ? x + o : x;
                        var sy = pass == 0 ? y : y + o;

                        if (sx < 0 || sy < 0 || sx >= side || sy >= side || mask[sy * side + sx] < 0.5f) {

                            continue;

                        }

                        sum += source[sy * side + sx];
                        count++;

                    }

                    target[i] = sum / count;

                }

            }

        }

        return result;

    }

    private static double Bilinear(ReadOnlySpan<float> grid, int side, double u, double v) {

        var x0 = Math.Clamp((int)Math.Floor(u), 0, side - 1);
        var y0 = Math.Clamp((int)Math.Floor(v), 0, side - 1);
        var x1 = Math.Min(x0 + 1, side - 1);
        var y1 = Math.Min(y0 + 1, side - 1);
        var fx = Math.Clamp(u - x0, 0, 1);
        var fy = Math.Clamp(v - y0, 0, 1);
        var top = grid[y0 * side + x0] * (1 - fx) + grid[y0 * side + x1] * fx;
        var bottom = grid[y1 * side + x0] * (1 - fx) + grid[y1 * side + x1] * fx;

        return top * (1 - fy) + bottom * fy;

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
