using FullThrust.Core.Rendering;

namespace FullThrust.Core.Tests;

public class OceanShoreTests {

    private const int Side = 48;

    // Land west of column 10, sea east of it, heights falling evenly by drop per texel with the waterline at the given column.
    private static float[] Offshore(double waterline, float drop, out float[] sea) {

        sea = new float[Side * Side];

        var height = new float[Side * Side];
        var offshore = new float[Side * Side];

        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                sea[y * Side + x] = x >= 10 ? 1 : 0;
                height[y * Side + x] = (float)((waterline - x) * drop);

            }

        }

        OceanShore.Offshore(sea, height, Side, 8, 1000, offshore);

        return offshore;

    }

    [Fact]
    public void OffshoreMeasuresSignedMetresToTheWaterline() {

        var offshore = Offshore(9.5, 0.01f, out _);

        Assert.Equal(-36f, offshore[20 * Side + 5], 3);
        Assert.Equal(4f, offshore[20 * Side + 10], 3);
        Assert.Equal(84f, offshore[20 * Side + 20], 3);

    }

    [Fact]
    public void OffshorePlacesTheWaterlineBetweenTexelsByHeight() {

        // A coast a few millimetres high over the texels beside it, its waterline a fifth of the way from the last land texel.
        var offshore = Offshore(9.2, 0.004f, out _);

        Assert.Equal(-1.6f, offshore[20 * Side + 9], 3);
        Assert.Equal(6.4f, offshore[20 * Side + 10], 3);

    }

    private static IEnumerable<float> Capped() {

        var sea = Enumerable.Repeat(1f, Side * Side).ToArray();
        var height = Enumerable.Repeat(-5f, Side * Side).ToArray();
        var offshore = new float[Side * Side];

        sea[0] = 0;
        height[0] = 5;
        OceanShore.Offshore(sea, height, Side, 100, 1000, offshore);

        return offshore;

    }

    [Fact]
    public void OffshoreNeverPassesItsCap() {

        Assert.All(Capped(), d => Assert.InRange(d, -1000f, 1000f));
        Assert.Contains(1000f, Capped());

    }

    [Fact]
    public void LagoonBehindABarrierStaysSheltered() {

        var sea = new float[Side * Side];
        var depth = new float[Side * Side];
        var exposure = new float[Side * Side];

        // Open sea east of a land strip at columns 20-22, a two-metre lagoon west of it.
        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                var i = y * Side + x;
                var land = x is >= 20 and <= 22;

                sea[i] = land ? 0 : 1;
                depth[i] = land ? 0 : x < 20 ? 2 : 30;

            }

        }

        OceanShore.Exposure(depth, sea, Side, 16, exposure);

        Assert.Equal(0f, exposure[24 * Side + 10]);
        Assert.Equal(0f, exposure[24 * Side + 19]);
        Assert.Equal(1f, exposure[24 * Side + 23]);
        Assert.Equal(0f, exposure[24 * Side + 21]);

    }

    [Fact]
    public void ShallowsOpenToTheSeaFeelItsSwell() {

        var sea = Enumerable.Repeat(1f, Side * Side).ToArray();
        var depth = new float[Side * Side];
        var exposure = new float[Side * Side];

        // A shelf shoaling from 30 m in the east to a metre at the west edge.
        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                depth[y * Side + x] = 1 + 29f * x / (Side - 1);

            }

        }

        OceanShore.Exposure(depth, sea, Side, 16, exposure);

        Assert.Equal(1f, exposure[10 * Side + 40]);
        Assert.Equal(1f, exposure[10 * Side + 30]);
        Assert.True(exposure[10 * Side] > 0.5f);

    }

    [Fact]
    public void EnclosedWaterReadsShelteredWhileAnOpenCoastReadsOpen() {

        var sea = new float[Side * Side];
        var openness = new float[Side * Side];
        var open = new float[Side * Side];

        // Open sea east of column 30; west of it land holding a pond eight texels across.
        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                var pond = Math.Abs(x - 12) < 4 && Math.Abs(y - 24) < 4;

                sea[y * Side + x] = x >= 30 || pond ? 1 : 0;

            }

        }

        OceanShore.Openness(sea, Side, 10, 200, openness);
        OceanShore.Shelter(Side, 10, openness, Side, 10, open);

        Assert.Equal(0f, openness[24 * Side + 12]);
        Assert.Equal(0f, open[24 * Side + 12]);
        Assert.InRange(openness[24 * Side + 31], 0.4f, 0.7f);
        Assert.Equal(1f, open[24 * Side + 31]);

    }

    [Fact]
    public void OffshoreDistanceIsEuclideanAlongDiagonals() {

        var sea = Enumerable.Repeat(1f, Side * Side).ToArray();
        var height = Enumerable.Repeat(-1f, Side * Side).ToArray();
        var offshore = new float[Side * Side];

        // Single land texel at (24, 24); crossings lie 0.5 texels away along the four cardinal edges.
        sea[24 * Side + 24] = 0;
        height[24 * Side + 24] = 1;

        OceanShore.Offshore(sea, height, Side, 10, 1000, offshore);

        // At (34, 34), nearest crossing is (24.5, 24) or (24, 24.5): exact Euclidean distance sqrt(9.5^2 + 10^2) * 10 = 137.93 m (chamfer gave ~141.4 m).
        var expected = MathF.Sqrt(9.5f * 9.5f + 10f * 10f) * 10f;

        Assert.Equal(expected, offshore[34 * Side + 34], 1);

    }

}
