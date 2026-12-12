using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class TerrainWaterTests {

    private const int Side = 32;

    // A coast rising one texel in three: on the texel grid it is a staircase, the case that showed as sawtooth shores.
    private static double Coast(double x) => x / 3 + 8;

    // Water below the coast line.
    private static (byte[] Cover, short[] Heights) Staircase(TerrainCover water, short level) {

        var cover = new byte[Side * Side];
        var heights = new short[Side * Side];

        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                var wet = y < Coast(x);

                cover[y * Side + x] = (byte)(wet ? water : TerrainCover.Grass);
                heights[y * Side + x] = wet ? level : (short)(level + 3 + (x * 7 + y * 13) % 5);

            }

        }

        return (cover, heights);

    }

    private static TerrainSample Filtered(byte[] cover, short[] heights, double tx, double ty) {

        var sample = new TerrainSample();

        TerrainWater.Filter(cover, heights, Side, tx, ty, 1, ref sample);

        return sample;

    }

    // How far above the ideal coast line the water share crosses one half, up the column at x.
    private static double Shoreline(double x, Func<double, double, double> share) {

        var lo = -3.0;
        var hi = 3.0;

        for (var i = 0; i < 50; i++) {

            var mid = (lo + hi) * 0.5;

            if (share(x, Coast(x) + mid) >= 0.5) {

                lo = mid;

            } else {

                hi = mid;

            }

        }

        return (lo + hi) * 0.5;

    }

    private static double Bilinear(byte[] cover, double x, double y) {

        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        var fx = x - ix;
        var fy = y - iy;
        var sum = 0.0;

        for (var k = 0; k < 4; k++) {

            var kx = k & 1;
            var ky = k >> 1;
            var w = (kx == 0 ? 1 - fx : fx) * (ky == 0 ? 1 - fy : fy);

            sum += cover[(iy + ky) * Side + ix + kx] == (byte)TerrainCover.Ocean ? w : 0;

        }

        return sum;

    }

    [Fact]
    public void StairSteppedCoastsHaveNoCorners() {

        const double Step = 0.02;

        var (cover, heights) = Staircase(TerrainCover.Ocean, 0);
        var filtered = new List<double>();
        var bilinear = new List<double>();

        for (var column = 10.0; column <= 22.0; column += Step) {

            filtered.Add(Shoreline(column, (x, y) => Filtered(cover, heights, x, y).Water));
            bilinear.Add(Shoreline(column, (x, y) => Bilinear(cover, x, y)));

        }

        // A sawtooth is a run of corners: the shoreline's direction jumps between neighbouring columns.
        static double Corner(List<double> line) {

            var worst = 0.0;

            for (var i = 2; i < line.Count; i++) {

                worst = Math.Max(worst, Math.Abs(line[i] - 2 * line[i - 1] + line[i - 2]) / Step);

            }

            return worst;

        }

        var smooth = Corner(filtered);
        var jagged = Corner(bilinear);

        Assert.True(smooth < 0.1, $"shoreline turns {smooth:F3} per column step against {jagged:F3}");
        Assert.True(smooth * 5 < jagged, $"filtered {smooth:F3} against bilinear {jagged:F3}");
        Assert.True(filtered.Max() - filtered.Min() < 0.6, "shoreline strays from the coast");

    }

    [Fact]
    public void LoneWaterTexelsSurvive() {

        var cover = new byte[Side * Side];
        var heights = new short[Side * Side];

        cover[10 * Side + 10] = (byte)TerrainCover.Water;

        Assert.True(Filtered(cover, heights, 10, 10).Water > 0.5);

    }

    [Fact]
    public void LakesAreFlatAtTheirOwnLevel() {

        const short Level = 312;

        var (cover, heights) = Staircase(TerrainCover.Water, Level);
        var random = new Random(4);

        for (var i = 0; i < 500; i++) {

            var x = 2 + random.NextDouble() * (Side - 5);
            var y = 2 + random.NextDouble() * (Side - 5);
            var sample = Filtered(cover, heights, x, y);

            // The data under a lake is noisy; the surface must not be.
            sample.Height = Level + random.NextDouble() * 6 - 3;

            TerrainWater.Shape(ref sample);

            if (sample.Water >= 0.5f) {

                Assert.Equal(Level, TerrainExtensions.Ground(sample), 6);

            }

        }

    }

    [Fact]
    public void ShoresMeetTheWaterWithoutAStep() {

        foreach (var level in new[] { 0.0, 140.0 }) {

            foreach (var relative in new[] { -4.0, -0.5, 0.0, 2.0, 25.0 }) {

                foreach (var ocean in new[] { 1.0, 0.0 }) {

                    var below = Ground(0.5 - 1e-6, ocean, level, level + relative);
                    var above = Ground(0.5 + 1e-6, ocean, level, level + relative);

                    Assert.Equal(level, below, 3);
                    Assert.Equal(level, above, 3);

                }

            }

        }

    }

    [Fact]
    public void LandNearWaterNeverDipsBelowIt() {

        for (var share = 0.0; share < 0.5; share += 0.01) {

            foreach (var relative in new[] { -30.0, -2.0, -0.1, 0.0, 0.3, 40.0 }) {

                var ground = Ground(share, 1, 0, relative);

                // Only past a fifth of its reach may land sink back to depressions the data holds.
                Assert.True(share < 0.1 || ground >= -1e-9, $"ground {ground:F3} m at share {share:F2}, data {relative} m");

            }

        }

    }

    [Fact]
    public void ShapedHeightsAreContinuousInTheShare() {

        foreach (var relative in new[] { -12.0, -1.0, 3.0, 60.0 }) {

            var previous = Ground(0, 1, 0, relative);

            for (var share = 0.001; share <= 1.0; share += 0.001) {

                var ground = Ground(share, 1, 0, relative);
                var bed = Bed(share, 1, 0, relative);

                Assert.True(Math.Abs(ground - previous) < 0.3, $"step of {ground - previous:F3} m at share {share:F3}");
                Assert.True(bed <= ground + 1e-9);

                previous = ground;

            }

        }

    }

    [Fact]
    public void LakesTheSeaTakesInBecomeSeaWhileInlandLakesStay() {

        var cover = new byte[Side * Side];
        var heights = new short[Side * Side];

        void Fill(int x0, int x1, int y0, int y1, TerrainCover kind, short height) {

            for (var y = y0; y < y1; y++) {

                for (var x = x0; x < x1; x++) {

                    cover[y * Side + x] = (byte)kind;
                    heights[y * Side + x] = height;

                }

            }

        }

        Fill(0, Side, 0, Side, TerrainCover.Grass, 10);
        Fill(0, 8, 0, Side, TerrainCover.Ocean, 0);

        // A wet strand touching the sea a little above it, a lagoon apart from it at its level, an inland pond, and a lake on the sea's edge well above it.
        Fill(8, 10, 0, 12, TerrainCover.Water, 3);
        Fill(16, 20, 4, 8, TerrainCover.Water, 1);
        Fill(24, 28, 4, 8, TerrainCover.Water, 3);
        Fill(8, 12, 20, 24, TerrainCover.Water, 8);

        TerrainWater.JoinSea(cover, heights, Side, 1.0);

        Assert.Equal((byte)TerrainCover.Ocean, cover[5 * Side + 9]);
        Assert.Equal((byte)TerrainCover.Ocean, cover[5 * Side + 18]);
        Assert.Equal((byte)TerrainCover.Water, cover[5 * Side + 26]);
        Assert.Equal((byte)TerrainCover.Water, cover[22 * Side + 10]);
        Assert.Equal((byte)TerrainCover.Grass, cover[15 * Side + 15]);

    }

    private static double Ground(double share, double ocean, double level, double height) {

        var sample = new TerrainSample { Height = height, Water = (float)share, Ocean = (float)(share * ocean), WaterLevel = level };

        TerrainWater.Shape(ref sample);

        return TerrainExtensions.Ground(sample);

    }

    private static double Bed(double share, double ocean, double level, double height) {

        var sample = new TerrainSample { Height = height, Water = (float)share, Ocean = (float)(share * ocean), WaterLevel = level };

        TerrainWater.Shape(ref sample);

        return sample.Height;

    }

}
