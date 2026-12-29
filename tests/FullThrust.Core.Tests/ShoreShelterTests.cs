using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class ShoreShelterTests {

    // An ocean east of a thin spit, a lagoon two kilometres wide behind it, land to the west.
    [Fact]
    public void LagoonsAreShutInAndBeachesLieOpen() {

        const int side = 300;
        const int spit = 150;
        const double reach = 78;

        var wet = Enumerable.Range(0, side * side).Select(i => i % side is > spit or > spit - 16 and < spit).ToArray();
        var open = ShoreShelter.Openness(wet, wet, side, reach);
        var row = side / 2 * side;

        Assert.InRange(open[row + spit + 1], 0.4f, 0.55f);
        Assert.InRange(open[row + spit + 100], 0.99f, 1.01f);

        for (var x = spit - 15; x < spit; x++) {

            Assert.InRange(open[row + x], 0, 0.15f);

        }

    }

}
