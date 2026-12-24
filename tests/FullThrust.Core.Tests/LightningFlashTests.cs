using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Core.Tests;

public class LightningFlashTests {

    private static readonly double3 Cloud = new(0, 6_377_000, 0);
    private static readonly double3 Ground = new(1500, 6_371_000, 800);

    private static LightningFlash Strike(ulong seed = 7) => new(100, seed, Cloud, Ground, double3.UnitY, true);

    [Fact]
    public void SameSeedGrowsTheSameChannel() {

        Assert.Equal(Strike().Segments, Strike().Segments);
        Assert.NotEqual(Strike().Segments, Strike(8).Segments);

    }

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

    [Fact]
    public void LeaderReachesTheGroundBeforeTheStroke() {

        var flash = Strike();
        var peak = 0.0;
        var peakTime = 0.0;

        for (var t = flash.Time; t < flash.Time + flash.Duration; t += 0.001) {

            if (flash.Brightness(t) > peak) {

                peak = flash.Brightness(t);
                peakTime = t;

            }

        }

        Assert.True(peak > 0.9);
        Assert.Equal(1, flash.Leader(peakTime));
        Assert.Equal(0, flash.Brightness(flash.Time - 0.01));
        Assert.Equal(0, flash.Brightness(flash.Time + flash.Duration + 0.01));

    }

    [Fact]
    public void FlashesWithinCloudStayLevel() {

        var end = Cloud + new double3(12_000, 300, 0);
        var flash = new LightningFlash(0, 3, Cloud, end, double3.UnitY, false);

        Assert.All(flash.Segments, s => Assert.InRange(s.End.Y, Cloud.Y - 3000, Cloud.Y + 3300));

    }

}
