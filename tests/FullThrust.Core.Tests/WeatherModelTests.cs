using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Core.Tests;

public class WeatherModelTests {

    private const double Degree = Math.PI / 180;

    [Fact]
    public void SameSeedAndTimeGiveTheSameWeather() {

        var first = new WeatherModel(7);
        var second = new WeatherModel(7);

        first.Update(123_456);
        second.Update(123_456);

        Assert.Equal(first.Cyclones.ToArray(), second.Cyclones.ToArray());
        Assert.Equal(first.Wind(0.7, 1.2), second.Wind(0.7, 1.2));

    }

    [Fact]
    public void DifferentSeedsGiveDifferentWeather() {

        var first = new WeatherModel(1);
        var second = new WeatherModel(2);

        first.Update(0);
        second.Update(0);

        Assert.NotEqual(first.Cyclones.ToArray(), second.Cyclones.ToArray());

    }

    [Theory]
    [InlineData(15, -1)]
    [InlineData(-15, -1)]
    [InlineData(47, 1)]
    [InlineData(-47, 1)]
    public void PrevailingFlowHasTradesAndWesterlies(double latitude, int eastSign) {

        var wind = WeatherModel.Prevailing(latitude * Degree);

        Assert.Equal(eastSign, Math.Sign(wind.X));
        Assert.True(Math.Abs(wind.X) > 3);

    }

    [Fact]
    public void LowsAlwaysExistAndStayInTheirBands() {

        var model = new WeatherModel(3);

        for (var day = 0; day < 30; day++) {

            model.Update(day * 86_400.0);

            var active = 0;

            for (var i = 0; i < WeatherModel.Count; i++) {

                var cyclone = model.Cyclones[i];

                Assert.InRange(cyclone.Strength, 0, 1);
                Assert.InRange(Math.Abs(cyclone.Latitude), 0, 80 * Degree);

                if (!cyclone.Tropical && cyclone.Strength > 0.3) {

                    active++;
                    Assert.InRange(Math.Abs(cyclone.Latitude), 30 * Degree, 80 * Degree);

                }

            }

            Assert.True(active >= 6, $"day {day}: {active} active lows");

        }

    }

    [Fact]
    public void MidLatitudeLowsTravelEast() {

        var model = new WeatherModel(5);

        model.Update(10 * 86_400.0);

        var before = model.Cyclones.ToArray();

        model.Update(10 * 86_400.0 + 6 * 3600.0);

        var after = model.Cyclones.ToArray();
        var eastward = 0;
        var compared = 0;

        for (var i = 0; i < WeatherModel.Extratropical; i++) {

            if (after[i].Age < before[i].Age) {

                continue;

            }

            var step = Math.IEEERemainder(after[i].Longitude - before[i].Longitude, 2 * Math.PI);

            compared++;
            eastward += step > 0 ? 1 : 0;

        }

        Assert.True(compared > 10);
        Assert.Equal(compared, eastward);

    }

    [Fact]
    public void LowsTurnAnticlockwiseInTheNorthAndClockwiseInTheSouth() {

        var model = new WeatherModel(11);

        model.Update(4 * 86_400.0);

        foreach (var cyclone in model.Cyclones) {

            if (cyclone.Strength < 0.5) {

                continue;

            }

            // Half a radius east of the centre, the circulation blows north round a northern low and south round a southern one.
            var probe = cyclone.Longitude + cyclone.Radius * 0.5 / Math.Cos(cyclone.Latitude);
            var swirl = model.Wind(cyclone.Latitude, probe) - WeatherModel.Prevailing(cyclone.Latitude);

            Assert.Equal(Math.Sign(cyclone.Latitude), Math.Sign(swirl.Y));

        }

    }

    [Fact]
    public void LowsAtAnyTimeMatchTheClock() {

        var model = new WeatherModel(7);
        var ahead = new WeatherModel(7);

        model.Update(5000);
        ahead.Update(-90000);

        for (var i = 0; i < WeatherModel.Count; i++) {

            Assert.Equal(model.Cyclones[i], ahead.At(i, 5000));

        }

    }

    [Fact]
    public void SettingsParsePresetSeedAndHours() {

        var settings = WeatherSettings.Parse("storm", "3", "30.5");

        Assert.Equal(WeatherPreset.Storm, settings.Preset);
        Assert.Equal(3, settings.Seed);
        Assert.Equal(30.5, settings.HoursOffset);
        Assert.Equal(WeatherPreset.Climate, WeatherSettings.Parse(null, null, null).Preset);

    }

}
