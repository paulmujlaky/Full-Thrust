using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Core.Tests;

public class StormWeatherModelTests {

    private const double Degree = Math.PI / 180;

    [Fact]
    public void SameSeedAndTimeProduceIdenticalSynopticAndConvectiveState() {

        var a = new StormWeatherModel(9);
        var b = new StormWeatherModel(9);

        a.Update(120_000);
        b.Update(120_000);

        for (var i = 0; i < StormWeatherModel.CycloneCount; i++) {

            Assert.Equal(a.Cyclones[i], b.Cyclones[i]);

        }

        for (var i = 0; i < StormWeatherModel.ConvectiveCount; i++) {

            Assert.Equal(a.ConvectiveCells[i], b.ConvectiveCells[i]);

        }

    }

    [Fact]
    public void DifferentSeedsProduceDistinctStormTracks() {

        var a = new StormWeatherModel(1);
        var b = new StormWeatherModel(2);

        a.Update(50_000);
        b.Update(50_000);

        Assert.NotEqual(a.Cyclones[0], b.Cyclones[0]);
        Assert.NotEqual(a.ConvectiveCells[0], b.ConvectiveCells[0]);

    }

    [Theory]
    [InlineData(15, -1)]
    [InlineData(-15, -1)]
    [InlineData(47, 1)]
    [InlineData(-47, 1)]
    public void PrevailingWindsMatchTradesAndWesterlies(double latitudeDeg, int expectedEastSign) {

        var wind = StormWeatherModel.PrevailingWind(latitudeDeg * Degree);

        Assert.Equal(expectedEastSign, Math.Sign(wind.X));

    }

    [Fact]
    public void UpperShearBlowsStronglyEastwardInMidLatitudes() {

        var midLat = StormWeatherModel.UpperShear(40 * Degree);

        Assert.True(midLat.X > 0.7);
        Assert.Equal(1.0, midLat.Length(), 3);

    }

    [Fact]
    public void ConvectiveCellsAlwaysHaveAnvilsWiderThanCores() {

        var model = new StormWeatherModel(17);

        model.Update(250_000);

        for (var i = 0; i < StormWeatherModel.ConvectiveCount; i++) {

            var cell = model.ConvectiveCells[i];

            Assert.True(cell.CoreRadius > 0);
            Assert.True(cell.AnvilRadius > cell.CoreRadius);
            Assert.InRange(cell.Intensity, 0, 1);
            Assert.InRange(cell.Maturity, 0, 1);

        }

    }

    [Fact]
    public void SettingsParseSupportsAliasesAndBiomeStormOverrides() {

        var supercell = WeatherSettings.Parse("supercell", "4", "12.5", "AridDesert", "SquallLine");

        Assert.Equal(WeatherPreset.Supercell, supercell.Preset);
        Assert.Equal(4, supercell.Seed);
        Assert.Equal(12.5, supercell.HoursOffset);
        Assert.Equal(WeatherBiome.AridDesert, supercell.ForcedBiome);
        Assert.Equal(StormArchetype.SquallLine, supercell.ForcedStorm);

        Assert.Equal(WeatherPreset.Auto, WeatherSettings.Parse("climate", null, null).Preset);
        Assert.Equal(WeatherPreset.Thunderstorm, WeatherSettings.Parse("storm", null, null).Preset);
        Assert.Equal(WeatherPreset.CoastalFog, WeatherSettings.Parse("fog", null, null).Preset);

    }

}
