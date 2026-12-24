using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Core.Tests;

public class AirPhysicsTests {

    [Theory]
    [InlineData(0, 6.11)]
    [InlineData(20, 23.4)]
    [InlineData(30, 42.4)]
    public void SaturationPressureFollowsTheTables(double celsius, double hectopascals) {

        Assert.Equal(hectopascals, AirPhysics.SaturationPressure(celsius), hectopascals * 0.01);

    }

    [Fact]
    public void SaturatedAirCondensesAtTheGround() {

        Assert.Equal(18, AirPhysics.DewPoint(18, 1), 1e-9);
        Assert.Equal(0, AirPhysics.CondensationLevel(18, 1), 1e-6);

    }

    [Fact]
    public void FairAfternoonCumulusStartsAboveAKilometre() {

        Assert.InRange(AirPhysics.CondensationLevel(27, 0.5), 1200, 1600);

    }

    [Fact]
    public void WetBulbMatchesStull() {

        Assert.Equal(13.7, AirPhysics.WetBulb(20, 0.5), 0.1);

    }

    [Fact]
    public void DryAirKeepsSnowFrozenWhereDampAirMeltsIt() {

        Assert.True(AirPhysics.SnowShare(-5, 0.9) > 0.99);
        Assert.True(AirPhysics.SnowShare(8, 0.9) < 0.01);
        Assert.True(AirPhysics.SnowShare(3, 0.4) > AirPhysics.SnowShare(3, 0.95));

    }

    [Fact]
    public void SnowHidesMoreThanRainOfTheSameWeight() {

        var rain = AirPhysics.Visibility(AirPhysics.RainExtinction(10));
        var snow = AirPhysics.Visibility(AirPhysics.SnowExtinction(10));

        Assert.InRange(rain, 1500, 5000);
        Assert.True(snow < rain / 5);

    }

    [Fact]
    public void CycloneWindPeaksAtTheEyewall() {

        const double Eyewall = 35_000;

        Assert.Equal(70, AirPhysics.CycloneWind(Eyewall, Eyewall, 70), 1e-9);
        Assert.True(AirPhysics.CycloneWind(Eyewall * 0.2, Eyewall, 70) < 10);
        Assert.InRange(AirPhysics.CycloneWind(Eyewall * 5, Eyewall, 70), 15, 50);

    }

}
