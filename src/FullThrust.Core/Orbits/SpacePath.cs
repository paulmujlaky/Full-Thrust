using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Orbits;

// The way of something that only falls, under every body at once. States are in the root's frame. Close to a body the pull of the others is left out, so that orbits there are plain conics.
public static class SpacePath {

    // Distances over which the pull of the others comes in: from the root, and from one of its children in shares of the child's sphere of influence.
    private const double RootNear = 5.0e7;
    private const double RootFar = 9.0e7;
    private const double ChildNear = 0.05;
    private const double ChildFar = 0.14;

    // Metres of error allowed a step, and the longest and shortest of them in seconds.
    private const double Tolerance = 0.02;
    private const double Longest = 7_200;
    private const double Shortest = 0.05;

    private static readonly double[] Nodes = [0, 2.0 / 27, 1.0 / 9, 1.0 / 6, 5.0 / 12, 0.5, 5.0 / 6, 1.0 / 6, 2.0 / 3, 1.0 / 3, 1, 0, 1];

    // Fehlberg's seventh-order pair, one row a stage.
    private static readonly double[][] Rows = [
        [],
        [2.0 / 27],
        [1.0 / 36, 1.0 / 12],
        [1.0 / 24, 0, 1.0 / 8],
        [5.0 / 12, 0, -25.0 / 16, 25.0 / 16],
        [1.0 / 20, 0, 0, 1.0 / 4, 1.0 / 5],
        [-25.0 / 108, 0, 0, 125.0 / 108, -65.0 / 27, 125.0 / 54],
        [31.0 / 300, 0, 0, 0, 61.0 / 225, -2.0 / 9, 13.0 / 900],
        [2, 0, 0, -53.0 / 6, 704.0 / 45, -107.0 / 9, 67.0 / 90, 3],
        [-91.0 / 108, 0, 0, 23.0 / 108, -976.0 / 135, 311.0 / 54, -19.0 / 60, 17.0 / 6, -1.0 / 12],
        [2383.0 / 4100, 0, 0, -341.0 / 164, 4496.0 / 1025, -301.0 / 82, 2133.0 / 4100, 45.0 / 82, 45.0 / 164, 18.0 / 41],
        [3.0 / 205, 0, 0, 0, 0, -6.0 / 41, -3.0 / 205, -3.0 / 41, 3.0 / 41, 6.0 / 41, 0],
        [-1777.0 / 4100, 0, 0, -341.0 / 164, 4496.0 / 1025, -289.0 / 82, 2193.0 / 4100, 51.0 / 82, 33.0 / 164, 12.0 / 41, 0, 1],
    ];

    private static readonly double[] Weights = [0, 0, 0, 0, 0, 34.0 / 105, 9.0 / 35, 9.0 / 35, 9.0 / 280, 9.0 / 280, 0, 41.0 / 840, 41.0 / 840];

    // Pull of everything at a place, as the root's frame has it.
    public static double3 Gravity(CelestialSystem system, double3 position, double time) {

        var root = system.Root;
        var distance = position.Length();
        var pull = position * (-root.GravitationalParameter / (distance * distance * distance));

        if (root.Children.Count == 0) {

            return pull;

        }

        var far = Rise(distance, RootNear, RootFar);

        foreach (var child in root.Children) {

            var place = system.StateAt(child.Index, time).Position;
            var from = position - place;
            var near = from.Length();
            var away = place.Length();

            if (near < child.SphereOfInfluence * ChildFar) {

                // The conic about the child, carried along with it, and as much of the root's tide as counts here.
                var carried = place * (-child.OrbitGravitationalParameter / (away * away * away));
                var tide = pull + place * (root.GravitationalParameter / (away * away * away));

                return from * (-child.GravitationalParameter / (near * near * near)) + carried + tide * Rise(near, child.SphereOfInfluence * ChildNear, child.SphereOfInfluence * ChildFar);

            }

            if (far > 0) {

                pull -= (from / (near * near * near) + place / (away * away * away)) * (child.GravitationalParameter * far);

            }

        }

        return pull;

    }

    // Whether an orbit never leaves where one body alone counts.
    public static bool Plain(CelestialBody body, in OrbitalElements orbit) => orbit.IsClosed && orbit.Apoapsis < (body.IsRoot ? RootNear : body.SphereOfInfluence * ChildNear);

    // Seconds in which something that falls, seen from a body, surely comes no nearer to it than a radius, whatever else pulls at it.
    public static double Clear(CelestialBody body, double radius, in StateVector seen) {

        var mu = body.GravitationalParameter;
        var distance = seen.Position.Length();
        var climb = double3.Dot(seen.Position, seen.Velocity) / distance;

        if (distance <= radius) {

            return 0;

        }

        // Straight down, as fast as it would be there.
        var clear = (distance - radius) / Fastest(mu, radius, distance, seen);

        if (climb > 0) {

            // Its climb lasts at least as long as the pull it feels now would take to stop it.
            clear = Math.Max(clear, climb * distance * distance / mu);

        }

        var near = body.IsRoot ? RootNear : body.SphereOfInfluence * ChildNear;
        var orbit = OrbitalElements.FromState(seen, mu);

        // Close in nothing else counts, and its conic goes by.
        if (distance < near && orbit.Periapsis > radius) {

            clear = Math.Max(clear, (near - distance) / Fastest(mu, orbit.Periapsis, distance, seen));

        }

        return clear;

    }

    private static double Fastest(double mu, double radius, double distance, in StateVector seen) => Math.Sqrt(Math.Max(seen.Velocity.LengthSquared() + 2 * mu * (1 / radius - 1 / distance), 1));

    // Where a state has got to by another time, forward or back. `visit` sees every step and may end it there by returning false.
    public static StateVector Advance(CelestialSystem system, in StateVector start, double from, double to, Func<StateVector, double, bool>? visit = null) {

        Span<double3> speeds = stackalloc double3[13];
        Span<double3> pulls = stackalloc double3[13];

        var state = start;
        var time = from;
        var way = Math.Sign(to - from);
        var step = Math.Min(Math.Abs(to - from), 60);

        while (Math.Abs(to - time) > 1e-9) {

            var remaining = Math.Abs(to - time);
            var h = Math.Min(step, remaining) * way;

            for (var s = 0; s < 13; s++) {

                var position = state.Position;
                var velocity = state.Velocity;

                for (var k = 0; k < s; k++) {

                    var share = Rows[s][k] * h;

                    if (share != 0) {

                        position += speeds[k] * share;
                        velocity += pulls[k] * share;

                    }

                }

                speeds[s] = velocity;
                pulls[s] = Gravity(system, position, time + Nodes[s] * h);

            }

            var wrong = Math.Max(Wrong(speeds), Wrong(pulls) * 100) * Math.Abs(h);
            var scale = wrong > 0 ? 0.85 * Math.Pow(Tolerance / wrong, 1.0 / 8) : 4;

            if (wrong > Tolerance && Math.Abs(h) > Shortest) {

                step = Math.Max(Math.Abs(h) * Math.Clamp(scale, 0.1, 0.9), Shortest);

                continue;

            }

            for (var s = 0; s < 13; s++) {

                state.Position += speeds[s] * (Weights[s] * h);
                state.Velocity += pulls[s] * (Weights[s] * h);

            }

            time += h;
            step = Math.Clamp(Math.Abs(h) * Math.Clamp(scale, 0.3, 4), Shortest, Longest);

            if (visit is not null && !visit(state, time)) {

                break;

            }

        }

        return state;

    }

    // The first time from now on that the state is closest to a body and no further off than `within`, or null if that takes longer than `most` seconds.
    public static (StateVector State, double Time)? Closest(CelestialSystem system, CelestialBody body, in StateVector start, double from, double most, double within = double.PositiveInfinity) {

        var last = (State: start, Time: from);
        var climb = Climb(system, body, start, from);
        var found = ((StateVector, double)?)null;

        Advance(system, start, from, from + most, (state, time) => {

            var next = Climb(system, body, state, time);

            if (climb < 0 && next >= 0 && From(system, body, state, time).Position.Length() < within) {

                found = Turn(system, body, last.State, last.Time, time);

                return false;

            }

            (last, climb) = ((state, time), next);

            return true;

        });

        return found;

    }

    // Between two times, one falling towards a body and one rising from it.
    private static (StateVector, double) Turn(CelestialSystem system, CelestialBody body, StateVector state, double falling, double rising) {

        var from = falling;
        var begin = state;

        for (var i = 0; i < 60 && rising - falling > 1e-3; i++) {

            var middle = (falling + rising) / 2;
            var there = Advance(system, begin, from, middle);

            if (Climb(system, body, there, middle) < 0) {

                (state, falling) = (there, middle);
                (begin, from) = (there, middle);

            } else {

                rising = middle;

            }

        }

        return (state, falling);

    }

    // Seen from a body.
    public static StateVector From(CelestialSystem system, CelestialBody body, in StateVector state, double time) {

        var frame = system.StateAt(body.Index, time);

        return new StateVector(state.Position - frame.Position, state.Velocity - frame.Velocity);

    }

    private static double Climb(CelestialSystem system, CelestialBody body, in StateVector state, double time) {

        var seen = From(system, body, state, time);

        return double3.Dot(seen.Position, seen.Velocity);

    }

    private static double Wrong(ReadOnlySpan<double3> stages) => ((stages[0] + stages[10] - stages[11] - stages[12]) * (41.0 / 840)).Length();

    private static double Rise(double value, double from, double to) {

        var share = Math.Clamp((value - from) / (to - from), 0, 1);

        return share * share * (3 - 2 * share);

    }

}
