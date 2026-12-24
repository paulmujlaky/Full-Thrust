using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Atmosphere.Weather;

// How much warmer or colder the sea is than its latitude makes it: trade winds draw cold water up along the coast to their east, and gyres carry warm water poleward along the one to their west. Read for every degree and blurred, for air that crosses a step in the warmth of the sea clouds over along the whole of it.
public sealed class SeaCurrents {

    private const double UpwellingReach = 2600e3;
    private const double UpwellingCooling = 7.5;
    private const double CurrentWarming = 2.5;

    // Metres between looks for a shore, and how wide the land behind it has to be, so an island is no coast.
    private const double ShoreStep = 50e3;
    private const double CoastWidth = 300e3;

    // One reading a degree, as far from the equator as gyres reach.
    private const int Columns = 360;
    private const int Rows = 96;

    // Degrees over which readings are blurred, and how many away still count.
    private const double Blur = 2;
    private const int BlurReach = 5;

    private readonly double[] _anomalies = new double[Rows * Columns];

    public SeaCurrents(Func<double3, bool> isLand, double radius) {

        var readings = new double[Rows * Columns];
        var sea = new bool[Rows * Columns];

        Parallel.For(0, Rows, row => {

            for (var column = 0; column < Columns; column++) {

                var direction = TerrainSites.Direction((row + 0.5 - Rows / 2) * Math.PI / 180, column * Math.PI / 180);

                if (isLand(direction)) {

                    continue;

                }

                var i = row * Columns + column;

                readings[i] = CurrentWarming * ShoreNearness(isLand, direction, radius, -1) - UpwellingCooling * ShoreNearness(isLand, direction, radius, 1);
                sea[i] = true;

            }

        });

        Parallel.For(0, Rows, row => {

            for (var column = 0; column < Columns; column++) {

                _anomalies[row * Columns + column] = Blurred(readings, sea, row, column);

            }

        });

    }

    // Degrees Celsius, in a direction from the body's centre.
    public double Anomaly(double3 direction) {

        var latitude = Math.Asin(Math.Clamp(direction.Y, -1, 1)) * 180 / Math.PI;
        var gyre = Noise.SmoothStep(4, 14, Math.Abs(latitude)) * (1 - Noise.SmoothStep(32, 44, Math.Abs(latitude)));

        if (gyre <= 0) {

            return 0;

        }

        var x = Math.Atan2(-direction.Z, direction.X) * 180 / Math.PI;
        var y = latitude + Rows / 2 - 0.5;
        var column = (int)Math.Floor(x);
        var row = (int)Math.Floor(y);

        var south = double.Lerp(Reading(row, column), Reading(row, column + 1), x - column);
        var north = double.Lerp(Reading(row + 1, column), Reading(row + 1, column + 1), x - column);

        return gyre * double.Lerp(south, north, y - row);

    }

    private double Reading(int row, int column) => _anomalies[Math.Clamp(row, 0, Rows - 1) * Columns + Wrapped(column)];

    private static int Wrapped(int column) => (column % Columns + Columns) % Columns;

    // The mean of the sea round a reading, whatever land lies between.
    private static double Blurred(double[] readings, bool[] sea, int row, int column) {

        var sum = 0.0;
        var weights = 0.0;

        for (var y = Math.Max(row - BlurReach, 0); y <= Math.Min(row + BlurReach, Rows - 1); y++) {

            for (var x = column - BlurReach; x <= column + BlurReach; x++) {

                var i = y * Columns + Wrapped(x);

                if (!sea[i]) {

                    continue;

                }

                var weight = Math.Exp(-0.5 * ((x - column) * (x - column) + (y - row) * (y - row)) / (Blur * Blur));

                sum += readings[i] * weight;
                weights += weight;

            }

        }

        return weights > 0 ? sum / weights : 0;

    }

    // 1 on a shore that lies east or west, 0 where there is none within reach.
    private static double ShoreNearness(Func<double3, bool> isLand, double3 direction, double radius, double eastward) {

        var east = double3.Normalize(double3.Cross(double3.UnitY, direction));

        bool LandAhead(double distance) => isLand(double3.Normalize(direction + east * (eastward * distance / radius)));

        for (var distance = 0.5 * ShoreStep; distance < UpwellingReach; distance += ShoreStep) {

            if (LandAhead(distance) && LandAhead(distance + CoastWidth)) {

                return 1 - Noise.SmoothStep(0, UpwellingReach, distance);

            }

        }

        return 0;

    }

}
