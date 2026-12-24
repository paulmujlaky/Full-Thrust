using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Atmosphere.Weather;

// What the ground gives the air above it, on the six faces of a cube map: height in metres, land share, mean temperature in Celsius and moisture.
public static class SurfaceClimate {

    public const int Channels = 4;

    private const double UpwellingReach = 2600e3;
    private const double UpwellingCooling = 7.5;
    private const double CurrentWarming = 2.5;

    private const int ShoreSteps = 13;

    public static float[] Bake(PlanetTerrain terrain, double radius, int faceSize) {

        var texels = new float[6 * faceSize * faceSize * Channels];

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
                var temperature = Climate.Temperature(direction, height) + (1 - land) * CurrentAnomaly(terrain, direction, radius);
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

    // Trade winds draw cold water up along the coast to their east, and gyres carry warm water poleward along the one to their west.
    private static double CurrentAnomaly(PlanetTerrain terrain, double3 direction, double radius) {

        var latitude = Math.Abs(Math.Asin(Math.Clamp(direction.Y, -1, 1))) * 180 / Math.PI;
        var gyre = Noise.SmoothStep(4, 14, latitude) * (1 - Noise.SmoothStep(32, 44, latitude));

        if (gyre <= 0) {

            return 0;

        }

        return gyre * (CurrentWarming * ShoreNearness(terrain, direction, radius, -1) - UpwellingCooling * ShoreNearness(terrain, direction, radius, 1));

    }

    private static double ShoreNearness(PlanetTerrain terrain, double3 direction, double radius, double eastward) {

        var east = double3.Normalize(double3.Cross(double3.UnitY, direction));
        var step = UpwellingReach / ShoreSteps / radius;

        for (var i = 1; i <= ShoreSteps; i++) {

            var ahead = double3.Normalize(direction + east * (eastward * step * i));

            // Two hits in a row, so an island is no coast.
            if (terrain.Landmass.Sample(LandmassChannel.Height, ahead) > 0 && terrain.Landmass.Sample(LandmassChannel.Height, double3.Normalize(direction + east * (eastward * step * (i + 1.5)))) > 0) {

                return 1 - Noise.SmoothStep(0, ShoreSteps, i - 1);

            }

        }

        return 0;

    }

}
