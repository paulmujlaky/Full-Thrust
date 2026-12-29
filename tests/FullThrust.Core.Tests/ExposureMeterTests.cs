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
    public void FaintHazeDoesNotBlowOutAShipAndItsPlume() {

        var weighted = new uint[ExposureMeter.Bins];
        var counts = new uint[ExposureMeter.Bins];

        Add(weighted, counts, 0.01, 98000);
        Add(weighted, counts, 10000, 2000);

        Assert.True(Math.Log2(Meter.Meter(weighted, counts)) >= Math.Log2(10000) - Meter.HighlightStops - 0.4);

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

}
