using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Core.Tests;

public class SurfaceClimateTests {

    // Vulkan's cube faces: +X, -X, +Y, -Y, +Z, -Z.
    [Fact]
    public void FaceCentresPointAlongTheAxes() {

        double3[] axes = [double3.UnitX, -double3.UnitX, double3.UnitY, -double3.UnitY, double3.UnitZ, -double3.UnitZ];

        for (var face = 0; face < axes.Length; face++) {

            Assert.True((SurfaceClimate.Direction(face, 0, 0) - axes[face]).Length() < 1e-12);

        }

    }

    [Fact]
    public void EdgesOfNeighbouringFacesMeet() {

        // The right edge of +Z is the left edge of +X.
        for (var v = -1.0; v <= 1; v += 0.25) {

            Assert.True((SurfaceClimate.Direction(4, 1, v) - SurfaceClimate.Direction(0, -1, v)).Length() < 1e-12);

        }

    }

    [Fact]
    public void SettingsPickTheDay() {

        var settings = WeatherSettings.Parse("42", "7.5");

        Assert.Equal(42, settings.Seed);
        Assert.Equal(7.5, settings.HoursOffset);
        Assert.Equal(new WeatherSettings(), WeatherSettings.Parse(null, null));

    }

}
