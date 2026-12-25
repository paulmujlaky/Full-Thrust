namespace FullThrust.Core.Atmosphere.Weather;

// Moist air near the ground, what falls through it and how far one sees in it. Temperatures in Celsius, humidity 0 to 1, precipitation in millimetres of water an hour.
public static class AirPhysics {

    // Contrast of a black object against the sky at the limit of sight is 2 % (Koschmieder).
    private const double SightContrast = 3.912;

    private const double HeaviestRain = 60;

    private const double Freezing = 273.15;

    // Of air, and the power of temperature its pressure follows as it expands.
    private const double HeatRatio = 1.4;
    private const double Expansion = 3.5;

    // Joules per kilogram and kelvin: of air at constant pressure, and the gas constant of water vapour; and joules a kilogram of vapour gives up.
    private const double AirHeat = 1005;
    private const double VaporGas = 461.5;
    private const double Condensing = 2.5e6;

    private const double WaterDensity = 1000;

    // In a cubic metre: the specks that wake a hundredth past saturation, the power of it by which more do (Twomey 1959), and all there are, fitted to how dense rockets near the speed of sound are seen to cloud over.
    private const double FirstDroplets = 1.3e9;
    private const double Waking = 0.8;
    private const double MostDroplets = 1.6e11;

    // Hectopascals over water (Bolton 1980).
    public static double SaturationPressure(double celsius) => 6.112 * Math.Exp(17.67 * celsius / (celsius + 243.5));

    public static double DewPoint(double celsius, double humidity) {

        var x = Math.Log(Math.Clamp(humidity, 0.01, 1) * SaturationPressure(celsius) / 6.112);

        return 243.5 * x / (17.67 - x);

    }

    // Metres air must rise from the ground before it clouds over (Espy).
    public static double CondensationLevel(double celsius, double humidity) => 125 * (celsius - DewPoint(celsius, humidity));

    // Kilograms of water vapour in a cubic metre.
    public static double VaporDensity(double celsius, double humidity) => humidity * SaturationPressure(celsius) * 100 / (VaporGas * (celsius + Freezing));

    // Fall in pressure, as a share of dynamic pressure, at which air flowing at a Mach number clouds over. It may be more than a vacuum gives.
    public static double CloudingSuction(double mach, double celsius, double humidity) {

        if (humidity >= 1) {

            return 0;

        }

        var warm = celsius + Freezing;
        var low = 0.4 * warm;
        var high = warm;
        var given = Math.Log(Math.Max(humidity, 1e-4) * SaturationPressure(celsius));

        for (var i = 0; i < 30; i++) {

            var middle = 0.5 * (low + high);

            if (given + Expansion * Math.Log(middle / warm) > Math.Log(SaturationPressure(middle - Freezing))) {

                low = middle;

            } else {

                high = middle;

            }

        }

        return (1 - Math.Pow(low / warm, Expansion)) / (0.5 * HeatRatio * mach * mach);

    }

    // Kilograms of droplets in a cubic metre of air whose pressure, in pascals, has fallen by that share of its dynamic pressure.
    public static double CloudWater(double mach, double celsius, double humidity, double pressure, double suction) {

        var (left, cold) = Thinned(mach, celsius, suction);
        var kelvin = cold + Freezing;
        var excess = VaporDensity(celsius, humidity) * Math.Pow(left, 1 / HeatRatio) - VaporDensity(cold, 1);

        // Condensing warms the air again, which holds back much of it where there is much to condense.
        var share = 0.622 * SaturationPressure(cold) * 100 / (pressure * left);

        return Math.Max(excess, 0) / (1 + Condensing * Condensing * share / (AirHeat * VaporGas * kelvin * kelvin));

    }

    // Droplets in a cubic metre of that air: a slight chill wakes only the largest specks in it.
    public static double CloudDroplets(double mach, double celsius, double humidity, double suction) {

        var (left, cold) = Thinned(mach, celsius, suction);
        var past = VaporDensity(celsius, humidity) * Math.Pow(left, 1 / HeatRatio) / VaporDensity(cold, 1) - 1;

        return Math.Min(FirstDroplets * Math.Pow(Math.Max(100 * past, 0.01), Waking), MostDroplets);

    }

    // Extinction per metre of so many kilograms of water in a cubic metre, once it is all in so many droplets.
    public static double CloudExtinction(double water, double droplets) => 2 * Math.PI * droplets * Math.Pow(3 * water / (4 * Math.PI * droplets * WaterDensity), 2.0 / 3);

    // Extinction per metre that a cloud gains with every metre its air goes on with that much water more than it can hold: it passes a vessel in hundredths of a second, too soon for its droplets to take up more than a little.
    public static double CloudGrowth(double water, double droplets, double celsius, double pressure, double speed) {

        var diffusivity = 2.11e-5 * Math.Pow((celsius + Freezing) / Freezing, 1.94) * 101_325 / pressure;

        return 4 * Math.PI * droplets * diffusivity * water / (WaterDensity * speed);

    }

    // The share of its pressure left to air that has lost so much of its dynamic pressure, and how cold that leaves it.
    private static (double Left, double Celsius) Thinned(double mach, double celsius, double suction) {

        var left = Math.Max(1 - 0.5 * HeatRatio * mach * mach * suction, 0.05);

        return (left, Math.Max((celsius + Freezing) * Math.Pow(left, 1 / Expansion) - Freezing, -120));

    }

    // The warmest air, in Celsius, in which an exhaust leaves a trail (Schmidt 1941, Appleman 1953, fitted by Schumann 1996): water is its mass share of vapour, heat what a kilogram of it gives the air in joules.
    public static double TrailTemperature(double pressure, double humidity, double water, double heat) {

        var slope = AirHeat * pressure * water / (0.622 * heat);

        if (slope <= 0.06) {

            return double.NegativeInfinity;

        }

        var x = Math.Log(slope - 0.053);
        var saturated = -46.46 + 9.43 * x + 0.72 * x * x;
        var full = SaturationPressure(saturated) * 100;
        var threshold = saturated;

        for (var i = 0; i < 24; i++) {

            threshold = saturated - (full - humidity * SaturationPressure(threshold) * 100) / slope;

        }

        return threshold;

    }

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
