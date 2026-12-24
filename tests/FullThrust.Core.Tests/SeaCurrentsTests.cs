using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class SeaCurrentsTests {

    private const double Radius = 6.371e6;

    // One continent from the prime meridian to 60 degrees east, with a ragged shore and an island off it.
    private static readonly SeaCurrents Currents = new(direction => {

        var latitude = Math.Asin(direction.Y) * 180 / Math.PI;
        var longitude = Math.Atan2(-direction.Z, direction.X) * 180 / Math.PI;
        var shore = 2 * Math.Sin(latitude);

        return longitude > shore && longitude < 60 || longitude > -12 && longitude < -11;

    }, Radius);

    private static double At(double latitude, double longitude) => Currents.Anomaly(TerrainSites.Direction(latitude * Math.PI / 180, longitude * Math.PI / 180));

    [Fact]
    public void ColdWaterWellsUpWestOfLandAndWarmWaterRunsEastOfIt() {

        Assert.True(At(20, -4) < -4);
        Assert.True(At(20, 64) > 1.5);
        Assert.Equal(0, At(20, 170));
        Assert.Equal(0, At(0, -4));

    }

    // Wind over a step in the warmth of the sea lays a band of cloud along the whole of it.
    [Fact]
    public void TheSeaCoolsWithoutSteps() {

        for (var longitude = -28.0; longitude < -3; longitude += 0.25) {

            Assert.True(Math.Abs(At(20, longitude + 0.25) - At(20, longitude)) < 0.2);

        }

    }

}
