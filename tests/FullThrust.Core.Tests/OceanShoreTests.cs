using FullThrust.Core.Rendering;

namespace FullThrust.Core.Tests;

public class OceanShoreTests {

    private const int Side = 48;

    [Fact]
    public void OffshoreMeasuresMetresToTheNearestLand() {

        var sea = new float[Side * Side];
        var offshore = new float[Side * Side];

        // Land west of column 10, sea east of it.
        for (var y = 0; y < Side; y++) {

            for (var x = 0; x < Side; x++) {

                sea[y * Side + x] = x >= 10 ? 1 : 0;

            }

        }

        OceanShore.Offshore(sea, Side, 8, 1000, offshore);

        Assert.Equal(0f, offshore[20 * Side + 5]);
        Assert.Equal(4f, offshore[20 * Side + 10], 3);
        Assert.Equal(84f, offshore[20 * Side + 20], 3);

    }

    private static IEnumerable<float> Capped() {

        var sea = Enumerable.Repeat(1f, Side * Side).ToArray();
        var offshore = new float[Side * Side];

        sea[0] = 0;
        OceanShore.Offshore(sea, Side, 100, 1000, offshore);

        return offshore;

    }

    [Fact]
    public void OffshoreNeverPassesItsCap() {

        Assert.All(Capped(), d => Assert.InRange(d, 0f, 1000f));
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

}
