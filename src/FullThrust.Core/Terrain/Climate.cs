using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Coarse climate from the landmass alone: sea-level temperature by latitude and moisture carried inland on the prevailing winds, losing rain to distance and to rising ground.
public sealed class Climate {

    private const int Size = 80;

    // Upwind trace: steps of this many radians (about 110 km on Earth) out to this many steps.
    private const double Step = 0.0175;
    private const int Steps = 36;

    private readonly Landmass _landmass;
    private readonly CubeGrid _moisture;

    public Climate(Landmass landmass) {

        _landmass = landmass;
        _moisture = CubeGrid.Build(Size, Trace);

    }

    // Mean annual temperature at sea level in degrees Celsius.
    public static double SeaLevelTemperature(double3 direction) {

        var latitude = Math.Asin(Math.Clamp(direction.Y, -1, 1)) * (180 / Math.PI);

        return 28 - 0.0058 * latitude * latitude;

    }

    // Mean annual temperature at a height above sea level, with the standard lapse rate.
    public static double Temperature(double3 direction, double height) => SeaLevelTemperature(direction) - 0.0065 * Math.Max(height, 0);

    // 0 arid to 1 wet.
    public double Moisture(double3 direction) => Math.Clamp(_moisture.Sample(direction), 0, 1);

    // Hadley, Ferrel and polar cells: rising air near the equator and at 50-60 degrees rains, sinking air at 25 degrees and the poles is dry.
    private static double Circulation(double latitude) {

        var a = Math.Abs(latitude);
        var tropics = Math.Exp(-a * a / (2 * 9.0 * 9.0));
        var storms = Math.Exp(-(a - 52) * (a - 52) / (2 * 12.0 * 12.0));

        return Math.Clamp(0.22 + 0.85 * tropics + 0.6 * storms - 0.12 * Noise.SmoothStep(65, 85, a), 0.08, 1);

    }

    // East-west wind in the local frame: easterly trades, westerlies, polar easterlies; equatorward drift in the trades.
    private static double2 Wind(double latitude) {

        var a = Math.Abs(latitude);
        var east = a < 30 ? -1.0 : a < 62 ? 1.0 : -0.6;
        var north = a < 30 ? -0.35 * Math.Sign(latitude) : 0;

        return new double2(east, north);

    }

    private double Trace(double3 direction) {

        var latitude = Math.Asin(Math.Clamp(direction.Y, -1, 1)) * (180 / Math.PI);

        // Walk upwind first, then carry the air back towards the point, wetting it over sea and drying it over land and rising ground.
        Span<double3> path = stackalloc double3[Steps + 1];

        path[0] = direction;

        for (var i = 1; i <= Steps; i++) {

            var d = path[i - 1];
            var lat = Math.Asin(Math.Clamp(d.Y, -1, 1)) * (180 / Math.PI);
            var east = double3.Cross(double3.UnitY, d);

            east = east.LengthSquared() < 1e-12 ? double3.UnitX : double3.Normalize(east);

            var north = double3.Cross(d, east);
            var wind = Wind(lat);
            var upwind = -(east * wind.X + north * wind.Y);

            path[i] = double3.Normalize(d + upwind * Step);

        }

        var air = 0.6;
        var tropics = Math.Exp(-latitude * latitude / (2 * 12.0 * 12.0));
        var previous = Math.Max(_landmass.Sample(LandmassChannel.Height, path[Steps]), 0);

        for (var i = Steps - 1; i >= 0; i--) {

            var height = _landmass.Sample(LandmassChannel.Height, path[i]);

            if (height < 0) {

                air += (1 - air) * 0.5;
                previous = 0;
                continue;

            }

            var rise = Math.Max(height - previous, 0);

            air *= double.Lerp(0.95, 0.985, tropics) * Math.Exp(-rise / 3500);
            previous = height;

        }

        // Over the equatorial trough rain recycles through the forest and convection, whatever the wind brings.
        air = Math.Max(air, 0.75 * tropics);

        return Math.Clamp(air * Circulation(latitude) * 1.4, 0, 1);

    }

}
