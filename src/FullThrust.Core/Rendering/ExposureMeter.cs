namespace FullThrust.Core.Rendering;

// Meters a histogram of scene luminance, in cd/m2, the way a camera's evaluative meter does: it averages the middle of the weighted histogram, so neither deep shadow nor the sun and lamps decide the exposure.
public sealed class ExposureMeter {

    public const int Bins = 128;

    // Range of log2 luminance the histogram covers: starlit ground to the sun's disc.
    public const double MinimumLog = -16;
    public const double MaximumLog = 24;

    // Reflected-light meter calibration (ISO 2720).
    public const double MeterConstant = 12.5;

    // Shares of the weighted histogram left out below and above the band whose log average sets the level.
    public double LowPercentile { get; init; } = 0.2;

    public double HighPercentile { get; init; } = 0.9;

    // Whatever is bright over this share of the frame may sit at most this many stops above the metered level, so it keeps its detail however much black surrounds it.
    public double HighlightShare { get; init; } = 0.003;

    public double HighlightStops { get; init; } = 3.0;

    // A smaller light may go over by more, by this times the square of its halvings below that share: the moon and far lamps do not darken a night.
    public double HighlightBend { get; init; } = 0.4;

    // Nothing sunlit is brighter than this; flames count as no more, since they may glow white.
    public double WhiteLuminance { get; init; } = 5e4;

    // Only the sun is brighter than this, and it is left out: holding its detail would turn a sunset black.
    public double SunLuminance { get; init; } = 5e6;

    // Below this luminance a sample is black space; keep the share low enough that a distant planet past lunar range still meters on its disc.
    public double SubjectLuminance { get; init; } = 1e-3;

    public double SubjectShare { get; init; } = 0.0001;

    // Below this luminance the eye adapts only part of the way: each stop darker leaves the image this share of a stop darker, up to the cap, so moonlight reads as night rather than a dim day.
    public double DimLuminance { get; init; } = 1.0;

    public double DimShare { get; init; } = 0.15;

    public double DimStops { get; init; } = 1.25;

    // The tone curve shows the meter's grey darker than photographs do: by daylight the image is this many stops brighter, coming in between these luminances so dusk and night stay as they are.
    public double DayStops { get; init; } = 0.6;

    public double DuskLuminance { get; init; } = 30;

    public double DayLuminance { get; init; } = 1000;

    // 1 in space, where photographs are exposed for what is sunlit however dark the sea below: nothing is lifted, and a day's scene is taken for no darker than this luminance, EV 15.
    public double Aloft { get; set; }

    public double SunlitLuminance { get; init; } = 4096;

    // A frame metered above sunlit grey is full of something white, such as steam or cloud: each stop over leaves the image this share of a stop brighter, so it stays white.
    public double WhiteFrameLuminance { get; init; } = 6e3;

    public double WhiteFrameShare { get; init; } = 0.5;

    public static int Bin(double luminance) {

        if (!(luminance > 0)) {

            return 0;

        }

        var t = (Math.Log2(luminance) - MinimumLog) / (MaximumLog - MinimumLog);

        return Math.Clamp((int)(t * Bins), 0, Bins - 1);

    }

    public static double BinLog(int bin) => MinimumLog + (bin + 0.5) * (MaximumLog - MinimumLog) / Bins;

    // The scene luminance to expose for, from per-bin weights (centre and ground favoured) and plain per-bin sample counts.
    public double Meter(ReadOnlySpan<uint> weighted, ReadOnlySpan<uint> counts) {

        var subject = Bin(SubjectLuminance);
        var all = 0.0;
        var mean = 0.0;
        var subjects = 0.0;
        var total = 0.0;

        for (var b = 0; b < Bins; b++) {

            all += counts[b];
            mean += counts[b] * Math.Pow(2, BinLog(b));

            if (b >= subject) {

                subjects += counts[b];
                total += weighted[b];

            }

        }

        if (all <= 0) {

            return double.NaN;

        }

        if (subjects <= SubjectShare * all || total <= 0) {

            return Math.Max(mean / all, 1e-6);

        }

        var low = LowPercentile * total;
        var high = HighPercentile * total;
        var running = 0.0;
        var sum = 0.0;
        var share = 0.0;

        for (var b = subject; b < Bins; b++) {

            var start = running;

            running += weighted[b];

            var overlap = Math.Min(running, high) - Math.Max(start, low);

            if (overlap > 0) {

                sum += overlap * BinLog(b);
                share += overlap;

            }

        }

        var level = share > 0 ? sum / share : BinLog(Percentile(weighted, subject, 0.5));

        var highlight = HighlightLevel(counts, subject, all);

        // Daylight's extra stops may not lift highlights over their allowance.
        return Math.Pow(2, Math.Max(level, highlight + DayOffset(Math.Pow(2, highlight))));

    }

    // The lowest level that leaves no brightness over its allowance for the area at least that bright.
    private double HighlightLevel(ReadOnlySpan<uint> counts, int first, double all) {

        var white = Bin(WhiteLuminance);
        var above = 0.0;
        var level = double.NegativeInfinity;

        for (var b = Bin(SunLuminance); b >= first; b--) {

            above += counts[b];

            if (above <= 0) {

                continue;

            }

            var halvings = Math.Max(Math.Log2(HighlightShare * all / above), 0);

            level = Math.Max(level, BinLog(Math.Min(b, white)) - HighlightStops - HighlightBend * halvings * halvings);

        }

        return level;

    }

    // EV100 that renders the metered luminance at the meter's grey, less the stops the eye does not adapt in dim light or before a white scene and those that daylight is brightened by.
    public double TargetEv(double luminance) {

        return Math.Log2(luminance * 100 / MeterConstant) + DimOffset(luminance) - WhiteOffset(luminance) - DayOffset(luminance);

    }

    private double DimOffset(double luminance) => Math.Min(DimShare * Math.Max(Math.Log2(DimLuminance / luminance), 0), DimStops);

    private double WhiteOffset(double luminance) => WhiteFrameShare * Math.Max(Math.Log2(luminance / WhiteFrameLuminance), 0);

    private double DayOffset(double luminance) {

        var t = Math.Clamp(Math.Log2(luminance / DuskLuminance) / Math.Log2(DayLuminance / DuskLuminance), 0, 1);

        return double.Lerp(DayStops, -Math.Max(Math.Log2(SunlitLuminance / luminance), 0), Aloft) * t * t * (3 - 2 * t);

    }

    private static int Percentile(ReadOnlySpan<uint> histogram, int first, double percentile) {

        var total = 0.0;

        for (var b = first; b < Bins; b++) {

            total += histogram[b];

        }

        var target = percentile * total;
        var running = 0.0;

        for (var b = first; b < Bins; b++) {

            running += histogram[b];

            if (running >= target) {

                return b;

            }

        }

        return Bins - 1;

    }

}
