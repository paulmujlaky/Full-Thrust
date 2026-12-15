using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Atmosphere.Weather;

// What the ground does to the weather above it, on the weather map's latitude-longitude grid: how far the cloud base rises over high and dry ground, the land's share, the air's moisture, and where a cold sea off a western coast lays a stratocumulus deck. Every field is smooth over a hundred kilometres, so a cloud base never steps from one texel to the next.
public static class CloudFloorMap {

    public const int Channels = 4;

    // The most the base rises, which the cloud layer's shell must leave room for.
    public const double MaxLift = 5000;

    // A cumulus base stands at the lifting condensation level, about 125 m above the ground per degree between temperature and dew point: low over wet ground, kilometres up over deserts.
    private const double DryLift = 1900;

    // Kilometres the ground is smoothed over, and the reach of the highest ground the base clears.
    private const double GroundSmoothing = 55;
    private const double PeakReach = 90;

    // Coasts within this reach to the east lay a deck on the cold sea west of them, strongest under the subtropical highs.
    private const double DeckReach = 2800;
    private const double DeckFull = 700;

    // Fields are on the weather frame's grid: u east from the antimeridian, v south from the north pole, as WeatherSystems samples them. longitudeOffset turns the weather frame to the body's, in radians.
    public static float[] Build(Landmass landmass, Climate? climate, double radius, int width, int height, double longitudeOffset) {

        var ground = new float[width * height];
        var land = new float[width * height];
        var moisture = new float[width * height];

        Parallel.For(0, height, y => {

            var latitude = Latitude(y, height);

            for (var x = 0; x < width; x++) {

                var direction = Direction(latitude, Longitude(x, width) + longitudeOffset);
                var elevation = landmass.Sample(LandmassChannel.Height, direction);
                var i = y * width + x;

                ground[i] = (float)Math.Max(elevation, 0);
                land[i] = elevation > 0 ? 1 : 0;
                moisture[i] = climate is null ? 0.5f : (float)climate.Moisture(direction);

            }

        });

        var texelKm = Math.PI * radius / height / 1000;
        var mean = Blur(ground, width, height, GroundSmoothing / texelKm);
        var peaks = Blur(Dilate(ground, width, height, PeakReach / texelKm), width, height, GroundSmoothing / texelKm);
        var share = Blur(land, width, height, 40 / texelKm);
        var deck = Blur(Decks(share, width, height, texelKm), width, height, 260 / texelKm);
        var result = new float[width * height * Channels];

        for (var i = 0; i < width * height; i++) {

            // The base follows the broad lie of the land, nearer its high ground than its mean, so only peaks stand into it; over dry ground it climbs further.
            var dry = 1 - Math.Clamp(moisture[i], 0, 1);
            var lift = 0.6 * mean[i] + 0.4 * peaks[i] + share[i] * DryLift * dry * dry;

            result[i * Channels] = (float)Math.Min(lift, MaxLift);
            result[i * Channels + 1] = share[i];
            result[i * Channels + 2] = moisture[i];
            result[i * Channels + 3] = deck[i];

        }

        return result;

    }

    public static double Latitude(int y, int height) => (0.5 - (y + 0.5) / height) * Math.PI;

    public static double Longitude(int x, int width) => ((x + 0.5) / width - 0.5) * 2 * Math.PI;

    // Same convention as CelestialSystem.BodyFixedPoint.
    private static double3 Direction(double latitude, double longitude) {

        var c = Math.Cos(latitude);

        return new double3(c * Math.Cos(longitude), Math.Sin(latitude), -c * Math.Sin(longitude));

    }

    // Marine stratocumulus: sea under the subtropical highs with a continent close to its east, where upwelling cools the water under subsiding air.
    private static float[] Decks(float[] share, int width, int height, double texelKm) {

        var deck = new float[width * height];

        Parallel.For(0, height, y => {

            var band = Math.Abs(Latitude(y, height)) * 180 / Math.PI;
            var subtropical = SmoothStep(6, 14, band) * (1 - SmoothStep(28, 37, band));

            if (subtropical <= 0) {

                return;

            }

            var cosine = Math.Max(Math.Cos(Latitude(y, height)), 0.05);
            var stepKm = texelKm * cosine;
            var steps = (int)Math.Ceiling(DeckReach / stepKm);
            var continent = (int)Math.Ceiling(500 / stepKm);

            for (var x = 0; x < width; x++) {

                if (share[y * width + x] >= 0.5f) {

                    continue;

                }

                for (var s = 1; s <= steps; s++) {

                    if (share[y * width + Wrap(x + s, width)] < 0.5f) {

                        continue;

                    }

                    // An island is no coast: keep scanning past narrow islands so they never cast straight horizontal gaps across decks.
                    if (share[y * width + Wrap(x + s + continent, width)] < 0.5f) {

                        continue;

                    }

                    deck[y * width + x] = (float)(subtropical * (1 - SmoothStep(DeckFull, DeckReach, s * stepKm)));

                    break;

                }

            }

        });

        return deck;

    }

    // The highest value within reach texels north and south, and as many kilometres east and west.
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

    // Gaussian of sigma texels north and south, widened east and west towards the poles so it spans the same ground.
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

    // One side of a normalised Gaussian, centre first.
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

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
