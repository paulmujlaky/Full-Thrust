using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Atmosphere.Weather;

// What the ground gives the air above it, on the six faces of a cube map: height in metres, land share, mean temperature in Celsius and moisture.
public static class SurfaceClimate {

    public const int Channels = 4;

    public static float[] Bake(PlanetTerrain terrain, double radius, int faceSize) {

        var texels = new float[6 * faceSize * faceSize * Channels];
        var currents = new SeaCurrents(direction => terrain.Landmass.Sample(LandmassChannel.Height, direction) > 0, radius);

        Parallel.For(0, 6 * faceSize, row => {

            var face = row / faceSize;

            for (var x = 0; x < faceSize; x++) {

                var height = 0.0;
                var land = 0.0;

                for (var i = 0; i < 4; i++) {

                    var sample = Direction(face, Coordinate(x + 0.5 * (i & 1) - 0.25, faceSize), Coordinate(row % faceSize + 0.5 * (i >> 1) - 0.25, faceSize));
                    var elevation = terrain.Landmass.Sample(LandmassChannel.Height, sample);

                    height += Math.Max(elevation, 0) * 0.25;
                    land += elevation > 0 ? 0.25 : 0;

                }

                var direction = Direction(face, Coordinate(x, faceSize), Coordinate(row % faceSize, faceSize));
                var temperature = Climate.Temperature(direction, height) + (1 - land) * currents.Anomaly(direction);
                var texel = (row * faceSize + x) * Channels;

                texels[texel] = (float)height;
                texels[texel + 1] = (float)land;
                texels[texel + 2] = (float)temperature;
                texels[texel + 3] = (float)(terrain.Climate?.Moisture(direction) ?? 0.5);

            }

        });

        return texels;

    }

    // Face order and orientation of a Vulkan cube map; u and v run from -1 to 1.
    public static double3 Direction(int face, double u, double v) {

        var cube = face switch {

            0 => new double3(1, -v, -u),
            1 => new double3(-1, -v, u),
            2 => new double3(u, 1, v),
            3 => new double3(u, -1, -v),
            4 => new double3(u, -v, 1),
            _ => new double3(-u, -v, -1),

        };

        return double3.Normalize(cube);

    }

    private static double Coordinate(double texel, int faceSize) => (texel + 0.5) * 2 / faceSize - 1;

}
