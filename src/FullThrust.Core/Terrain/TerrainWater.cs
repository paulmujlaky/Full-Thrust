using System.Buffers;

namespace FullThrust.Core.Terrain;

// Seas and lakes from a smooth water share: flat surfaces, and shores eased down to meet them so the mesh never steps. Mirrored in terrain.frag.
public static class TerrainWater {

    // Depth well inside a lake's shore; the data holds only the lake's surface.
    public const double LakeDepth = 4;

    // Least depth per unit of share past the shoreline, so the shallows never read as dry.
    public const double ShelfDepth = 1.5;

    // Crest of the foredune that surf and wind pile up behind an open-sea beach.
    public const double DuneHeight = 2.5;

    // Metres above the sea below which water the cover calls a lake lies at the sea's own level.
    public const double SeaLevelLake = 2;

    // Metres above the sea below which lake water joined to the sea is part of it; the data's heights on a wet strand run a little above the true level.
    public const double SeaJoinHeight = 5;

    // Water the cover calls a lake but which lies at the sea's level, or joins the sea low enough, becomes sea: lagoons, tidal marsh and the wet strand behind a beach, which would otherwise stand apart from it as lakes.
    public static void JoinSea(Span<byte> cover, ReadOnlySpan<short> heights, int side, double heightScale) {

        var pending = ArrayPool<int>.Shared.Rent(cover.Length);
        var count = 0;

        for (var i = 0; i < cover.Length; i++) {

            if (cover[i] == (byte)TerrainCover.Water && heights[i] * heightScale < SeaLevelLake) {

                cover[i] = (byte)TerrainCover.Ocean;

            }

            if (cover[i] == (byte)TerrainCover.Ocean) {

                pending[count++] = i;

            }

        }

        while (count > 0) {

            var i = pending[--count];
            var x = i % side;

            if (x > 0) {

                Join(cover, heights, heightScale, i - 1, pending, ref count);

            }

            if (x < side - 1) {

                Join(cover, heights, heightScale, i + 1, pending, ref count);

            }

            Join(cover, heights, heightScale, i - side, pending, ref count);
            Join(cover, heights, heightScale, i + side, pending, ref count);

        }

        ArrayPool<int>.Shared.Return(pending);

    }

    private static void Join(Span<byte> cover, ReadOnlySpan<short> heights, double heightScale, int i, int[] pending, ref int count) {

        if (i < 0 || i >= cover.Length || cover[i] != (byte)TerrainCover.Water || heights[i] * heightScale >= SeaJoinHeight) {

            return;

        }

        cover[i] = (byte)TerrainCover.Ocean;
        pending[count++] = i;

    }

    // Quadratic B-spline weights of the texels at -1, 0 and +1 from the nearest centre, f in [-0.5, 0.5]: C1, and one texel alone still peaks above one half.
    public static void Quadratic(double f, Span<double> w) {

        w[0] = 0.5 * (0.5 - f) * (0.5 - f);
        w[1] = 0.75 - f * f;
        w[2] = 0.5 * (0.5 + f) * (0.5 + f);

    }

    // Water shares over the 3x3 cover texels nearest (tx, ty) in a side-wide grid with texel centres at whole numbers; a lake's level is the mean of its own texels' heights.
    public static void Filter(ReadOnlySpan<byte> cover, ReadOnlySpan<short> heights, int side, double tx, double ty, double heightScale, ref TerrainSample sample) {

        var cx = (int)Math.Round(tx);
        var cy = (int)Math.Round(ty);

        Span<double> wx = stackalloc double[3];
        Span<double> wy = stackalloc double[3];

        Quadratic(tx - cx, wx);
        Quadratic(ty - cy, wy);

        var sea = 0.0;
        var lake = 0.0;
        var lakeHeight = 0.0;

        for (var j = 0; j < 3; j++) {

            var row = (cy - 1 + j) * side + cx - 1;

            for (var i = 0; i < 3; i++) {

                var w = wx[i] * wy[j];
                var c = (TerrainCover)cover[row + i];

                if (c == TerrainCover.Ocean) {

                    sea += w;

                } else if (c == TerrainCover.Water) {

                    lake += w;
                    lakeHeight += w * heights[row + i];

                }

            }

        }

        var water = sea + lake;

        sample.Ocean = (float)sea;
        sample.Water = (float)water;
        sample.WaterLevel = water > 0 ? lakeHeight * heightScale / water : 0;

    }

    // Moves Height to the water's bed past the shoreline and eases land within the water's reach down to its level.
    public static void Shape(ref TerrainSample sample) {

        if (sample.Water <= 0) {

            return;

        }

        var level = sample.WaterLevel;
        var relative = sample.Height - level;
        var t = Math.Clamp(2.0 * (sample.Water - 0.5), -1, 1);

        if (t >= 0) {

            var ease = Smoother(t);
            var sea = Math.Clamp(sample.Ocean / sample.Water, 0, 1);
            var depth = Math.Max(double.Lerp(LakeDepth * ease, Math.Max(-relative, 0) * ease, sea), ShelfDepth * t);

            sample.Height = level - depth;

            return;

        }

        var inland = -t;

        // Above the water near its shore, and down to the data again beyond the share's reach.
        sample.Height = level + Smoother(inland) * Math.Max(relative, 0) + SmoothStep(0.8, 1, inland) * Math.Min(relative, 0) + Dune(inland, sample.Ocean / sample.Water);

    }

    // A ridge behind the beach of an open-sea shore, inland from the waterline by about a third of the water's reach.
    public static double Dune(double inland, double sea) => DuneHeight * Math.Clamp(sea, 0, 1) * SmoothStep(0.12, 0.38, inland) * (1 - SmoothStep(0.5, 0.9, inland));

    // Smootherstep: zero slope and curvature at both ends, so shores show no crease in the lighting.
    private static double Smoother(double t) => t * t * t * (t * (t * 6 - 15) + 10);

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
