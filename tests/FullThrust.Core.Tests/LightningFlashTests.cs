using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Core.Tests;

public class LightningFlashTests {

    private static readonly double3 Cloud = new(0, 6_377_000, 0);
    private static readonly double3 Ground = new(1500, 6_371_000, 800);

    private static LightningFlash Strike(ulong seed = 7) => new(100, seed, Cloud, Ground, double3.UnitY, true);

    [Fact]
    public void ChannelRunsUnbrokenFromCloudToGround() {

        var trunk = Strike().Segments.Where(s => s.Fork == 0).ToArray();

        Assert.Equal(Cloud, trunk[0].Start);
        Assert.Equal(Ground, trunk[^1].End);

        for (var i = 1; i < trunk.Length; i++) {

            Assert.Equal(trunk[i - 1].End, trunk[i].Start);

        }

    }

    [Fact]
    public void FitsTheBuffersItIsDrawnFrom() {

        for (ulong seed = 0; seed < 50; seed++) {

            var flash = Strike(seed);

            Assert.True(flash.Segments.Length <= LightningFlash.MaxSegments);
            Assert.True(flash.Knots.Length <= LightningFlash.MaxKnots);

        }

    }

}
