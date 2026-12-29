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
    public void WetBulbMatchesStull() {

        Assert.Equal(13.7, AirPhysics.WetBulb(20, 0.5), 0.1);

    }

    [Fact]
    public void CycloneWindPeaksAtTheEyewall() {

        const double Eyewall = 35_000;

        Assert.Equal(70, AirPhysics.CycloneWind(Eyewall, Eyewall, 70), 1e-9);
        Assert.True(AirPhysics.CycloneWind(Eyewall * 0.2, Eyewall, 70) < 10);
        Assert.InRange(AirPhysics.CycloneWind(Eyewall * 5, Eyewall, 70), 15, 50);

    }

}
