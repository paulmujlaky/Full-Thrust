using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class CloudFloorMapTests {

    private const int Width = 256;
    private const int Height = 128;

    // A high plateau from the meridian to 60 degrees east, between 40 degrees north and south, in open ocean.
    private static float[] Map() {

        var heights = CubeGrid.Build(64, d => {

            var latitude = Math.Asin(Math.Clamp(d.Y, -1, 1)) * 180 / Math.PI;
            var longitude = Math.Atan2(-d.Z, d.X) * 180 / Math.PI;

            return Math.Abs(latitude) < 40 && longitude > 0 && longitude < 60 ? 1500 : -3000;

        });

        var relief = CubeGrid.Build(64, _ => 0);
        var landmass = new Landmass(64, [heights.Texels, relief.Texels]);

        return CloudFloorMap.Build(landmass, null, 6.371e6, Width, Height, 0);

    }

    private static float At(float[] map, double latitude, double longitude, int channel) {

        var y = Math.Clamp((int)((0.5 - latitude / 180) * Height), 0, Height - 1);
        var x = Math.Clamp((int)((longitude / 360 + 0.5) * Width), 0, Width - 1);

        return map[(y * Width + x) * CloudFloorMap.Channels + channel];

    }

    [Fact]
    public void BaseRisesOverHighGroundAndStaysAtSeaLevelOffshore() {

        var map = Map();

        Assert.InRange(At(map, 0, 30, 0), 1500, CloudFloorMap.MaxLift);
        Assert.Equal(1, At(map, 0, 30, 1), 0.01);
        Assert.Equal(0, At(map, 0, -150, 0), 0.01);
        Assert.Equal(0, At(map, 0, -150, 1), 0.01);

    }

    [Fact]
    public void DeckLiesOnTheSubtropicalSeaWestOfTheContinentOnly() {

        var map = Map();

        Assert.True(At(map, 20, -10, 3) > 0.5f, $"west of the coast: {At(map, 20, -10, 3):F2}");
        Assert.True(At(map, 20, 75, 3) < 0.05f, $"east of the coast: {At(map, 20, 75, 3):F2}");
        Assert.True(At(map, 0, -10, 3) < 0.05f, $"on the equator: {At(map, 0, -10, 3):F2}");

    }

}
