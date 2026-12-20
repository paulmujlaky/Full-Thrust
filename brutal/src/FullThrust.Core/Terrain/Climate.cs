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

    // Hadley, Ferrel and polar cells: rising air near the equator and at 48-60 degrees rains, sinking air at 24 degrees and the poles is dry.
    private static double Circulation(double latitude) {

        var a = Math.Abs(latitude);
        var tropics = Math.Exp(-a * a / (2 * 9.0 * 9.0));
        var storms = Math.Exp(-(a - 50) * (a - 50) / (2 * 14.0 * 14.0));

        return Math.Clamp(0.24 + 0.85 * tropics + 0.62 * storms - 0.12 * Noise.SmoothStep(65, 85, a), 0.1, 1);

    }

    // Smooth prevailing flow: easterly trades, poleward-tilted mid-latitude westerlies, and polar easterlies.
    private static double2 PrevailingWind(double latitude) {

        var a = Math.Abs(latitude);
        var hemi = latitude < 0 ? -1.0 : 1.0;
        var westerlies = Noise.SmoothStep(24, 34, a) * (1 - Noise.SmoothStep(58, 66, a));
        var polar = Noise.SmoothStep(58, 66, a);
        var trades = 1 - Noise.SmoothStep(24, 34, a);

        var east = -trades + westerlies - 0.6 * polar;
        var north = (-0.35 * trades + 0.45 * westerlies) * hemi;

        return double2.Normalize(new double2(east, north));

    }

    // Subtropical anticyclone return flow: brings warm ocean moisture onto eastern continental flanks and into mid-latitude interiors.
    private static double2 ReturnWind(double latitude) {

        var hemi = latitude < 0 ? -1.0 : 1.0;

        return double2.Normalize(new double2(-0.62, 0.78 * hemi));

    }

    private double TracePath(double3 direction, double latitude, bool returnFlow) {

        Span<double3> path = stackalloc double3[Steps + 1];

        path[0] = direction;

        for (var i = 1; i <= Steps; i++) {

            var d = path[i - 1];
            var lat = Math.Asin(Math.Clamp(d.Y, -1, 1)) * (180 / Math.PI);
            var east = double3.Cross(double3.UnitY, d);

            east = east.LengthSquared() < 1e-12 ? double3.UnitX : double3.Normalize(east);

            var north = double3.Cross(d, east);
            var wind = returnFlow ? ReturnWind(lat) : PrevailingWind(lat);
            var upwind = -(east * wind.X + north * wind.Y);

            path[i] = double3.Normalize(d + upwind * Step);

        }

        var air = 0.55;
        var tropics = Math.Exp(-latitude * latitude / (2 * 12.0 * 12.0));
        var previous = Math.Max(_landmass.Sample(LandmassChannel.Height, path[Steps]), 0);

        for (var i = Steps - 1; i >= 0; i--) {

            var height = _landmass.Sample(LandmassChannel.Height, path[i]);

            if (height < 0) {

                var lat = Math.Abs(Math.Asin(Math.Clamp(path[i].Y, -1, 1)) * (180 / Math.PI));

                // Cold upwelling seas on the eastern side of subtropical ocean gyres feed less moisture than warm western seas.
                var upwelling = !returnFlow ? Math.Exp(-(lat - 29) * (lat - 29) / (2 * 8.0 * 8.0)) : 0;
                var recharge = double.Lerp(0.5, 0.12, upwelling);

                air += (double.Lerp(1.0, 0.26, upwelling) - air) * recharge;
                previous = 0;

                continue;

            }

            var rise = Math.Max(height - previous, 0);
            var inland = returnFlow ? 0.954 : 0.965;

            air *= double.Lerp(inland, 0.985, tropics) * Math.Exp(-rise / 2600);
            previous = height;

        }

        return air;

    }

    private double Trace(double3 direction) {

        var latitude = Math.Asin(Math.Clamp(direction.Y, -1, 1)) * (180 / Math.PI);
        var absLat = Math.Abs(latitude);
        var tropics = Math.Exp(-latitude * latitude / (2 * 12.0 * 12.0));

        var prevailing = TracePath(direction, latitude, false) * Circulation(latitude);

        // Eastern continental flanks in the 24-48 degree belt receive humid subtropical gyre and monsoon moisture.
        var gyreBand = Noise.SmoothStep(22, 31, absLat) * (1 - Noise.SmoothStep(44, 54, absLat));
        var onshore = gyreBand > 0 ? TracePath(direction, latitude, true) * gyreBand * 0.62 : 0;

        // Over the equatorial trough rain recycles through the forest and convection, whatever the wind brings.
        var combined = Math.Max(Math.Max(prevailing, onshore), 0.72 * tropics);

        // Gently blend the two pathways where both bring moisture, keeping rain shadows sharp when both are dry.
        if (onshore > 0) {

            combined = Math.Max(combined, prevailing * 0.62 + onshore * 0.62);

        }

        return Math.Clamp(combined * 1.38, 0, 1);

    }

}
