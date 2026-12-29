using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Core.Tests;

public class SurfaceClimateTests {

    [Fact]
    public void EdgesOfNeighbouringFacesMeet() {

        // The right edge of +Z is the left edge of +X.
        for (var v = -1.0; v <= 1; v += 0.25) {

            Assert.True((SurfaceClimate.Direction(4, 1, v) - SurfaceClimate.Direction(0, -1, v)).Length() < 1e-12);

        }

    }

}
