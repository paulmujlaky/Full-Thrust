using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Orbits;

// What pushes a craft: newtons, kilograms a second and kilograms, and the most acceleration it is throttled to.
public readonly record struct Push(double Thrust, double Flow, double Mass, double Limit = double.PositiveInfinity) {

    // Seconds to gain a speed.
    public double Seconds(double speed) {

        var exhaust = Thrust / Flow;
        var free = Mass * Limit > Thrust ? double.PositiveInfinity : 0;

        if (double.IsFinite(Limit)) {

            free = Mass * Limit > Thrust ? exhaust * Math.Log(Mass * Limit / Thrust) : 0;

        }

        return speed <= free ? Mass * (1 - Math.Exp(-speed / exhaust)) / Flow : Math.Max(Mass - Thrust / Limit, 0) / Flow + (speed - free) / Limit;

    }

}

// A burn: when the engines light and the speed they give, along the flight about a body, along the orbit's normal, and outwards from both. The craft keeps to those directions as they turn.
public readonly record struct Burn(double Start, double3 Speed) {

    private const double Step = 4;

    // The directions a burn is given in, for a state seen from a body.
    public static (double3 Along, double3 Normal, double3 Out) Axes(in StateVector seen) {

        var along = double3.Normalize(seen.Velocity);
        var normal = double3.Normalize(double3.Cross(seen.Position, seen.Velocity));

        return (along, normal, double3.Cross(along, normal));

    }

    public static double3 Direction(in StateVector seen, double3 speed) {

        var (along, normal, away) = Axes(seen);

        return double3.NormalizeOrZero(along * speed.X + normal * speed.Y + away * speed.Z);

    }

    public static double3 Turned(in StateVector seen, double3 world) {

        var (along, normal, away) = Axes(seen);

        return new double3(double3.Dot(world, along), double3.Dot(world, normal), double3.Dot(world, away));

    }

    // The state as the engines go out again, and when that is.
    public (StateVector State, double Time) Fly(CelestialSystem system, CelestialBody body, in StateVector start, double time, in Push push) {

        var state = SpacePath.Advance(system, start, time, Start);
        var left = Speed.Length();
        var mass = push.Mass;
        var now = Start;
        var speed = Speed;

        if (push.Flow <= 0) {

            state.Velocity += Direction(SpacePath.From(system, body, state, now), speed) * left;

            return (state, now);

        }

        while (left > 1e-6) {

            var thrust = Math.Min(push.Thrust, push.Limit * mass);
            var flow = push.Flow * thrust / push.Thrust;
            var exhaust = push.Thrust / push.Flow;
            var h = Math.Min(Step, mass * (1 - Math.Exp(-left / exhaust)) / flow);
            var weight = mass;

            double3 Pull(double3 position, double3 velocity, double later) => SpacePath.Gravity(system, position, now + later) + Direction(SpacePath.From(system, body, new StateVector(position, velocity), now + later), speed) * (thrust / (weight - flow * later));

            var (p, v) = (state.Position, state.Velocity);
            var a1 = Pull(p, v, 0);
            var a2 = Pull(p + v * (h / 2), v + a1 * (h / 2), h / 2);
            var a3 = Pull(p + (v + a1 * (h / 2)) * (h / 2), v + a2 * (h / 2), h / 2);
            var a4 = Pull(p + (v + a2 * (h / 2)) * h, v + a3 * h, h);

            state.Position += v * h + (a1 + a2 + a3) * (h * h / 6);
            state.Velocity += (a1 + a2 * 2 + a3 * 2 + a4) * (h / 6);

            left -= exhaust * Math.Log(mass / (mass - flow * h));
            mass -= flow * h;
            now += h;

            if (h < 1e-6) {

                break;

            }

        }

        return (state, now);

    }

}
