using Brutal.Numerics;

namespace FullThrust.Core.Atmosphere.Weather;

public enum LightningKind {

    CloudToGround,
    Intracloud,
    AnvilCrawler,

}

public readonly record struct LightningSegment {

    // Body-fixed coordinates (relative to planet centre, rotating with the planet so bolts never drift sideways).
    public double3 Start { get; init; }
    public double3 End { get; init; }

    public float Width { get; init; }
    public float Intensity { get; init; }
    public int BranchLevel { get; init; }
    public float Seed { get; init; }

    // Normalized propagation along the channel: 0 at origin in cloud, 1 at ground impact or branch tip.
    public float StartProgress { get; init; }
    public float EndProgress { get; init; }

}

public sealed class LightningBolt {

    public const int MaxSegments = 480;

    public LightningKind Kind { get; init; }
    public int BodyIndex { get; init; }

    public double StartTime { get; init; }
    public double Duration { get; init; }
    public double LeaderDuration { get; init; }
    public int StrokeCount { get; init; }
    public ulong Seed { get; init; }

    // Body-fixed anchors for cloud glow and ground impact.
    public double3 GlowOriginBody { get; init; }
    public double3 GroundImpactBody { get; init; }

    public float3 CoreColor { get; init; }
    public float3 CoronaColor { get; init; }

    public LightningSegment[] Segments { get; init; } = [];

    // Returns 0..1 overall flash brightness and leader propagation progress (0..1) for downward/outward strike animation.
    public float EvaluateFlash(double time, out float leaderProgress, out float branchFade) {

        var age = time - StartTime;

        if (age < 0 || age > Duration) {

            leaderProgress = 0;
            branchFade = 0;

            return 0;

        }

        leaderProgress = (float)Math.Clamp(age / Math.Max(LeaderDuration, 0.015), 0.0, 1.0);

        // Stepped leader descends visibly before triggering the blinding primary return stroke.
        if (age < LeaderDuration) {

            branchFade = 0.85f;

            return (float)(0.22 + 0.28 * leaderProgress);

        }

        var postLeader = age - LeaderDuration;
        var flash = 0.0;

        for (var stroke = 0; stroke < StrokeCount; stroke++) {

            var at = stroke * (0.07 + 0.06 * HashUnit(Seed, stroke + 17));
            var since = postLeader - at;

            if (since >= 0) {

                var peak = stroke == 0 ? 1.0 : 0.76 - 0.18 * (stroke - 1);
                var decay = stroke == 0 ? 0.042 : 0.028;

                flash = Math.Max(flash, peak * Math.Exp(-since / decay));

            }

        }

        var afterglow = 0.10 * Math.Exp(-postLeader / 0.14);

        // Thin side branches fade faster than the superheated main return trunk.
        branchFade = (float)Math.Exp(-postLeader / 0.085);

        return (float)Math.Clamp(Math.Max(flash, afterglow), 0.0, 1.0);

    }

    public float EvaluateFlash(double time) => EvaluateFlash(time, out _, out _);

    public static double HashUnit(ulong seed, int salt) {

        var h = seed * 0x9E3779B97F4A7C15ul ^ (ulong)salt * 0xBF58476D1CE4E5B9ul;

        h ^= h >> 30;
        h *= 0x94D049BB133111EBul;
        h ^= h >> 31;

        return (h >> 11) / (double)(1ul << 53);

    }

}

public sealed class LightningModel {

    public const int MaxBolts = 4;

    private readonly List<LightningBolt> _active = new(MaxBolts);

    public IReadOnlyList<LightningBolt> ActiveBolts => _active;

    public void Prune(double time) {

        for (var i = _active.Count - 1; i >= 0; i--) {

            var bolt = _active[i];

            if (time < bolt.StartTime || time > bolt.StartTime + bolt.Duration) {

                _active.RemoveAt(i);

            }

        }

    }

    public LightningBolt Spawn(double time, ulong seed, LightningKind kind, double3 startBody, double3 endBody, double3 upBody, int bodyIndex = 0) {

        Prune(time);

        if (_active.Count >= MaxBolts) {

            _active.RemoveAt(0);

        }

        var segments = new List<LightningSegment>(360);
        var state = seed ^ 0xA24BAED4963EE407ul;
        var span = (endBody - startBody).Length();
        var mainWidth = kind == LightningKind.CloudToGround ? 1.45f : 1.1f;

        BuildBranch(segments, startBody, endBody, upBody, span * 0.16, 6, mainWidth, 1.0f, 0, 0.0f, 1.0f, ref state);

        var strokes = 2 + (int)(NextUnit(ref state) * 2.9);
        var leaderDuration = kind == LightningKind.CloudToGround
            ? 0.055 + 0.035 * NextUnit(ref state)
            : 0.085 + 0.055 * NextUnit(ref state);

        var duration = leaderDuration + 0.36 + 0.30 * NextUnit(ref state);

        var coreColor = kind == LightningKind.AnvilCrawler
            ? new float3(0.92f, 0.90f, 1.0f)
            : new float3(0.90f, 0.95f, 1.0f);

        var coronaColor = kind == LightningKind.CloudToGround
            ? new float3(0.56f, 0.64f, 1.0f)
            : new float3(0.68f, 0.56f, 1.0f);

        var bolt = new LightningBolt {

            Kind = kind,
            BodyIndex = bodyIndex,

            StartTime = time,
            Duration = duration,
            LeaderDuration = leaderDuration,
            StrokeCount = strokes,
            Seed = seed,

            GlowOriginBody = kind == LightningKind.CloudToGround ? double3.Lerp(startBody, endBody, 0.25) : double3.Lerp(startBody, endBody, 0.5),
            GroundImpactBody = endBody,

            CoreColor = coreColor,
            CoronaColor = coronaColor,

            Segments = segments.ToArray(),

        };

        _active.Add(bolt);

        return bolt;

    }

    private static void BuildBranch(
        List<LightningSegment> output,
        double3 a,
        double3 b,
        double3 up,
        double jitterScale,
        int depth,
        float width,
        float intensity,
        int branchLevel,
        float p0,
        float p1,
        ref ulong state) {

        if (output.Count >= LightningBolt.MaxSegments) {

            return;

        }

        if (depth <= 0) {

            output.Add(new LightningSegment {

                Start = a,
                End = b,

                Width = width,
                Intensity = intensity,
                BranchLevel = branchLevel,
                Seed = (float)(NextUnit(ref state) * 100.0),

                StartProgress = p0,
                EndProgress = p1,

            });

            return;

        }

        var dir = b - a;
        var length = dir.Length();

        if (length < 1e-3) {

            return;

        }

        var axis = dir / length;
        var refAxis = Math.Abs(double3.Dot(axis, up)) < 0.9 ? up : new double3(1, 0, 0);
        var sideA = double3.Normalize(double3.Cross(axis, refAxis));
        var sideB = double3.Cross(axis, sideA);

        var ox = (NextUnit(ref state) * 2.0 - 1.0) * jitterScale;
        var oy = (NextUnit(ref state) * 2.0 - 1.0) * jitterScale;
        var along = 0.42 + 0.16 * NextUnit(ref state);
        var mid = a + dir * along + sideA * ox + sideB * oy;
        var pMid = p0 + (p1 - p0) * (float)along;

        BuildBranch(output, a, mid, up, jitterScale * 0.56, depth - 1, width, intensity, branchLevel, p0, pMid, ref state);
        BuildBranch(output, mid, b, up, jitterScale * 0.56, depth - 1, width * 0.96f, intensity, branchLevel, pMid, p1, ref state);

        if (branchLevel < 3 && depth >= 2 && output.Count < LightningBolt.MaxSegments - 24) {

            var chance = branchLevel == 0 ? 0.52 : branchLevel == 1 ? 0.36 : 0.22;

            if (NextUnit(ref state) < chance) {

                var angle = NextUnit(ref state) * Math.Tau;
                var spread = 0.28 + 0.48 * NextUnit(ref state);
                var forkDir = double3.Normalize(axis * 0.8 + (sideA * Math.Cos(angle) + sideB * Math.Sin(angle)) * spread);
                var forkLen = length * (0.36 + 0.42 * NextUnit(ref state));
                var forkEnd = mid + forkDir * forkLen;
                var forkEndProgress = Math.Min(pMid + (p1 - pMid) * 0.85f, 1.0f);

                BuildBranch(output, mid, forkEnd, up, jitterScale * 0.46, Math.Max(depth - 2, 1), width * 0.48f, intensity * 0.56f, branchLevel + 1, pMid, forkEndProgress, ref state);

            }

        }

    }

    private static double NextUnit(ref ulong state) {

        state += 0x9E3779B97F4A7C15ul;

        var z = state;

        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
        z ^= z >> 31;

        return (z >> 11) / (double)(1ul << 53);

    }

}
