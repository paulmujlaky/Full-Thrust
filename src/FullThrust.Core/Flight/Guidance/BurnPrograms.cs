using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// A burn worked out, or none, with the arrival and the plane it is meant for.
public sealed record Solution(Burn? Burn, double Arrive, double3 PlaneNormal, double Far);

// Works out one burn, waits for its moment, works it out once more, and makes it.
public abstract class BurnProgram : GuideProgram {

    private const int Plan = 0;
    private const int Wait = 1;
    private const int Fire = 2;
    private const int Rest = 3;

    // Seconds engines take to run down, and those before the turn at which the burn is worked out again.
    private const double Quiet = 4;
    private const double Again = 20;

    // Metres a second under which a craft makes do with its thrusters, and share of what they can do that it asks for.
    private const double Small = 1.5;
    private const double Gentle = 0.05;

    // Seconds from the command to the push, by the engines' own cycle.
    private static double Delay(GuideContext context) {

        var cycle = context.Engine.Cycle;

        return Thrusters.SettleSeconds + cycle.MainAt + cycle.Rise / 2;

    }

    // The body whose sky the burn's directions are of.
    protected virtual CelestialBody About(GuideContext context) => context.Body;

    // The burn to make, near an earlier guess if there is one; null for none.
    protected abstract Burn? Solve(GuideContext context, ref GuideState state, Burn? guess);

    // Seconds into the phase before which nothing is worked out, as things may still change.
    protected virtual double Hold(GuideContext context) => 0;

    protected static CelestialBody Moon(GuideContext context) => context.System.Root.Children[0];

    protected static Push Engines(GuideContext context) {

        var thrust = context.FullThrust(0, out var flow);

        return new Push(thrust, flow, context.Mass, context.Phase.Get("maxG", 4.5) * Vehicles.EngineDefinition.StandardGravity);

    }

    public override bool Update(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var about = About(context);
        var seen = SpacePath.From(context.System, about, context.World, context.Time);
        var lead = phase.Get("lead", 0);

        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 1;
        state.HasAttitude = true;
        state.Throttle = 0;

        if (state.Part == Plan) {

            state.Loose = true;
            state.Attitude = GuideMath.Attitude(double3.Normalize(seen.Velocity), context.Up);
            state.EventTime = context.Vessel.Guide.PhaseStart + Hold(context);
            state.Until = context.Vessel.Thrust > 0 ? 0 : state.EventTime;
            context.Vessel.StageLit[context.Stage] &= !state.Engaged;

            if (context.Vessel.Thrust > 0 || context.Elapsed < Math.Max(Hold(context), 1)) {

                return false;

            }

            if (!Solved(context, ref state, null, out var burn)) {

                state.EventTime = context.Time + 1;
                state.Until = 0;

                return false;

            }

            if (burn is not { } first) {

                return true;

            }

            Take(context, ref state, first);
            state.Part = Wait;

        }

        var speed = state.Burn.Speed.Length();
        var small = speed < phase.Get("small", Small) || context.StageDefinition.Engines.Length == 0;

        if (state.Part == Wait) {

            var start = state.Burn.Start - (small ? 0 : Delay(context));

            state.EventTime = start;
            state.Until = start - lead - (state.Checked ? 0 : Again);
            state.ToGo = speed;
            state.Loose = context.Time < start - lead;

            if (!state.Checked && context.Time > start - lead - Again) {

                state.Checked = Solved(context, ref state, state.Burn, out var better);

                if (better is { } last && context.Time < start) {

                    Take(context, ref state, last);

                    return false;

                }

            }

            if (!state.Loose) {

                var then = context.Time < state.Burn.Start ? SpacePath.From(context.System, about, SpacePath.Advance(context.System, context.World, context.Time, state.Burn.Start), state.Burn.Start) : seen;

                state.Attitude = Point(state, then);

            }

            if (context.Time < start) {

                return false;

            }

            state.Part = Fire;
            state.PartStart = context.Time;

        }

        var way = Burn.Direction(seen, state.Burn.Speed);
        var left = speed - state.Gained;

        state.ToGo = Math.Max(left, 0);

        if (state.Part == Fire) {

            state.Attitude = Point(state, seen);

            if (small) {

                var push = context.Vessel.Rotation * context.Vessel.RcsForce;

                state.Gained += double3.Dot(push, way) / context.Mass * context.DeltaTime;
                state.Shove = way * Math.Min(Gentle * 4, left * 0.5 + 0.01);

                if (left < 0.01 || context.Time - state.PartStart > 600) {

                    state.Part = Rest;
                    state.PartStart = context.Time;

                }

                return false;

            }

            var made = context.Vessel.Thrust / context.Mass;
            var tail = made * context.Engine.Cycle.TailPush;

            state.Gained += made * context.DeltaTime;

            // Mostly along the flight it ends by the orbit it has got to, which also counts what the thrusters added.
            if (Math.Abs(state.Burn.Speed.X) > speed * 0.9) {

                left = (state.Energy - Energy(about, seen)) / seen.Velocity.Length() * Math.Sign(state.Burn.Speed.X) * speed / Math.Abs(state.Burn.Speed.X);
                state.ToGo = Math.Max(left, 0);

            }

            state.Throttle = context.Limited(phase.Get("maxG", 4.5)) * phase.Get("throttle", 1);
            state.EventTime = context.Time + Engines(context).Seconds(Math.Max(left, 0));

            var dry = Array.TrueForAll(context.StageDefinition.Engines, e => context.Vessel.Engines[e].Starved || context.Vessel.Engines[e].Failed || !context.Vessel.EngineOn[e]);

            if (left > tail && !dry) {

                return false;

            }

            state.Part = Rest;
            state.PartStart = context.Time;

        }

        state.Throttle = 0;
        context.Vessel.StageLit[context.Stage] = false;
        state.Attitude = GuideMath.Attitude(context.Nose, context.Vessel.Rotation * double3.UnitX);

        return context.Time - state.PartStart > Quiet;

    }

    // Works a burn out beside the game, which goes on until it is there; where nobody watches it is waited for.
    private bool Solved(GuideContext context, ref GuideState state, Burn? guess, out Burn? burn) {

        if (state.Solving is null) {

            var then = context.Freeze();
            var begun = state;

            Solution Work() {

                var found = Solve(then, ref begun, guess);

                return new Solution(found, begun.Arrive, begun.PlaneNormal, begun.Far);

            }

            state.Solving = context.Background ? Task.Run(Work) : Task.FromResult(Work());

        }

        burn = null;

        if (!state.Solving.IsCompleted) {

            return false;

        }

        var solution = state.Solving.Result;

        state.Solving = null;
        state.Arrive = solution.Arrive;
        state.PlaneNormal = solution.PlaneNormal;
        state.Far = solution.Far;
        burn = solution.Burn;

        return true;

    }

    private void Take(GuideContext context, ref GuideState state, Burn burn) {

        var about = About(context);
        var (after, end) = burn.Fly(context.System, about, context.World, context.Time, Engines(context));

        state.Burn = burn;
        state.Energy = Energy(about, SpacePath.From(context.System, about, after, end));

    }

    private static double Energy(CelestialBody about, in StateVector seen) => seen.Velocity.LengthSquared() / 2 - about.GravitationalParameter / seen.Position.Length();

    // Nose along the burn, belly down unless the phase wants the crew the other way up.
    private static doubleQuat Point(in GuideState state, in StateVector seen) => GuideMath.Attitude(Burn.Direction(seen, state.Burn.Speed), double3.Normalize(seen.Position));

}

// Out of the parking orbit on a way that passes the Moon at a height and a time, over a place on it.
public sealed class ToMoonProgram : BurnProgram {

    // Longest it looks ahead for the moment, in seconds.
    private const double Round = 6_000;

    protected override CelestialBody About(GuideContext context) => context.System.Root;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        if (state.Arrive <= 0) {

            state.Arrive = Arrival(context.Phase, context.Time);

        }

        return Way(context.System, context.Phase, context.World, context.Time, Engines(context), state.Arrive, guess, out var first) ?? (guess is null ? first : null);

    }

    public static double Arrival(PhaseData phase, double time) => time + phase.Get("after", 600) + phase.Get("hours", 73) * 3600;

    // The burn from an orbit that gets to the Moon as the phase wants it, and the rough one it began with.
    public static Burn? Way(CelestialSystem system, PhaseData phase, in StateVector world, double time, in Push push, double arrive, Burn? guess, out Burn? first) {

        var moon = system.Root.Children[0];
        var from = time + phase.Get("after", 600);

        first = guess ?? MoonWay.Leave(system, moon, system.Root, SpacePath.Advance(system, world, time, from), from, phase.Get("within", Round), push, arrive);

        return first is { } burn ? MoonWay.Reach(system, moon, system.Root, world, time, push, burn, moon.Radius + phase.Get("height", 111_000), arrive, Over(moon, phase, arrive), true) : null;

    }

    // The place the plane at the Moon has to hold, as it will be when something is to land there.
    public static double3 Over(CelestialBody moon, PhaseData phase, double arrive) {

        var place = CelestialSystem.BodyFixedPoint(moon, phase.Get("latitude", 0) * Math.PI / 180, phase.Get("longitude", 0) * Math.PI / 180, 0);

        return double3.Normalize(moon.RotationAt(arrive + phase.Get("landAfter", 24) * 3600) * place);

    }

}

// Puts a craft that is on its way to the Moon back on the line it was to follow.
public sealed class CorrectionProgram : BurnProgram {

    // Metres a second not worth the bother.
    private const double Least = 0.05;

    protected override CelestialBody About(GuideContext context) => context.System.Root;

    protected override double Hold(GuideContext context) {

        var before = context.Phase.Get("hoursBefore", 0);

        return before > 0 ? context.Vessel.Guide.Arrive - before * 3600 - context.Vessel.Guide.PhaseStart : context.Phase.Get("hours", 1) * 3600;

    }

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var moon = Moon(context);
        var start = guess ?? new Burn(context.Time + context.Phase.Get("lead", 0) + 120, default);

        // Its own engines and thrusters are so quick over so little that the push may as well come at once.
        var burn = MoonWay.Reach(context.System, moon, About(context), context.World, context.Time, new Push(0, 0, context.Mass), start, moon.Radius + context.Phase.Get("height", 111_000), state.Arrive, ToMoonProgram.Over(moon, context.Phase, state.Arrive), false);

        return burn is { } found && found.Speed.Length() > Least ? found : guess;

    }

}

// Out of an orbit round the Moon on a way that meets the air at home, over the sea it is to come down on.
public sealed class HomeProgram : BurnProgram {

    // Seconds within which it leaves: one time round.
    private const double Round = 7_300;

    protected override CelestialBody About(GuideContext context) => Moon(context);

    protected override double Hold(GuideContext context) => context.Phase.Get("wait", 0) * 3600;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var phase = context.Phase;
        var moon = Moon(context);
        var push = Engines(context);
        var from = context.Time + phase.Get("lead", 0) + 300;
        var radius = context.System.Root.Radius + phase.Get("perigee", 40_000);

        if (guess is null) {

            state.Arrive = MoonWay.Return(context.System, moon, from, phase.Get("hours", 60), radius, phase.Get("longitude", -169) * Math.PI / 180);

        }

        if ((guess ?? MoonWay.Depart(context.System, moon, SpacePath.Advance(context.System, context.World, context.Time, from), from, Round, push, radius, state.Arrive)) is not { } start) {

            return null;

        }

        state.PlaneNormal = MoonWay.HomePlane(context.System, moon, start.Start, state.Arrive, radius);

        return MoonWay.Home(context.System, moon, context.World, context.Time, push, start, radius, state.Arrive, state.PlaneNormal) ?? (guess is null ? start : null);

    }

}

// Trims the way home so that it meets the air at the right angle.
public sealed class HomeCorrectionProgram : BurnProgram {

    private const double Least = 0.02;

    protected override CelestialBody About(GuideContext context) => context.System.Root;

    protected override double Hold(GuideContext context) => context.Vessel.Guide.Arrive - context.Phase.Get("hoursBefore", 15) * 3600 - context.Vessel.Guide.PhaseStart;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var start = guess ?? new Burn(context.Time + context.Phase.Get("lead", 0) + 120, default);
        var radius = context.System.Root.Radius + context.Phase.Get("perigee", 40_000);

        // Late on, height is all that a push can still change for a fair price, so the time follows it.
        var burn = context.Phase.Get("height", 0) > 0 ? MoonWay.Raise(context.System, context.World, context.Time, start, radius) : MoonWay.Home(context.System, About(context), context.World, context.Time, new Push(0, 0, context.Mass), start, radius, state.Arrive, state.PlaneNormal);

        return burn is { } found && found.Speed.Length() > Least ? found : guess;

    }

}

// Slows down where it is closest to the Moon, into an orbit with its far point at a height.
public sealed class CaptureProgram : BurnProgram {

    protected override CelestialBody About(GuideContext context) => Moon(context);

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var moon = Moon(context);
        var system = context.System;
        var push = Engines(context);
        var (world, time) = (context.World, context.Time);
        var low = moon.Radius + context.Phase.Get("perigee", 111_000);
        var high = moon.Radius + context.Phase.Get("apogee", 314_000);
        var mu = moon.GravitationalParameter;

        if (MoonWay.Arrive(system, moon, world, time) is not { } arrival) {

            return null;

        }

        var first = guess;

        if (first is null) {

            var slow = arrival.Seen.Velocity.Length() - Math.Sqrt(2 * mu * (1 / arrival.Radius - 1 / (arrival.Radius + high)));

            first = new Burn(arrival.Time - push.Seconds(slow) / 2, new double3(-slow, 0, 0));

        }

        double[]? Miss(double[] at) {

            var (after, end) = new Burn(first.Value.Start + at[0], new double3(at[1], 0, 0)).Fly(system, moon, world, time, push);
            var orbit = OrbitalElements.FromState(SpacePath.From(system, moon, after, end), mu);

            return orbit.IsClosed ? [(orbit.Periapsis - low) / 100, (orbit.Apoapsis - high) / 100] : null;

        }

        // Too little of a burn would leave it on its way past, so it starts from a little more.
        var found = Root.Find(Miss, [0, first.Value.Speed.X * (guess is null ? 1.02 : 1)], [0.5, 0.05], [60, 40]);

        return found is null ? first : new Burn(first.Value.Start + found[0], new double3(found[1], 0, 0));

    }

}

// Drops the low point of an orbit round the Moon to where a landing begins.
public sealed class LowerProgram : BurnProgram {

    protected override CelestialBody About(GuideContext context) => Moon(context);

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        var moon = Moon(context);
        var mu = moon.GravitationalParameter;
        var phase = context.Phase;
        var ahead = Math.PI + phase.Get("range", 480_000) / moon.Radius;
        var time = MoonLandingProgram.Passing(context, ahead, context.Time + phase.Get("lead", 60) + 60);
        var there = context.System.Propagator.Propagate(new StateVector(context.Position, context.Velocity), mu, time - context.Time);
        var radius = there.Position.Length();
        var low = moon.Radius + phase.Get("low", 15_200);
        var slow = there.Velocity.Length() - Math.Sqrt(2 * mu * (1 / radius - 1 / (radius + low)));

        return new Burn(time - Engines(context).Seconds(slow) / 2, new double3(-slow, 0, 0));

    }

}
