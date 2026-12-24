using Brutal.Numerics;

namespace FullThrust.Core.Atmosphere.Weather;

public readonly record struct LightningSegment {

    // On the turning body, from its centre.
    public double3 Start { get; init; }
    public double3 End { get; init; }

    public float Width { get; init; }
    public float Brightness { get; init; }

    // 0 for the main channel, 1 and 2 for its forks.
    public int Fork { get; init; }

    // How far the leader has grown when it reaches each end, 0 to 1.
    public float StartProgress { get; init; }
    public float EndProgress { get; init; }

}

// A point of the simplified channel that lights the cloud round it.
public readonly record struct LightningKnot(double3 Position, float Progress, bool StartsFork);

// One flash: a leader feels its way out of the cloud, then strokes run back along the channel it made.
public sealed class LightningFlash {

    public const int MaxSegments = 400;
    public const int MaxKnots = 12;

    private const int TrunkSteps = 64;
    private const int TrunkKnots = 6;
    private const int ForkCount = 7;
    private const int ForkSteps = 16;
    private const int TwigSteps = 8;

    private const double GroundLeaderSpeed = 2e5;
    private const double CloudLeaderSpeed = 1e5;

    private readonly double[] _strokes;
    private readonly double _leaderSeconds;

    // up at the start; a flash between clouds spreads through the level charge layers rather than wandering up and down.
    public LightningFlash(double time, ulong seed, double3 start, double3 end, double3 up, bool reachesGround) {

        var random = new Random((int)(seed ^ (seed >> 32)));
        var length = (end - start).Length();

        Time = time;
        Seed = (float)random.NextDouble();
        ReachesGround = reachesGround;

        _leaderSeconds = Math.Clamp(length / (reachesGround ? GroundLeaderSpeed : CloudLeaderSpeed), 0.02, 0.5);
        _strokes = new double[1 + random.Next(1, 5)];

        // Strokes follow each other some sixty milliseconds apart.
        for (var i = 1; i < _strokes.Length; i++) {

            _strokes[i] = _strokes[i - 1] + 0.035 + 0.06 * random.NextDouble();

        }

        var wander = reachesGround ? 1.0 : 0.3;
        var trunk = Channel(random, start, end, up, TrunkSteps, 0.15, wander);
        var segments = new List<LightningSegment>(MaxSegments);
        var forks = new List<(double3 Start, double3 Middle, double3 End, float From, float To, double Length)>();

        Append(segments, trunk, 0, 1, 1.3f, 1, 0);

        for (var i = 0; i < ForkCount; i++) {

            var at = 4 + (int)((TrunkSteps - 16) * (i + random.NextDouble()) / ForkCount);
            var along = double3.Normalize(trunk[Math.Min(at + 6, TrunkSteps)] - trunk[at]);
            var reach = length * (0.1 + 0.22 * random.NextDouble()) * (1 - 0.5 * at / TrunkSteps);
            var tip = trunk[at] + Aside(random, along, up, wander) * reach;
            var fork = Channel(random, trunk[at], tip, up, ForkSteps, 0.17, wander);

            var from = at / (float)TrunkSteps;
            var to = Math.Min(from + (float)(reach / length), 1);

            Append(segments, fork, from, to, 0.6f, 0.5f, 1);
            forks.Add((trunk[at], fork[ForkSteps / 2], tip, from, to, reach));

            var node = ForkSteps / 2 + random.Next(4);
            var outward = double3.Normalize(tip - trunk[at]);
            var twig = Channel(random, fork[node], fork[node] + Aside(random, outward, up, wander) * reach * 0.4, up, TwigSteps, 0.17, wander);

            Append(segments, twig, float.Lerp(from, to, 0.6f), to, 0.35f, 0.25f, 2);

        }

        Segments = [.. segments];
        Knots = Simplify(trunk, forks);

    }

    public double Time { get; }
    public float Seed { get; }
    public bool ReachesGround { get; }

    public double Duration => _leaderSeconds + _strokes[^1] + 0.35;

    public LightningSegment[] Segments { get; }
    public LightningKnot[] Knots { get; }

    // How far the leader has grown at a time, 0 to 1.
    public float Leader(double time) => (float)Math.Clamp((time - Time) / _leaderSeconds, 0, 1);

    // The latest stroke, or 0 while the leader still grows.
    public int Stroke(double time) {

        var latest = 0;

        for (var i = 0; i < _strokes.Length; i++) {

            latest = time - Time - _leaderSeconds >= _strokes[i] ? i : latest;

        }

        return latest;

    }

    // Light of the whole flash, 1 at the peak of its first stroke. Forks carry only the first stroke.
    public float Brightness(double time, bool fork = false) {

        var age = time - Time;

        if (age < 0 || age > Duration) {

            return 0;

        }

        if (age < _leaderSeconds) {

            return 0.05f + 0.1f * Leader(time);

        }

        var since = age - _leaderSeconds;
        var light = 0.0;

        for (var i = 0; i < (fork ? 1 : _strokes.Length); i++) {

            if (since >= _strokes[i]) {

                light += (i == 0 ? 1 : 0.6) * Math.Exp(-(since - _strokes[i]) / 0.035);

            }

        }

        return (float)Math.Min(light, 1);

    }

    private static double3 Aside(Random random, double3 along, double3 up, double wander) {

        var side = Side(random, along);
        var direction = along + side * (0.5 + 0.7 * random.NextDouble());

        return double3.Normalize(direction - up * (double3.Dot(direction, up) * (1 - wander)));

    }

    private static double3 Side(Random random, double3 along) {

        var a = double3.Normalize(double3.Cross(along, Math.Abs(along.Y) < 0.9 ? double3.UnitY : double3.UnitX));
        var angle = random.NextDouble() * Math.Tau;

        return a * Math.Cos(angle) + double3.Cross(along, a) * Math.Sin(angle);

    }

    // Midpoint displacement; steps is a power of two.
    private static double3[] Channel(Random random, double3 start, double3 end, double3 up, int steps, double roughness, double wander) {

        var points = new double3[steps + 1];

        points[0] = start;
        points[steps] = end;

        for (var stride = steps; stride > 1; stride /= 2) {

            for (var i = 0; i < steps; i += stride) {

                var span = points[i + stride] - points[i];
                var length = span.Length();
                var shift = Side(random, span / length) * (length * roughness * (0.4 + 1.2 * random.NextDouble()));

                points[i + stride / 2] = (points[i] + points[i + stride]) * 0.5 + shift - up * (double3.Dot(shift, up) * (1 - wander));

            }

        }

        return points;

    }

    private static void Append(List<LightningSegment> segments, double3[] points, float from, float to, float width, float brightness, int fork) {

        var steps = points.Length - 1;

        for (var i = 0; i < steps; i++) {

            segments.Add(new LightningSegment {

                Start = points[i],
                End = points[i + 1],

                Width = width * (1 - 0.4f * i / steps),
                Brightness = brightness,
                Fork = fork,

                StartProgress = float.Lerp(from, to, i / (float)steps),
                EndProgress = float.Lerp(from, to, (i + 1) / (float)steps),

            });

        }

    }

    // The trunk at even steps, then its two longest forks.
    private static LightningKnot[] Simplify(double3[] trunk, List<(double3 Start, double3 Middle, double3 End, float From, float To, double Length)> forks) {

        var knots = new List<LightningKnot>(MaxKnots);

        for (var i = 0; i < TrunkKnots; i++) {

            var at = i * TrunkSteps / (TrunkKnots - 1);

            knots.Add(new LightningKnot(trunk[at], at / (float)TrunkSteps, false));

        }

        foreach (var fork in forks.OrderByDescending(f => f.Length).Take((MaxKnots - TrunkKnots) / 3)) {

            knots.Add(new LightningKnot(fork.Start, fork.From, true));
            knots.Add(new LightningKnot(fork.Middle, (fork.From + fork.To) / 2, false));
            knots.Add(new LightningKnot(fork.End, fork.To, false));

        }

        return [.. knots];

    }

}
