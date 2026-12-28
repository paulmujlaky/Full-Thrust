using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Rendering;

// Where crests break, set so that the foam they leave covers on average what is seen of the sea in such a wind; without it the sea grows whiter the farther off it lies. One cascade breaks for all: the longest's texels print blots tens of metres wide.
public static class Whitecaps {

    // The cascade whose crests break; must match CapsCascade in ocean.glsl and ocean_assemble.comp.
    public const int Cascade = 1;

    // The least wind, in m/s, whose whitecaps are drawn one by one; must match CapsWind in ocean.glsl.
    public const double Calm = 4;

    // Seconds foam takes to fade to a third.
    private const double Lasts = 1.8;

    // Deviations of the Jacobian from its threshold to where a crest is white all over.
    private const double Soft = 0.35;

    // The threshold, in deviations below the mean, as constant, linear and square terms of -ln(mean foam); fitted to the cascade run through time, which SeaFoamTests repeats.
    private static readonly double3 Fit = new(0.663, 0.331, 0.0079);

    // Coverage of the open sea (Monahan and O'Muircheartaigh 1980); must match WhitecapCoverage in ocean.glsl.
    public static double Coverage(double wind) => Math.Min(3.84e-6 * Math.Pow(wind, 3.41), 0.35);

    // How much of the crests' foam lies in streaks behind them as well; must match StreakShare in ocean.glsl.
    public static double Streaks(double wind) => 0.5 * Noise.SmoothStep(7.5, 19, wind);

    // Share of foam left after so many seconds.
    public static double Kept(double seconds) => Math.Exp(-seconds / Lasts);

    // Share of the sea the crests whiten, which with their streaks makes up the coverage: a in (1 - a)(1 - streaks a) = 1 - coverage.
    public static double Share(double wind) {

        var both = 1 + Streaks(wind);

        return 2 * Coverage(wind) / (both + Math.Sqrt(both * both - 4 * Streaks(wind) * Coverage(wind)));

    }

    // The Jacobian below which crests of a cascade with these amplitudes break, and one over how far below it they are white all over; zero where none break.
    public static double2 Breaking(int size, double patch, ReadOnlySpan<float4> amplitudes, double choppiness, double wind) {

        var deviation = choppiness * Math.Sqrt(Steepness(size, patch, amplitudes));

        if (wind < Calm || deviation <= 0) {

            return default;

        }

        var rare = -Math.Log(Share(wind));

        return new double2(1 - (Fit.X + Fit.Y * rare + Fit.Z * rare * rare) * deviation, 1 / (Soft * deviation));

    }

    // Mean square slope the drawn amplitudes hold.
    private static double Steepness(int size, double patch, ReadOnlySpan<float4> amplitudes) {

        var sum = 0.0;

        for (var i = 0; i < amplitudes.Length; i++) {

            var x = i % size;
            var y = i / size;
            var kx = (x < size / 2 ? x : x - size) * Math.Tau / patch;
            var ky = (y < size / 2 ? y : y - size) * Math.Tau / patch;
            var a = amplitudes[i];

            sum += (kx * kx + ky * ky) * (a.X * a.X + a.Y * a.Y + a.Z * a.Z + a.W * a.W);

        }

        return sum;

    }

}
