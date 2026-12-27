using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Orbits;

// Ways past the Moon that use its pull: round it and home, out to a far orbit, and back from there.
public static class FlybyWay {

    private const double Day = 86_400;

    // Metres from the Moon a pass has to come within, and those and the seconds of miss that are as good as none.
    private const double Near = 1.6e8;
    private const double NearFar = 4.0e7;
    private const double Fine = 300;
    private const double Prompt = 5;

    private const double Deep = 0.1;

    // Metres of miss at the planet, which grow a thousandfold on the way there.
    private const double FineHome = 500;

    // How a state passes the Moon if left alone; null if it does not.
    public static (StateVector Seen, double Time)? Pass(CelestialSystem system, CelestialBody moon, in StateVector state, double time) {

        // From an orbit about it, however far, only a fall counts.
        var within = SpacePath.From(system, moon, state, time).Position.Length() < Near ? NearFar : Near;

        return SpacePath.Closest(system, moon, state, time, 12 * Day, within) is { } closest ? (SpacePath.From(system, moon, closest.State, closest.Time), closest.Time) : null;

    }

    // The normal of a way round the Moon against its own way round the planet, in the same plane.
    public static double3 Against(CelestialSystem system, CelestialBody moon, double time) {

        var place = system.RelativeState(moon, time);

        return double3.Normalize(double3.Cross(place.Velocity, place.Position));

    }

    // Metres by which a pass misses a radius, and those by which it leans out of a plane, unless it may. Both go evenly through a pass over the middle.
    private static (double Off, double Lean) Miss(CelestialBody moon, in StateVector seen, double radius, double3 normal, bool leans = false) {

        var mu = moon.GravitationalParameter;
        var nearest = seen.Position.Length();
        var energy = seen.Velocity.LengthSquared() - 2 * mu / nearest;
        var turning = double3.Cross(seen.Position, seen.Velocity);
        var wanted = Math.Sqrt(Math.Max(radius * radius * energy + 2 * mu * radius, mu * radius));
        var way = double3.Normalize(seen.Position);
        var cosine = 1 / Math.Max(1 + nearest * energy / mu, 1);
        var towards = way * cosine + double3.Normalize(double3.Cross(turning, way)) * Math.Sqrt(1 - cosine * cosine);
        var lean = double3.Normalize(double3.Cross(normal, towards));

        var round = double3.Dot(turning, normal);

        if (leans) {

            round = turning.Length() * Math.Sign(round);

        }

        return ((round - wanted) * wanted / (radius * energy + mu), double3.Dot(turning, lean) / wanted * radius);

    }

    // The burn after which a craft passes the Moon at a radius and a time, against its way round. With `slide`, out of an orbit, the moment it lights is free and the plane it passes in is not worth a push yet.
    public static Burn? Reach(CelestialSystem system, CelestialBody moon, CelestialBody about, StateVector state, double time, Push push, Burn guess, double radius, double arrive, bool slide) {

        return Solve(guess, time, slide, burn => {

            var (after, end) = burn.Fly(system, about, state, time, push);

            if (Pass(system, moon, after, end) is not { } pass) {

                return null;

            }

            var (off, lean) = Miss(moon, pass.Seen, radius, Against(system, moon, pass.Time), slide);

            return slide ? [off / Fine, (pass.Time - arrive) / Prompt] : [off / Fine, lean / Fine, (pass.Time - arrive) / Prompt];

        });

    }

    // The burn after which a craft passes the far side of the Moon at a radius and falls back to the planet with no other, to pass it at a radius too.
    public static Burn? Return(CelestialSystem system, CelestialBody moon, CelestialBody about, StateVector state, double time, Push push, Burn guess, double radius, double home, bool slide) {

        return Solve(guess, time, slide, burn => {

            var (after, end) = burn.Fly(system, about, state, time, push);

            if (Pass(system, moon, after, end) is not { } pass) {

                return null;

            }

            var normal = Against(system, moon, pass.Time);
            var (off, lean) = Miss(moon, pass.Seen, radius, normal, slide);

            if (Perigee(system, moon, pass) is not { } back) {

                return null;

            }

            var low = HomeMiss(back.State, home, -normal) / FineHome;

            return slide ? [off / Fine, low] : [off / Fine, lean / Fine, low];

        });

    }

    // Where a craft that passes the Moon comes closest to the planet after it, and when.
    public static (StateVector State, double Time)? Perigee(CelestialSystem system, CelestialBody moon, in (StateVector Seen, double Time) pass) {

        // Through the middle of the Moon it would never come out again.
        if (pass.Seen.Position.Length() < moon.Radius * Deep) {

            return null;

        }

        var frame = system.StateAt(moon.Index, pass.Time);

        return SpacePath.Closest(system, system.Root, new StateVector(pass.Seen.Position + frame.Position, pass.Seen.Velocity + frame.Velocity), pass.Time, 14 * Day, 3.0e8);

    }

    // Counted from the other side of the planet as less than nothing, so that a way there leads through to this one.
    private static double HomeMiss(in StateVector back, double home, double3 normal) => back.Position.Length() * Math.Sign(double3.Dot(double3.Cross(back.Position, back.Velocity), normal)) - home;

    // A burn close to the Moon after which a craft falls to the planet, passing it at a radius and a time.
    public static Burn? Home(CelestialSystem system, CelestialBody moon, StateVector state, double time, Push push, Burn guess, double home, double arrive) {

        var normal = -Against(system, moon, guess.Start);

        double[]? Off(double[] at) {

            var (after, end) = new Burn(guess.Start, new double3(at[0], guess.Speed.Y, at[1])).Fly(system, moon, state, time, push);

            return SpacePath.Closest(system, system.Root, after, end, 14 * Day, 3.0e8) is { } back ? [HomeMiss(back.State, home, normal) / FineHome, (back.Time - arrive) / 10] : null;

        }

        return Root.Find(Off, [guess.Speed.X, guess.Speed.Z], [0.01, 0.01], [30, 30], 60) is { } found ? new Burn(guess.Start, new double3(found[0], guess.Speed.Y, found[1])) : null;

    }

    // The best first guess at a burn in the plane of the flight: every way round, at speeds up to one, whichever leads closest to what is wanted.
    public static Burn Scan(CelestialSystem system, CelestialBody about, StateVector state, double time, double start, double most, Func<StateVector, double, double> miss) {

        const int Ways = 20;
        const int Speeds = 6;

        var there = SpacePath.Advance(system, state, time, start);
        var best = new Burn(start, default);
        var least = miss(there, start);

        for (var way = 0; way < Ways; way++) {

            var (sine, cosine) = Math.SinCos(2 * Math.PI * way / Ways);

            for (var part = 1; part <= Speeds; part++) {

                Try(new Burn(start, new double3(cosine, 0, sine) * (most * part / Speeds)));

            }

        }

        // Then ever closer round the best of them.
        for (var step = most / Speeds; step > most / 2_000;) {

            var from = best;

            for (var way = 0; way < 8; way++) {

                var (sine, cosine) = Math.SinCos(Math.PI * way / 4);

                Try(new Burn(start, from.Speed + new double3(cosine, 0, sine) * step));

            }

            step = best == from ? step / 2 : step;

        }

        return best;

        void Try(Burn burn) {

            var (after, end) = burn.Fly(system, about, there, start, new Push(0, 0, 1));
            var off = miss(after, end);

            if (off < least) {

                (best, least) = (burn, off);

            }

        }

    }

    // How far off a pass is as one figure, in metres, a second counting for as much as a metre a second would make of it.
    public static double Wrong(CelestialSystem system, CelestialBody moon, in StateVector state, double time, double radius, double arrive, double worth) {

        if (Pass(system, moon, state, time) is not { } pass) {

            return double.PositiveInfinity;

        }

        var (off, lean) = Miss(moon, pass.Seen, radius, Against(system, moon, pass.Time));

        return Math.Abs(off) + Math.Abs(lean) + Math.Abs(pass.Time - arrive) * worth;

    }

    // The way round the Moon and home that needs no push after the first, were it flown in the Moon's own plane: where over the planet it starts out at a radius and a time, and when it gets to the Moon.
    public static (double3 Start, double Speed, double Arrive)? Free(CelestialSystem system, CelestialBody moon, double time, double low, double radius, double home) {

        // Hours it takes there or thereabouts, radians from straight opposite, and twice the energy in m^2/s^2.
        const double About = 90 * 3600;
        const int Tries = 7;

        var mu = system.Root.GravitationalParameter;
        var normal = -Against(system, moon, time + About);
        var ahead = double3.Normalize(system.StateAt(moon.Index, time + About).Position);

        StateVector At(double turn, double energy) {

            var up = doubleQuat.CreateFromAxisAngle(normal, turn - Math.PI) * ahead;

            return new StateVector(up * low, double3.Cross(normal, up) * Math.Sqrt(energy + 2 * mu / low));

        }

        double[]? Off(double[] at) {

            return Pass(system, moon, At(at[0], at[1]), time) is { } pass && Perigee(system, moon, pass) is { } back ? [Miss(moon, pass.Seen, radius, -normal).Off / Fine, HomeMiss(back.State, home, normal) / FineHome] : null;

        }

        var (best, least) = (new double[2], double.PositiveInfinity);

        for (var i = 0; i < Tries; i++) {

            for (var j = 0; j < Tries; j++) {

                double[] at = [-0.05 + 0.05 * i, -2.15e6 + 1.0e5 * j];

                if (Off(at) is { } off && off[0] * off[0] + off[1] * off[1] is var size && size < least) {

                    (best, least) = (at, size);

                }

            }

        }

        if (Root.Find(Off, best, [1e-7, 1], [0.05, 5e4], 40) is not { } found) {

            return null;

        }

        var start = At(found[0], found[1]);

        return (double3.Normalize(start.Position), start.Velocity.Length(), Pass(system, moon, start, time)!.Value.Time);

    }

    private const double Look = 10;

    // Out of a low orbit into one of a period with its low point under a place in the sky, or as near to it as one time round allows.
    public static Burn? Raise(CelestialSystem system, StateVector state, double time, double from, double within, Push push, double period, double3 low) {

        var planet = system.Root;
        var mu = planet.GravitationalParameter;
        var axis = Math.Cbrt(mu * Math.Pow(period / (2 * Math.PI), 2));
        var there = double3.Normalize(Level(state, low));
        var best = default(Burn);
        var least = double.PositiveInfinity;

        for (var t = from; t < from + within; t += Look) {

            var seen = system.Propagator.Propagate(state, mu, t - time);
            var speed = seen.Velocity.Length();
            var more = Math.Sqrt(mu * (2 / seen.Position.Length() - 1 / axis)) - speed;
            var fast = seen.Velocity * ((speed + more) / speed);
            var bend = double3.Cross(fast, double3.Cross(seen.Position, fast)) / mu - double3.Normalize(seen.Position);
            var off = -double3.Dot(double3.Normalize(bend), there);

            if (off < least) {

                (best, least) = (new Burn(t, new double3(more, 0, 0)), off);

            }

        }

        return Spread(system, planet, state, time, push, best);

    }

    // Out of an orbit to where the Moon will be: the burn, done at once, at the place within a time that asks the least speed.
    public static Burn? Leave(CelestialSystem system, CelestialBody moon, StateVector state, double time, double from, double within, double arrive) {

        // As far as the plane it flies in goes; out of that a push is too dear down here.
        var target = Level(state, system.StateAt(moon.Index, arrive).Position);
        var mu = system.Root.GravitationalParameter;
        var best = (Burn?)null;
        var least = double.PositiveInfinity;
        var seen = SpacePath.Advance(system, state, time, from);

        for (var t = from; t < from + within; t += Look) {

            if (Lambert.Solve(seen.Position, target, arrive - t, mu, double3.Cross(seen.Position, seen.Velocity)) is { } found && (found.Leave - seen.Velocity).Length() is var speed && speed < least) {

                least = speed;
                best = new Burn(t, Burn.Turned(seen, found.Leave - seen.Velocity));

            }

            seen = SpacePath.Advance(system, seen, t, t + Look);

        }

        return best;

    }

    private static double3 Level(in StateVector state, double3 place) {

        var normal = double3.Normalize(double3.Cross(state.Position, state.Velocity));

        return place - normal * double3.Dot(place, normal);

    }

    // Engines this small push for a good part of the way round, so the same orbit takes more than them and another moment than a burn done at once.
    public static Burn? Spread(CelestialSystem system, CelestialBody about, StateVector state, double time, Push push, Burn once) {

        var mu = about.GravitationalParameter;
        var (goal, gone) = once.Fly(system, about, state, time, new Push(0, 0, 1));

        // Where its low point is, seen from the body, and the plane and the energy of the orbit.
        (double3 Low, double3 Normal, double Energy) Shape(StateVector there, double now) {

            var seen = SpacePath.From(system, about, there, now);
            var turning = double3.Cross(seen.Position, seen.Velocity);

            return (double3.Normalize(double3.Cross(seen.Velocity, turning) / mu - double3.Normalize(seen.Position)), double3.Normalize(turning), seen.Velocity.LengthSquared() / 2 - mu / seen.Position.Length());

        }

        var wanted = Shape(goal, gone);
        var speed = once.Speed.Length();
        var guess = new Burn(once.Start - push.Seconds(speed) / 2, new double3(once.Speed.X, once.Speed.Y, 0));

        return Solve(guess, time, true, burn => {

            var (after, end) = burn.Fly(system, about, state, time, push);
            var made = Shape(after, end);

            return [double3.Dot(double3.Cross(wanted.Low, made.Low), wanted.Normal) * 1e4, (made.Energy - wanted.Energy) / 200];

        });

    }

    private static Burn? Solve(Burn guess, double time, bool slide, Func<Burn, double[]?> miss) {

        if (!slide) {

            return Root.Find(at => miss(new Burn(guess.Start, new double3(at[0], at[1], at[2]))), [guess.Speed.X, guess.Speed.Y, guess.Speed.Z], [0.01, 0.01, 0.01], [25, 40, 40], 40) is { } right ? new Burn(guess.Start, new double3(right[0], right[1], right[2])) : null;

        }

        Burn At(double[] at) => new(guess.Start + at[0], new double3(at[1], guess.Speed.Y, guess.Speed.Z));

        return Root.Find(at => guess.Start + at[0] >= time ? miss(At(at)) : null, [0, guess.Speed.X], [0.5, 0.01], [120, 25], 40) is { } found ? At(found) : null;

    }

}
