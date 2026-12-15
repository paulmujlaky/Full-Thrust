using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Atmosphere.Weather;

public static class SurfaceClimateMap {

    public const int Layers = 2;
    public const int ChannelsPerLayer = 4;
    public const double MaxLift = 5200;

    // Cumulus LCL climbs rapidly over arid land and high terrain.
    private const double DryLift = 2100;
    private const double GroundSmoothingKm = 50;
    private const double PeakReachKm = 85;

    private const double DeckReachKm = 2800;
    private const double DeckFullKm = 650;

    // Layer 0: (baseLiftMetres, surfaceTempC, moisture, landShare). Layer 1: (marineDeck, dustPotential, convectivePotential, normalizedBiomeId).
    public static float[] Build(Landmass landmass, Climate? climate, double radius, int width, int height, double longitudeOffset) {

        var cells = width * height;
        var ground = new float[cells];
        var land = new float[cells];
        var moisture = new float[cells];
        var temp = new float[cells];

        Parallel.For(0, height, y => {

            var latitude = Latitude(y, height);

            for (var x = 0; x < width; x++) {

                var direction = Direction(latitude, Longitude(x, width) + longitudeOffset);
                var elevation = landmass.Sample(LandmassChannel.Height, direction);
                var i = y * width + x;

                ground[i] = (float)Math.Max(elevation, 0);
                land[i] = elevation > 0 ? 1 : 0;
                moisture[i] = climate is null ? 0.5f : (float)climate.Moisture(direction);
                temp[i] = (float)Climate.Temperature(direction, Math.Max(elevation, 0));

            }

        });

        var texelKm = Math.PI * radius / height / 1000;
        var meanGround = Blur(ground, width, height, GroundSmoothingKm / texelKm);
        var peaks = Blur(Dilate(ground, width, height, PeakReachKm / texelKm), width, height, GroundSmoothingKm / texelKm);
        var landShare = Blur(land, width, height, 38 / texelKm);
        var smoothTemp = Blur(temp, width, height, 65 / texelKm);
        var marineDeck = Blur(MarineDecks(landShare, width, height, texelKm), width, height, 240 / texelKm);

        var layerStride = cells * ChannelsPerLayer;
        var result = new float[layerStride * Layers];

        Parallel.For(0, height, y => {

            var latDeg = Latitude(y, height) * 180 / Math.PI;

            for (var x = 0; x < width; x++) {

                var i = y * width + x;
                var dry = 1.0 - Math.Clamp(moisture[i], 0.0, 1.0);
                var lift = 0.58 * meanGround[i] + 0.42 * peaks[i] + landShare[i] * DryLift * dry * dry;
                var biome = BiomeClassifier.Classify(latDeg, meanGround[i], smoothTemp[i], moisture[i], landShare[i]);
                var dust = BiomeClassifier.DustPotential(latDeg, smoothTemp[i], moisture[i], landShare[i]);
                var convective = BiomeClassifier.ConvectivePotential(latDeg, meanGround[i], smoothTemp[i], moisture[i], landShare[i]);

                var o0 = i * ChannelsPerLayer;
                var o1 = layerStride + o0;

                result[o0] = (float)Math.Min(lift, MaxLift);
                result[o0 + 1] = smoothTemp[i];
                result[o0 + 2] = moisture[i];
                result[o0 + 3] = landShare[i];

                result[o1] = marineDeck[i];
                result[o1 + 1] = (float)dust;
                result[o1 + 2] = (float)convective;
                result[o1 + 3] = (float)((int)biome / 16.0);

            }

        });

        return result;

    }

    public static double Latitude(int y, int height) => (0.5 - (y + 0.5) / height) * Math.PI;

    public static double Longitude(int x, int width) => ((x + 0.5) / width - 0.5) * 2 * Math.PI;

    public static double3 Direction(double latitude, double longitude) {

        var c = Math.Cos(latitude);

        return new double3(c * Math.Cos(longitude), Math.Sin(latitude), -c * Math.Sin(longitude));

    }

    private static float[] MarineDecks(float[] share, int width, int height, double texelKm) {

        var deck = new float[width * height];

        Parallel.For(0, height, y => {

            var band = Math.Abs(Latitude(y, height)) * 180 / Math.PI;
            var subtropical = SmoothStep(7, 15, band) * (1 - SmoothStep(29, 39, band));
            var highLat = SmoothStep(44, 56, band) * 0.42;
            var strength = Math.Max(subtropical, highLat);

            if (strength <= 0) {

                return;

            }

            var cosine = Math.Max(Math.Cos(Latitude(y, height)), 0.05);
            var stepKm = texelKm * cosine;
            var steps = (int)Math.Ceiling(DeckReachKm / stepKm);
            var continent = (int)Math.Ceiling(450 / stepKm);

            for (var x = 0; x < width; x++) {

                if (share[y * width + x] >= 0.5f) {

                    continue;

                }

                for (var s = 1; s <= steps; s++) {

                    if (share[y * width + Wrap(x + s, width)] < 0.5f) {

                        continue;

                    }

                    if (share[y * width + Wrap(x + s + continent, width)] < 0.5f) {

                        continue;

                    }

                    deck[y * width + x] = (float)(strength * (1 - SmoothStep(DeckFullKm, DeckReachKm, s * stepKm)));
                    break;

                }

            }

        });

        return deck;

    }

    private static float[] Dilate(float[] values, int width, int height, double reach) {

        var across = new float[values.Length];
        var result = new float[values.Length];
        var radius = Math.Max((int)Math.Round(reach), 1);

        Parallel.For(0, height, y => {

            var r = Math.Min((int)Math.Round(reach / Math.Max(Math.Cos(Latitude(y, height)), 0.05)), width / 4);

            for (var x = 0; x < width; x++) {

                var highest = 0f;

                for (var o = -r; o <= r; o++) {

                    highest = Math.Max(highest, values[y * width + Wrap(x + o, width)]);

                }

                across[y * width + x] = highest;

            }

        });

        Parallel.For(0, height, y => {

            for (var x = 0; x < width; x++) {

                var highest = 0f;

                for (var o = -radius; o <= radius; o++) {

                    highest = Math.Max(highest, across[Math.Clamp(y + o, 0, height - 1) * width + x]);

                }

                result[y * width + x] = highest;

            }

        });

        return result;

    }

    private static float[] Blur(float[] values, int width, int height, double sigma) {

        var across = new float[values.Length];
        var result = new float[values.Length];

        Parallel.For(0, height, y => {

            var s = Math.Min(sigma / Math.Max(Math.Cos(Latitude(y, height)), 0.05), width / 8.0);
            var kernel = Kernel(s);
            var r = kernel.Length - 1;

            for (var x = 0; x < width; x++) {

                var sum = values[y * width + x] * kernel[0];

                for (var o = 1; o <= r; o++) {

                    sum += (values[y * width + Wrap(x + o, width)] + values[y * width + Wrap(x - o, width)]) * kernel[o];

                }

                across[y * width + x] = sum;

            }

        });

        var down = Kernel(sigma);

        Parallel.For(0, height, y => {

            for (var x = 0; x < width; x++) {

                var sum = across[y * width + x] * down[0];

                for (var o = 1; o < down.Length; o++) {

                    sum += (across[Math.Clamp(y + o, 0, height - 1) * width + x] + across[Math.Clamp(y - o, 0, height - 1) * width + x]) * down[o];

                }

                result[y * width + x] = sum;

            }

        });

        return result;

    }

    private static float[] Kernel(double sigma) {

        var radius = Math.Max((int)Math.Ceiling(sigma * 2.5), 1);
        var kernel = new float[radius + 1];
        var total = 0.0;

        for (var o = 0; o <= radius; o++) {

            var w = Math.Exp(-0.5 * o * o / Math.Max(sigma * sigma, 1e-6));

            kernel[o] = (float)w;
            total += o == 0 ? w : 2 * w;

        }

        for (var o = 0; o <= radius; o++) {

            kernel[o] /= (float)total;

        }

        return kernel;

    }

    private static int Wrap(int x, int width) => ((x % width) + width) % width;

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);

        return t * t * (3.0 - 2.0 * t);

    }

}
