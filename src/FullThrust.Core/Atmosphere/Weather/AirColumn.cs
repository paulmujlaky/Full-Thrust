namespace FullThrust.Core.Atmosphere.Weather;

// The moist air over one place, from what is known at the ground and of the clouds above it. Heights are in metres above the sea.
public readonly record struct AirColumn(double Temperature, double Humidity, double Ground, double CloudBase, double CloudTop, double Cover, double Tropopause) {

    // Between these heights the day's own temperature gives way to the standard atmosphere vessels fly through.
    private const double OwnAir = 2000;
    private const double StandardAir = 9000;

    private const double Lapse = 0.0065;

    // Metres above the clouds, and above the tropopause, over which the air dries out.
    private const double Drying = 1800;

    private const double StratosphereHumidity = 0.03;

    // How much moist and dry sheets of air differ from their mean.
    private const double Layering = 0.28;

    public double TemperatureAt(double altitude, double standard) {

        var own = Temperature - Lapse * Math.Max(altitude - Ground, 0);

        return double.Lerp(own, standard, AirPhysics.SmoothStep(OwnAir, StandardAir, altitude));

    }

    // Relative to liquid water, 0 to 1.
    public double HumidityAt(double altitude) {

        var ceiling = Math.Max(CloudBase, Ground + 300);
        var top = Math.Clamp(CloudTop, ceiling, Math.Max(Tropopause, ceiling));

        // Stirred from the ground up, the same vapour comes nearer to filling the cooler air above; under a clear sky it never gets there.
        var full = Math.Max(Humidity, double.Lerp(Humidity * 1.3, 0.92, AirPhysics.SmoothStep(0, 0.3, Cover)));
        var stirred = double.Lerp(Humidity, Math.Min(full, 1), AirPhysics.SmoothStep(Ground, ceiling, altitude));

        // Beside the clouds the air is drier than in them, and dry air sinks over the highest.
        var beside = double.Lerp(0.55, 0.95, Cover);
        var aloft = 0.03 + 0.14 * Humidity + 0.53 * Cover;
        var humidity = altitude < ceiling ? stirred : double.Lerp(stirred, Math.Min(beside, stirred), AirPhysics.SmoothStep(ceiling, ceiling + 600, altitude));

        humidity = double.Lerp(humidity, aloft, AirPhysics.SmoothStep(top, top + Drying, altitude));
        humidity *= 1 + Layering * AirPhysics.SmoothStep(ceiling, ceiling + 800, altitude) * Sheets(altitude);
        humidity = double.Lerp(humidity, StratosphereHumidity, AirPhysics.SmoothStep(Tropopause - Drying * 0.5, Tropopause + Drying, altitude));

        return Math.Clamp(humidity, 0, 1);

    }

    private static double Sheets(double altitude) {

        return 0.45 * Math.Sin(altitude / 331) + 0.35 * Math.Sin(altitude / 127 + 1.7) + 0.20 * Math.Sin(altitude / 43 + 4.1);

    }

}
