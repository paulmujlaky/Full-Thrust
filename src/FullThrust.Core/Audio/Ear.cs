using FullThrust.Core.Effects;

namespace FullThrust.Core.Audio;

// Fits a world from birdsong to a launch into what speakers can do. The loudest sound sets the scale, and the quiet ones sink under it.
public sealed class Ear {

    // Quieter than this it is not worth playing.
    public const double Inaudible = -62;

    // Decibels a second it opens up again by after something loud, and seconds it takes to shut.
    private const double Recovery = 14;
    private const double Attack = 0.06;

    private const double Quiet = 40;

    // How much of what a sound lacks to the loudest it is turned down by.
    private const double Contrast = 0.6;

    // Loudness out of the speakers, against their full scale, by that of the loudest sound.
    private static readonly FloatCurve Scale = new((20, -42), (45, -34), (70, -28), (100, -21), (130, -15), (155, -11));

    // Of all that is heard, in decibels.
    public double Loudness { get; private set; } = Quiet;

    // 0 in quiet to 1 beside a launch.
    public double Strain => Math.Clamp((Loudness - 85) / 60, 0, 1);

    // A bang is heard at once, before there is time to flinch.
    public void Startle(double level) => Loudness = Math.Max(Loudness, level);

    public void Update(double level, double seconds) {

        level = Math.Max(level, Quiet);
        Loudness = level > Loudness ? level + (Loudness - level) * Math.Exp(-seconds / Attack) : Math.Max(level, Loudness - Recovery * seconds);

    }

    public double Hear(double level) => Scale.Evaluate((float)Loudness) - Math.Max(Loudness - level, 0) * Contrast;

}
