namespace FullThrust.Core.Atmosphere.Weather;

// Moist air near the ground, what falls through it and how far one sees in it. Temperatures in Celsius, humidity 0 to 1, precipitation in millimetres of water an hour.
public static class AirPhysics {

    // Contrast of a black object against the sky at the limit of sight is 2 % (Koschmieder).
    private const double SightContrast = 3.912;

    private const double HeaviestRain = 60;

    // Hectopascals over water (Bolton 1980).
    public static double SaturationPressure(double celsius) => 6.112 * Math.Exp(17.67 * celsius / (celsius + 243.5));

    public static double DewPoint(double celsius, double humidity) {

        var x = Math.Log(Math.Clamp(humidity, 0.01, 1) * SaturationPressure(celsius) / 6.112);

        return 243.5 * x / (17.67 - x);

    }

    // Metres air must rise from the ground before it clouds over (Espy).
    public static double CondensationLevel(double celsius, double humidity) => 125 * (celsius - DewPoint(celsius, humidity));

    // Stull 2011, for sea-level pressure.
    public static double WetBulb(double celsius, double humidity) {

        var percent = Math.Clamp(humidity, 0.05, 0.99) * 100;

        return celsius * Math.Atan(0.151977 * Math.Sqrt(percent + 8.313659))
            + Math.Atan(celsius + percent) - Math.Atan(percent - 1.676331)
            + 0.00391838 * Math.Pow(percent, 1.5) * Math.Atan(0.023101 * percent) - 4.686035;

    }

    // Share of precipitation that reaches the ground as snow: flakes cool as they evaporate, so half still arrive at a wet-bulb of 1 C (Sims and Liu 2015).
    public static double SnowShare(double celsius, double humidity) => 1 - SmoothStep(-0.4, 2.4, WetBulb(celsius, humidity));

    // From the weather's 0 to 1 scale, on which showers are far more common than cloudbursts.
    public static double RainRate(double strength) => HeaviestRain * Math.Pow(Math.Clamp(strength, 0, 1), 2.2);

    // Extinction per metre of light by rain (Atlas 1953) and by snow, whose flakes hide far more for the same water.
    public static double RainExtinction(double rate) => 0.365e-3 * Math.Pow(Math.Max(rate, 0), 0.63);

    public static double SnowExtinction(double rate) => 2.6e-3 * Math.Pow(Math.Max(rate, 0), 0.9);

    public static double Visibility(double extinction) => extinction > 1e-7 ? SightContrast / extinction : double.PositiveInfinity;

    // Wind of a hurricane in m/s at a distance from its centre (Holland 1980).
    public static double CycloneWind(double distance, double eyewall, double strongest) {

        const double Peakedness = 1.5;

        var x = Math.Pow(eyewall / Math.Max(distance, 1), Peakedness);

        return strongest * Math.Sqrt(x * Math.Exp(1 - x));

    }

    // Wind at ten metres' share of the wind above the layer the ground slows, over sea and over land.
    public static double SurfaceWindShare(double land) => double.Lerp(0.8, 0.5, Math.Clamp(land, 0, 1));

    public static double SmoothStep(double from, double to, double x) {

        var t = Math.Clamp((x - from) / (to - from), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
