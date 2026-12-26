namespace FullThrust.Core.Audio;

// How deep an exhaust roars. The wider the jet the deeper: many engines are deeper than one, and all of them deepen as they climb, where thin air lets the jet spread.
public static class ExhaustTone {

    // The bands engines are recorded in, and a tone in hertz that stands for each.
    public static readonly string[] Names = ["deep", "body", "edge"];
    public static readonly double[] Tones = [45, 210, 1300];

    // Decibels each band loses for every one that the thin air costs the whole: it takes the crackle first and leaves the rumble.
    private static readonly double[] Rarity = [0, 0.3, 0.8];

    // Jets are loudest at this many widths a second for each of their speed.
    private const double Strouhal = 0.025;

    // How fast a jet widens as the pressure round it falls, and by how much at most.
    private const double Spreading = 0.2;
    private const double Widest = 4;

    private const double SeaPressure = 101_325;

    // Decibels a recording is bent by at most, or it would no longer sound like one.
    private const double MostUp = 6;
    private const double MostDown = -14;

    // The tone it is loudest at.
    public static double Peak(double exhaustSpeed, double diameter, double engines, double pressure) {

        var spread = Math.Min(Math.Pow(SeaPressure / Math.Max(pressure, 1), Spreading), Widest);

        return Strouhal * exhaustSpeed / (Math.Max(diameter, 0.1) * Math.Sqrt(Math.Max(engines, 1)) * Math.Max(spread, 1));

    }

    // Decibels to turn a band of a recording by, that was made of an exhaust loudest at `recorded`, for one loudest at `peak`.
    public static double Shift(int band, double peak, double recorded) => Math.Clamp(Under(Tones[band], peak) - Under(Tones[band], recorded), MostDown, MostUp);

    // Decibels the air on the way changes a band by, for so many metres more than were on it when it was recorded.
    public static double Travel(double metres, double absorption) => Math.Min(-metres * absorption, MostUp);

    public static double Rarefied(int band, double thinness) => Rarity[band] * thinness;

    // How far a tone lies under the loudest.
    private static double Under(double tone, double peak) => -10 * Math.Log10((Math.Pow(tone / peak, -1.5) + Math.Pow(tone / peak, 1.2)) / 2);

}
