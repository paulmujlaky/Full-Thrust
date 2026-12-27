using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Orbits;

namespace FullThrust.Core.Flight.Guidance;

// Out of the first orbit into one that takes about a day, lying so that a small push at its low point leads round the Moon and home.
public sealed class HighOrbitProgram : BurnProgram {

    // Seconds within which it finds its moment: one time round and some.
    private const double Round = 7_200;

    protected override CelestialBody About(GuideContext context) => context.System.Root;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var phase = context.Phase;
        var system = context.System;
        var (world, time) = (context.World, context.Time);
        var moon = Moon(context);
        var push = Engines(context);
        var from = guess?.Start ?? time + phase.Get("after", 600);
        var period = phase.Get("hours", 23.6) * 3600;
        var next = (guess?.Start ?? from + Round / 2) + period;

        if (FlybyWay.Free(system, moon, next, system.Root.Radius + phase.Get("low", 300_000), moon.Radius + phase.Get("height", 6.5e6), system.Root.Radius + phase.Get("perigee", 40_000)) is not { } free) {

            return null;

        }

        state.Arrive = free.Arrive;

        return FlybyWay.Raise(system, world, time, from, guess is null ? Round : Round / 6, push, period, free.Start);

    }

}

// From the low point of a high orbit on a way round the far side of the Moon that falls back to the planet by itself.
public sealed class FreeReturnProgram : BurnProgram {

    private const double Longest = 3 * 86_400;

    // Seconds either side of the low point within which it leaves.
    private const double Round = 300;

    protected override CelestialBody About(GuideContext context) => context.System.Root;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var phase = context.Phase;
        var system = context.System;
        var (world, time) = (context.World, context.Time);
        var moon = Moon(context);
        var push = Engines(context);
        var flyby = moon.Radius + phase.Get("height", 6.5e6);

        if (guess is null) {

            if (SpacePath.Closest(system, system.Root, world, time, Longest) is not { } low || FlybyWay.Free(system, moon, low.Time, low.State.Position.Length(), flyby, system.Root.Radius + phase.Get("perigee", 40_000)) is not { } free) {

                return null;

            }

            state.Arrive = free.Arrive;

            var along = new Burn(low.Time, new double3(free.Speed - low.State.Velocity.Length(), 0, 0));

            guess = FlybyWay.Spread(system, system.Root, world, time, push, along) ?? along;

            if (FlybyWay.Reach(system, moon, system.Root, world, time, push, guess.Value, flyby, state.Arrive, true) is { } found) {

                return found;

            }

            // Where the orbit lies too far from how it was meant to, by where the Moon will be instead.
            guess = FlybyWay.Leave(system, moon, world, time, low.Time - Round, 2 * Round, state.Arrive) is { } once ? FlybyWay.Spread(system, system.Root, world, time, push, once) ?? once : guess;

        }

        return FlybyWay.Reach(system, moon, system.Root, world, time, push, guess.Value, flyby, state.Arrive, true) ?? guess;

    }

}

// Out of the first orbit on a way that passes the Moon at a height and a time.
public sealed class ToFlybyProgram : BurnProgram {

    private const double Round = 7_200;

    protected override CelestialBody About(GuideContext context) => context.System.Root;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var phase = context.Phase;
        var system = context.System;
        var (world, time) = (context.World, context.Time);
        var moon = Moon(context);
        var push = Engines(context);

        if (guess is null) {

            var from = time + phase.Get("after", 600);

            state.Arrive = from + phase.Get("hours", 120) * 3600;
            guess = FlybyWay.Leave(system, moon, world, time, from, Round, state.Arrive) is { } once ? FlybyWay.Spread(system, system.Root, world, time, push, once) ?? once : null;

        }

        return guess is { } start ? FlybyWay.Reach(system, moon, system.Root, world, time, push, start, moon.Radius + phase.Get("height", 130_000), state.Arrive, true) ?? start : null;

    }

}

// Brings the way to a flyby into the Moon's own plane and to its height, and with it, if it is to fall home by itself, the height it comes home at.
public sealed class FlybyCorrectionProgram : BurnProgram {

    // Metres a second not worth the bother.
    private const double Least = 0.02;

    protected override CelestialBody About(GuideContext context) => context.System.Root;

    protected override double Hold(GuideContext context) => context.Vessel.Guide.Arrive - context.Phase.Get("hoursBefore", 24) * 3600 - context.Vessel.Guide.PhaseStart;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var phase = context.Phase;
        var system = context.System;
        var (world, time) = (context.World, context.Time);
        var moon = Moon(context);
        var engines = Engines(context);
        var flyby = moon.Radius + phase.Get("height", 130_000);
        var arrive = state.Arrive;

        // From further off by the time it was to get there first, as the way home only tells anything close by.
        Burn? Aim(Push push, Burn start) {

            var home = system.Root.Radius + phase.Get("perigee", 40_000);
            var free = phase.Get("free", 0) > 0;

            if (free && FlybyWay.Return(system, moon, system.Root, world, time, push, start, flyby, home, false) is { } back) {

                return back;

            }

            var there = FlybyWay.Reach(system, moon, system.Root, world, time, push, start, flyby, arrive, false);

            return free && there is { } near ? FlybyWay.Return(system, moon, system.Root, world, time, push, near, flyby, home, false) ?? there : there;

        }

        // Those the engine is lit for take their time.
        var lit = phase.Get("small", 1.5);

        if (guess is { } same && same.Speed.Length() > lit) {

            return Aim(engines, same) ?? same;

        }

        if (Aim(new Push(0, 0, 1), guess ?? new Burn(time + phase.Get("lead", 0) + 120, default)) is not { } found || found.Speed.Length() < Least) {

            return guess;

        }

        return found.Speed.Length() > lit ? Aim(engines, found) ?? found : found;

    }

}

// Goes by the Moon without a push, and looks ahead to home once it is past.
public sealed class FlybyProgram : GuideProgram {

    // Seconds past the closest point at which the way home counts.
    private const double Past = 1_800;
    private const double Longest = 14 * 86_400;

    public override bool Update(GuideContext context, ref GuideState state) {

        state.HasAttitude = true;
        state.Attitude = GuideMath.Attitude(double3.Normalize(context.Velocity), context.Up);
        state.Loose = true;
        state.Throttle = 0;
        state.Engines = 0;
        state.EventTime = state.Arrive + Past;
        state.Until = state.EventTime;
        context.Vessel.StageLit[context.Stage] &= !state.Engaged;

        if (context.Time < state.EventTime) {

            return false;

        }

        if (SpacePath.Closest(context.System, context.System.Root, context.World, context.Time, Longest) is { } home) {

            state.Arrive = home.Time;

        }

        return true;

    }

}

// Slows down behind the Moon, low over it, so as to swing out to a far orbit about it.
public sealed class FlybyOutProgram : BurnProgram {

    protected override CelestialBody About(GuideContext context) => Moon(context);

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var phase = context.Phase;
        var system = context.System;
        var (world, time) = (context.World, context.Time);
        var moon = Moon(context);
        var push = Engines(context);

        if (FlybyWay.Pass(system, moon, world, time) is not { } pass) {

            return guess;

        }

        if (guess is null) {

            state.Far = pass.Time + phase.Get("days", 7.9) * 86_400;

        }

        if (DistantOrbit.Join(system, moon, world, time, push, pass.Time, state.Far, phase.Get("size", 7e7)) is not { } join) {

            return guess;

        }

        state.Arrive = join.Time;

        return join.Burn;

    }

}

// Out there, takes on the speed that keeps it going round.
public sealed class DistantProgram : BurnProgram {

    // Metres a second it may be off by.
    private const double Fine = 0.05;

    // Seen from the planet, as beside the Moon it is so slow that the push would turn its way right round.
    protected override CelestialBody About(GuideContext context) => context.System.Root;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var system = context.System;
        var (world, time) = (context.World, context.Time);
        var moon = Moon(context);
        var phase = context.Phase;
        var push = Engines(context);
        var far = state.Far;
        var arrive = Math.Max(state.Arrive, time + phase.Get("lead", 0) + 120);
        var crossing = DistantOrbit.Crossing(system, moon, far, phase.Get("size", 7e7));
        var there = SpacePath.Advance(system, world, time, arrive);
        var speed = Burn.Turned(there, SpacePath.Advance(system, crossing, far, arrive).Velocity - there.Velocity);
        var start = arrive - push.Seconds(speed.Length()) / 2;

        var found = Root.Find(at => {

            var (after, end) = new Burn(start, new double3(at[0], at[1], at[2])).Fly(system, system.Root, world, time, push);
            var off = after.Velocity - SpacePath.Advance(system, crossing, far, end).Velocity;

            return [off.X / Fine, off.Y / Fine, off.Z / Fine];

        }, [speed.X, speed.Y, speed.Z], [0.01, 0.01, 0.01], [50, 50, 50]);

        return new Burn(start, found is null ? speed : new double3(found[0], found[1], found[2]));

    }

}

// So long after crossing behind the Moon, leaves the far orbit to fall past the Moon at a height.
public sealed class DepartProgram : BurnProgram {

    // Metres a second at most, and what a second too early or late is worth in metres.
    private const double Hardest = 300;
    private const double Worth = 100;

    protected override CelestialBody About(GuideContext context) => context.System.Root;

    protected override double Hold(GuideContext context) => context.Vessel.Guide.Far + context.Phase.Get("past", 72) * 3600 - context.Phase.Get("lead", 0) - 600 - context.Vessel.Guide.PhaseStart;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var phase = context.Phase;
        var system = context.System;
        var (world, time) = (context.World, context.Time);
        var moon = Moon(context);
        var push = Engines(context);
        var flyby = moon.Radius + phase.Get("height", 127_000);

        if (guess is null) {

            var start = time + phase.Get("lead", 0) + 300;
            var arrive = start + phase.Get("hours", 96) * 3600;

            state.Arrive = arrive;
            guess = FlybyWay.Scan(system, system.Root, world, time, start, Hardest, (after, now) => FlybyWay.Wrong(system, moon, after, now, flyby, arrive, Worth));

        }

        return FlybyWay.Reach(system, moon, system.Root, world, time, push, guess.Value, flyby, state.Arrive, false) ?? guess;

    }

}

// Speeds up low behind the Moon for home, to come down by a meridian.
public sealed class FlybyHomeProgram : BurnProgram {

    // Metres a second it starts looking from.
    private const double Usual = 290;

    // Degrees off the meridian that will do.
    private const double Fine = 0.5;

    protected override CelestialBody About(GuideContext context) => Moon(context);

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var phase = context.Phase;
        var system = context.System;
        var (world, time) = (context.World, context.Time);
        var moon = Moon(context);
        var planet = system.Root;
        var push = Engines(context);
        var low = planet.Radius + phase.Get("perigee", 40_000);

        if (guess is { } same) {

            return FlybyWay.Home(system, moon, world, time, push, same, low, state.Arrive) ?? same;

        }

        if (FlybyWay.Pass(system, moon, world, time) is not { } pass) {

            return null;

        }

        var burn = new Burn(pass.Time - push.Seconds(Usual) / 2, new double3(Usual, 0, 0));
        var arrive = pass.Time + phase.Get("hours", 145) * 3600;

        for (var i = 0; i < 4; i++) {

            if (FlybyWay.Home(system, moon, world, time, push, burn, low, arrive) is not { } found) {

                break;

            }

            burn = found;
            state.Arrive = arrive;

            var (after, end) = burn.Fly(system, moon, world, time, push);

            if (SpacePath.Closest(system, planet, after, end, 14 * 86_400, 3.0e8) is not { } home) {

                break;

            }

            var place = doubleQuat.Conjugate(planet.RotationAt(home.Time)) * home.State.Position;
            var off = Math.IEEERemainder(Math.Atan2(-place.Z, place.X) * 180 / Math.PI - phase.Get("longitude", -118), 360);

            if (Math.Abs(off) < Fine) {

                break;

            }

            // The later it gets there the further the planet has turned east under it.
            arrive += off / 360 * planet.RotationPeriod;

        }

        return burn;

    }

}
