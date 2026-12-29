using FullThrust.Core.Rendering;

namespace FullThrust.Core.Tests;

public class ExposureMeterTests {

    private static readonly ExposureMeter Meter = new();

    // Adds samples of one luminance, each with the given weight out of 64.
    private static void Add(uint[] weighted, uint[] counts, double luminance, uint samples, uint weight = 64) {

        var bin = ExposureMeter.Bin(luminance);

        weighted[bin] += samples * weight;
        counts[bin] += samples;

    }

    [Fact]
    public void EvenSceneMetersItsOwnLuminance() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 100, 1000);

        Assert.Equal(Math.Log2(100), Math.Log2(Meter.Meter(weighted, counts)), 0.2);

    }

    [Fact]
    public void SunsetMetersNearerTheGroundThanTheSky() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 2, 5000);
        Add(weighted, counts, 200, 4000, 22);
        Add(weighted, counts, 1e8, 20, 22);

        var level = Math.Log2(Meter.Meter(weighted, counts));

        Assert.InRange(level, Math.Log2(2), Math.Log2(30));

    }

    [Fact]
    public void SmallBrightSubjectInBlackSpaceMetersOnTheSubject() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 0, 99000);
        Add(weighted, counts, 3000, 1000);

        Assert.Equal(Math.Log2(3000), Math.Log2(Meter.Meter(weighted, counts)), 0.2);

    }

    [Fact]
    public void BlackFrameStaysFinite() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 0, 1000);

        var luminance = Meter.Meter(weighted, counts);

        Assert.True(double.IsFinite(luminance) && luminance > 0);
        Assert.True(double.IsNaN(Meter.Meter(new uint[ExposureMeter.Bins], new uint[ExposureMeter.Bins])));

    }

    [Fact]
    public void BrightSkyFillingTheFrameHoldsBackTheExposure() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 0.01, 3000);
        Add(weighted, counts, 5000, 7000, 1);

        var level = Math.Log2(Meter.Meter(weighted, counts));

        Assert.True(level >= Math.Log2(5000) - Meter.HighlightStops - 0.2);

    }

    [Fact]
    public void MoonlightRendersDarkerThanDaylightButNotBlack() {

        var day = 3000.0;
        var moonlit = 0.005;

        // Stops below the meter's grey each scene lands at.
        var dayUnder = Meter.TargetEv(day) - Math.Log2(day * 100 / ExposureMeter.MeterConstant);
        var nightUnder = Meter.TargetEv(moonlit) - Math.Log2(moonlit * 100 / ExposureMeter.MeterConstant);

        Assert.Equal(-Meter.DayStops, dayUnder, 6);
        Assert.InRange(nightUnder, 0.5, Meter.DimStops);

    }

    [Fact]
    public void WhiteSceneStaysBrighterThanGrey() {

        var steam = 2.4e4;
        var over = Math.Log2(steam * 100 / ExposureMeter.MeterConstant) - Meter.TargetEv(steam);

        Assert.Equal(1 + Meter.DayStops, over, 6);

    }

    [Fact]
    public void DistantPlanetInBlackSpaceDoesNotBlowOut() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        // 0.05 % of the frame sunlit (Earth seen past lunar distance).
        Add(weighted, counts, 0, 199900);
        Add(weighted, counts, 10000, 100);

        Assert.Equal(Math.Log2(10000), Math.Log2(Meter.Meter(weighted, counts)), 0.25);

    }

    [Fact]
    public void FaintHazeDoesNotBlowOutAShipAndItsPlume() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 0.01, 98000);
        Add(weighted, counts, 10000, 2000);

        Assert.True(Math.Log2(Meter.Meter(weighted, counts)) >= Math.Log2(10000) - Meter.HighlightStops - 0.4);

    }

    [Fact]
    public void MoonsDiscDoesNotDarkenAMoonlitNight() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 0.02, 1000000);
        Add(weighted, counts, 3000, 34);

        Assert.Equal(Math.Log2(0.02), Math.Log2(Meter.Meter(weighted, counts)), 0.4);

    }

    [Fact]
    public void CrescentPlanetHoldsBackExposureForSunlitLimb() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 0, 95000);
        Add(weighted, counts, 0.01, 4500);
        Add(weighted, counts, 12000, 500);

        var level = Math.Log2(Meter.Meter(weighted, counts));

        Assert.True(level >= Math.Log2(12000) - Meter.HighlightStops - 0.2);

    }

    [Fact]
    public void DaylightDoesNotLiftCloudsOverTheirAllowance() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 1500, 700);
        Add(weighted, counts, 25000, 300);

        var luminance = Meter.Meter(weighted, counts);
        var grey = Math.Log2(luminance * 100 / ExposureMeter.MeterConstant) - Meter.TargetEv(luminance);

        Assert.InRange(Math.Log2(25000 / luminance) + grey, 0, Meter.HighlightStops + 0.2);

    }

    [Fact]
    public void SeaFromSpaceStaysDarkAndNightAsItWas() {

        var space = new ExposureMeter { Aloft = 1 };

        Assert.Equal(15, space.TargetEv(1500), 6);
        Assert.Equal(Meter.TargetEv(0.01), space.TargetEv(0.01), 6);

    }

}
