using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Orbits;

// Where a track is closest to a body, or meets its air or ground: when, how far from its middle, and which of the two.
public readonly record struct TrackPass(double Time, double Distance, bool Meets);

// The way ahead of something that only falls, worked out once and then read off. States are in the root's frame.
public sealed class SpaceTrack {

    private const double Longest = 14 * 86_400;

    // Radians its flight may turn between two points of it, and most points for one step of the working out.
    private const double Turning = 0.03;
    private const int Finest = 40;

    // Metres over the ground at which a body with air is met.
    private const double Air = 120_000;

    // What it may be off by before it no longer is the way of a craft: metres a second, and metres with a share of the way out.
    private const double Fast = 0.05;
    private const double Off = 500;
    private const double OffShare = 1e-6;

    private readonly CelestialSystem _system;

    private readonly List<StateVector> _states = [];
    private readonly List<double> _times = [];

    private readonly double3[][] _seen;
    private readonly TrackPass?[] _passes;

    public SpaceTrack(CelestialSystem system, in StateVector state, double time) {

        _system = system;
        _seen = new double3[system.Bodies.Length][];
        _passes = new TrackPass?[system.Bodies.Length];

        Run(state, time);
        FindPasses();

        for (var b = 0; b < _seen.Length; b++) {

            _seen[b] = new double3[_times.Count];

            for (var i = 0; i < _times.Count; i++) {

                _seen[b][i] = _states[i].Position - system.StateAt(b, _times[i]).Position;

            }

        }

    }

    public double Start => _times[0];

    public double End => _times[^1];

    public IReadOnlyList<double> Times => _times;

    // Its points as seen from a body.
    public ReadOnlySpan<double3> From(int body) => _seen[body];

    // The first time it comes by a body after its start, or null.
    public TrackPass? Pass(int body) => _passes[body];

    // The first of its points after a time.
    public int After(double time) {

        var index = _times.BinarySearch(time);

        return index < 0 ? ~index : index + 1;

    }

    public StateVector At(double time) {

        var next = Math.Clamp(After(time), 1, _times.Count - 1);

        return Between(_states[next - 1], _states[next], _times[next - 1], _times[next], Math.Clamp(time, Start, End));

    }

    // Whether a craft is still on it.
    public bool Holds(in StateVector state, double time) {

        if (time < Start || time > End) {

            return false;

        }

        var there = At(time);

        return (there.Velocity - state.Velocity).Length() < Fast && (there.Position - state.Position).Length() < Off + state.Position.Length() * OffShare;

    }

    private void Run(in StateVector state, double time) {

        var about = _system.DominantBodyAt(state.Position, time).Index;
        var way = state.Position - _system.StateAt(about, time).Position;
        var turned = 0.0;

        _states.Add(state);
        _times.Add(time);

        SpacePath.Advance(_system, state, time, time + Longest, (next, at) => {

            Fill(next, at);

            var seen = next.Position - _system.StateAt(about, at).Position;

            turned += Math.Atan2(double3.Cross(way, seen).Length(), double3.Dot(way, seen));
            way = seen;

            // Once round is all there is to see.
            return turned < 2 * Math.PI && !Under(next, at);

        });

    }

    private bool Under(in StateVector state, double time) {

        foreach (var body in _system.Bodies) {

            if ((state.Position - _system.StateAt(body.Index, time).Position).Length() < body.Radius) {

                return true;

            }

        }

        return false;

    }

    private void Fill(in StateVector next, double at) {

        var (last, from) = (_states[^1], _times[^1]);
        var bend = 0.0;

        foreach (var body in _system.Bodies) {

            var one = SpacePath.From(_system, body, last, from).Velocity;
            var two = SpacePath.From(_system, body, next, at).Velocity;

            bend = Math.Max(bend, Math.Atan2(double3.Cross(one, two).Length(), double3.Dot(one, two)));

        }

        var count = Math.Clamp((int)Math.Ceiling(bend / Turning), 1, Finest);
        var (way, start) = (last, from);

        for (var i = 1; i < count; i++) {

            var middle = from + (at - from) * i / count;

            way = SpacePath.Advance(_system, way, start, middle);
            start = middle;
            _states.Add(way);
            _times.Add(middle);

        }

        _states.Add(next);
        _times.Add(at);

    }

    private void FindPasses() {

        foreach (var body in _system.Bodies) {

            var limit = body.Radius + (body.HasAtmosphere ? Air : 0);
            var near = body.IsRoot ? double.PositiveInfinity : body.SphereOfInfluence;

            for (var i = 1; i < _times.Count; i++) {

                var (before, after) = (Seen(body, _times[i - 1]), Seen(body, _times[i]));

                if (before.Position.Length() > limit && after.Position.Length() <= limit) {

                    var met = Halve(_times[i - 1], _times[i], t => Seen(body, t).Position.Length() > limit);

                    _passes[body.Index] = new TrackPass(met, limit, true);
                    Cut(met);

                    break;

                }

                if (Climb(before) >= 0 || Climb(after) < 0) {

                    continue;

                }

                var time = Halve(_times[i - 1], _times[i], t => Climb(Seen(body, t)) < 0);
                var distance = Seen(body, time).Position.Length();

                if (distance < near) {

                    _passes[body.Index] = new TrackPass(time, distance, false);

                    break;

                }

            }

        }

        // What another body would have been passed by after the track has ended does not come about.
        for (var b = 0; b < _passes.Length; b++) {

            _passes[b] = _passes[b] is { } pass && pass.Time > End ? null : _passes[b];

        }

    }

    private void Cut(double time) {

        var state = At(time);
        var from = Math.Max(_times.FindIndex(t => t >= time), 1);

        _states.RemoveRange(from, _states.Count - from);
        _times.RemoveRange(from, _times.Count - from);
        _states.Add(state);
        _times.Add(time);

    }

    private StateVector Seen(CelestialBody body, double time) => SpacePath.From(_system, body, At(time), time);

    private static double Climb(in StateVector seen) => double3.Dot(seen.Position, seen.Velocity);

    // The end of the time from `from` on in which something holds.
    private static double Halve(double from, double to, Func<double, bool> holds) {

        for (var i = 0; i < 40; i++) {

            var middle = (from + to) / 2;

            (from, to) = holds(middle) ? (middle, to) : (from, middle);

        }

        return to;

    }

    // The cubic that has both ends' places and speeds.
    private static StateVector Between(in StateVector one, in StateVector two, double from, double to, double time) {

        var span = to - from;

        if (span <= 0) {

            return two;

        }

        var s = (time - from) / span;
        var gap = two.Position - one.Position;
        var a = one.Velocity * span;
        var b = two.Velocity * span;
        var second = gap * 3 - a * 2 - b;
        var third = a + b - gap * 2;

        return new StateVector(one.Position + (a + (second + third * s) * s) * s, (a + (second * 2 + third * (3 * s)) * s) / span);

    }

}
