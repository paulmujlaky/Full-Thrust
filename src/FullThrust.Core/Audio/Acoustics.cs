using FullThrust.Core.Effects;

namespace FullThrust.Core.Audio;

// How loud things are and what the air does to their sound. Levels are decibels over 20 micropascals; a source's is the one heard a metre from it.
public static class Acoustics {

    public const double Silence = -200;

    private const double SeaDensity = 1.225;
    private const double SeaPressure = 101_325;

    private const double HearingLimit = 20e-6;

    // Share of a rocket exhaust's power that becomes sound: 0.33% was measured for the Space Launch System.
    private const double ExhaustEfficiency = 0.0033;

    // Decibels from the power of a source to its level a metre away.
    private const double PowerToLevel = 11;

    // Of the noise a hull makes in the airstream, at a pascal of dynamic pressure over a square metre.
    private const double AirstreamLevel = 32;

    // Decibels an exhaust is louder by than the mean of all directions, by the degrees off the way it flows.
    private static readonly FloatCurve Lobe = new((0, -8), (30, -3), (65, 3), (90, 0), (120, -6), (180, -11));

    public static double Decibels(double ratio) => ratio > 0 ? 20 * Math.Log10(ratio) : Silence;

    public static double Ratio(double decibels) => Math.Pow(10, decibels / 20);

    // Of two sounds that have nothing to do with each other.
    public static double Together(double first, double second) => 10 * Math.Log10(Math.Pow(10, first / 10) + Math.Pow(10, second / 10));

    public static double Exhaust(double thrust, double exhaustSpeed) => thrust > 0 ? 10 * Math.Log10(ExhaustEfficiency * 0.5 * thrust * exhaustSpeed / 1e-12) - PowerToLevel : Silence;

    // `cosine` is that of the angle between the exhaust and the way to the ear.
    public static double Directivity(double cosine) => Lobe.Evaluate((float)(Math.Acos(Math.Clamp(cosine, -1, 1)) * 180 / Math.PI));

    public static double Airstream(double dynamicPressure, double area) => dynamicPressure * area > 0 ? AirstreamLevel + 20 * Math.Log10(dynamicPressure) + 10 * Math.Log10(area) : Silence;

    // A source is never heard from nearer than its own size.
    public static double Spread(double distance, double size) => -20 * Math.Log10(Math.Max(distance, Math.Max(size, 1)));

    // What thin air costs: at the source, which has less to push on, or at the ear.
    public static double Thinness(double density) => density > 0 ? 10 * Math.Log10(density / SeaDensity) : Silence;

    // Decibels a metre of air takes off a tone (ISO 9613-1), with humidity from 0 to 1.
    public static double Absorption(double frequency, double celsius, double humidity, double pressure) {

        const double Reference = 293.15;
        const double Triple = 273.16;

        var kelvin = Math.Max(celsius + 273.15, 150);
        var warmth = kelvin / Reference;
        var share = Math.Max(pressure / SeaPressure, 1e-6);

        var saturation = Math.Pow(10, -6.8346 * Math.Pow(Triple / kelvin, 1.261) + 4.6151);
        var vapor = Math.Clamp(humidity, 0, 1) * 100 * saturation / share;

        var oxygen = share * (24 + 4.04e4 * vapor * (0.02 + vapor) / (0.391 + vapor));
        var nitrogen = share * Math.Pow(warmth, -0.5) * (9 + 280 * vapor * Math.Exp(-4.17 * (Math.Pow(warmth, -1.0 / 3) - 1)));
        var square = frequency * frequency;

        var relaxation = 0.01275 * Math.Exp(-2239.1 / kelvin) / (oxygen + square / oxygen) + 0.1068 * Math.Exp(-3352 / kelvin) / (nitrogen + square / nitrogen);

        return 8.686 * square * (1.84e-11 / share * Math.Sqrt(warmth) + Math.Pow(warmth, -2.5) * relaxation);

    }

    // Pitch of what comes in, by how fast the source nears the ear and the ear leaves the source; an ear that outruns the sound hears none.
    public static double Doppler(double nearing, double leaving, double soundSpeed) {

        const double Least = 0.4;
        const double Most = 2.5;

        if (leaving >= soundSpeed) {

            return 0;

        }

        // At the speed of sound itself all of it arrives at once.
        return nearing >= soundSpeed ? Most : Math.Clamp((soundSpeed - leaving) / (soundSpeed - nearing), Least, Most);

    }

    // Peak of the sonic boom of a blunt body at a distance (Carlson's simplified prediction), in decibels.
    public static double Boom(double mach, double length, double distance, double pressureThere, double pressureHere) {

        const double Reflection = 2;
        const double Shape = 0.04;

        var pressure = Reflection * Shape * Math.Sqrt(Math.Max(pressureThere * pressureHere, 0)) * Math.Pow(Math.Max(mach * mach - 1, 0.02), 0.125) * Math.Pow(length / Math.Max(distance, length), 0.75);

        return Decibels(pressure / HearingLimit);

    }

}
