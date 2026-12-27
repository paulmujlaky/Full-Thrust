using Brutal.Numerics;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Flight.Guidance;

// Goes round to another craft in the same sky with two burns of its thrusters, small ones in between, and comes to rest in front of it.
public class RendezvousProgram : GuideProgram {

    private const int Plan = 0;
    private const int Wait = 1;
    private const int Push = 2;
    private const int Coast = 3;
    private const int Close = 4;

    // Seconds it looks ahead for the first burn, and least and most of the way between the two, with the steps it tries.
    private const double Ahead = 9_000;
    private const double AheadStep = 120;
    private const double Shortest = 1_500;
    private const double Longest = 5_100;
    private const double WayStep = 200;

    // Metres its way stays over the ground, and metres a second that an hour's wait is worth.
    private const double Clear = 12_000;
    private const double Hour = 4;

    // Where along with the other it is to come out, how low its way may run, and from how near it goes on by sight.
    protected virtual StateVector Aim(in StateVector other) => other;

    protected virtual double Lowest => Clear;

    protected virtual double Seen => Sight;

    // Of the way: when it is looked at again.
    private static readonly double[] Looks = [0.35, 0.65, 0.85];

    // Metres from which it brakes by sight, how hard, and where it is to end up.
    private const double Sight = 6_000;

    // Times faster than now that it may yet come nearer.
    private const double Quicker = 2;

    private const double Brake = 0.035;
    private const double Stand = 45;

    public override bool Update(GuideContext context, ref GuideState state) {

        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;
        context.Vessel.StageLit[context.Stage] &= !state.Engaged;

        if (context.Mate is not { } mate) {

            state.Attitude = GuideMath.Attitude(double3.Normalize(context.Velocity), context.Up);

            return false;

        }

        var mu = context.Body.GravitationalParameter;
        var frame = context.System.StateAt(context.Body.Index, context.Time);
        var own = new StateVector(context.Position, context.Velocity);
        var other = new StateVector(mate.CenterOfMass - frame.Position, mate.Velocity - frame.Velocity);
        var way = Aim(other).Position - own.Position;
        var distance = way.Length();

        StateVector Later(StateVector state, double time) => context.System.Propagator.Propagate(state, mu, time - context.Time);

        // The change of speed that gets it to where the other will be.
        double3? Needed(double leave, double arrive) {

            var from = Later(own, leave);

            return Lambert.Solve(from.Position, Aim(Later(other, arrive)).Position, arrive - leave, mu, double3.Cross(own.Position, own.Velocity)) is { } found ? found.Leave - from.Velocity : null;

        }

        state.Attitude = GuideMath.Attitude(way / distance, context.Up);
        state.Loose = distance > Seen * 2 && state.Part != Push;

        if (state.Part < Close && (distance < Seen || state.Part == Coast && context.Time >= state.Arrive)) {

            state.Part = Close;

        }

        switch (state.Part) {

            case Plan:
                if (context.Vessel.Thrust > 0 || context.Elapsed < 60) {

                    return false;

                }

                var least = double.PositiveInfinity;

                for (var leave = context.Time + 120; leave < context.Time + Ahead; leave += AheadStep) {

                    var from = Later(own, leave);

                    for (var length = Shortest; length <= Longest; length += WayStep) {

                        var there = Aim(Later(other, leave + length));

                        if (Lambert.Solve(from.Position, there.Position, length, mu, double3.Cross(own.Position, own.Velocity)) is not { } found) {

                            continue;

                        }

                        var orbit = OrbitalElements.FromState(new StateVector(from.Position, found.Leave), mu);
                        var cost = (found.Leave - from.Velocity).Length() + (there.Velocity - found.Arrive).Length() + (leave - context.Time) / 3600 * Hour;

                        if (cost < least && orbit.Periapsis > context.Body.Radius + Lowest) {

                            (least, state.PartStart, state.Arrive) = (cost, leave, leave + length);

                        }

                    }

                }

                state.EventTime = state.PartStart;
                state.Part = double.IsFinite(least) ? Wait : Plan;

                return false;

            case Wait:
                state.EventTime = state.PartStart;
                state.Until = state.PartStart;

                if (context.Time >= state.PartStart) {

                    state.Part = Push;
                    state.Burn = new Burn(context.Time, Needed(context.Time, state.Arrive) ?? default);

                }

                return false;

            case Push:
                var left = state.Burn.Speed - context.Vessel.Rotation * context.Vessel.RcsForce / context.Mass * context.DeltaTime;

                state.ToGo = left.Length();
                state.EventTime = context.Time + 1;
                state.Attitude = left.Length() > 2 ? GuideMath.Attitude(left, context.Up) : state.Attitude;
                state.Shove = GuideMath.Clamp(left * 0.8, 2);
                state.Burn = new Burn(state.Burn.Start, left);

                if (left.Length() > 0.03) {

                    return false;

                }

                state.Part = Coast;

                return false;

            case Coast:
                var next = state.Arrive;

                foreach (var share in Looks) {

                    var look = state.PartStart + (state.Arrive - state.PartStart) * share;

                    if (look > state.Burn.Start + 60) {

                        next = look;

                        break;

                    }

                }

                state.EventTime = next;

                // It may come into sight before then.
                state.Until = Math.Min(next, context.Time + (distance - Seen) / Math.Max((own.Velocity - other.Velocity).Length() * Quicker, 1));

                if (context.Time >= next && Needed(context.Time, state.Arrive) is { } correction) {

                    state.Burn = new Burn(context.Time, correction);
                    state.Part = Push;

                }

                return false;

        }

        return Finish(context, ref state, own, other);

    }

    // The last of the way, once the other is near.
    protected virtual bool Finish(GuideContext context, ref GuideState state, in StateVector own, in StateVector other) {

        var way = other.Position - own.Position;
        var distance = way.Length();

        // By sight: along the line between them ever slower, and not at all across it.
        var ahead = way / distance;
        var closing = own.Velocity - other.Velocity;
        var across = GuideMath.Horizontal(closing, ahead);
        var wanted = Math.Sqrt(2 * Brake * Math.Max(distance - Stand, 0));
        var now = double3.Dot(closing, ahead);

        // Slower than it might be it only speeds up to a walk of that.
        var change = now > wanted ? wanted - now : Math.Max(Math.Min(wanted * 0.6, 8) - now, 0);
        var asked = ahead * change - across;

        state.EventTime = context.Time + 1;
        state.ToGo = closing.Length();
        state.Shove = asked.Length() > 0.05 ? asked * 0.6 : double3.Zero;

        return distance < Stand * 1.6 && closing.Length() < 0.5;

    }

}

// Turns its collar to another craft's, comes up to it along its axis, and touches.
public sealed class DockProgram : GuideProgram {

    private const int Clear = 0;
    private const int Turn = 1;
    private const int Come = 2;

    // Metres off within which the collars catch, radians out of true, and the slowest and fastest it closes in metres a second.
    public const double Catch = 0.16;
    public const double Aside = 0.25;
    public const double True = 0.09;
    private const double Slowest = 0.12;
    public const double Fastest = 0.6;

    // Metres off the axis at which it still comes on, at the end and more for each metre to go, and metres a second at which it goes back there.
    public const double Narrow = 0.15;
    public const double Lane = 0.08;
    public const double Sideways = 0.25;

    // Seconds in which it wants to be rid of a stray speed, metres a second that are none, and radians, and radians a second, at which it comes on.
    private const double Prompt = 3;
    private const double Stray = 0.03;
    private const double Steady = 0.045;

    public override bool Update(GuideContext context, ref GuideState state) {

        var vessel = context.Vessel;

        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;
        vessel.StageLit[context.Stage] &= !state.Engaged;

        if (context.Mate is not { } mate || FlightSimulation.Collar(mate) < 0 || FlightSimulation.Collar(vessel) < 0) {

            state.Attitude = vessel.Rotation;

            return false;

        }

        var axis = mate.Rotation * FlightSimulation.CollarTurn(mate) * double3.UnitY;
        var other = mate.Position + mate.Rotation * FlightSimulation.CollarPoint(mate);
        var own = vessel.Position + vessel.Rotation * FlightSimulation.CollarPoint(vessel);
        var off = own - other;
        var along = double3.Dot(off, axis);
        var aside = off - axis * along;
        var speed = vessel.Velocity - mate.Velocity - double3.Cross(mate.AngularVelocity, vessel.CenterOfMass - mate.CenterOfMass);
        var stand = context.Phase.Get("stand", 28);
        var facing = doubleQuat.Normalize(mate.Rotation * FlightSimulation.Seat(vessel, mate).Rotation);
        var wrong = 2 * Math.Acos(Math.Clamp(Math.Abs(doubleQuat.Dot(vessel.Rotation, facing)), 0, 1));
        var wanted = double3.Zero;

        state.EventTime = context.Time + 1;

        if (state.Part == Clear) {

            // Until it has room to turn it goes on out the way it left, or round to the front.
            state.Attitude = GuideMath.Angle(vessel.Rotation * FlightSimulation.CollarTurn(vessel) * double3.UnitY, axis) < 1 ? GuideMath.Attitude(axis, vessel.Rotation * FlightSimulation.CollarTurn(vessel) * double3.UnitX) * doubleQuat.Conjugate(FlightSimulation.CollarTurn(vessel)) : facing;
            wanted = axis * Math.Clamp((stand - along) * 0.1, -0.8, 0.8) - GuideMath.Clamp(aside * 0.05, 0.5);

            if (Math.Abs(along - stand) < stand * 0.15 && aside.Length() < stand * 0.25) {

                state.Part = Turn;

            }

        } else {

            state.Attitude = facing;
            wanted = GuideMath.Clamp(aside * -context.Phase.Get("center", 0.08), Sideways);

            if (state.Part == Turn && wrong < Steady && (vessel.AngularVelocity - mate.AngularVelocity).Length() < Steady) {

                state.Part = Come;

            }

            // Only as fast as it is in line.
            if (state.Part == Come && aside.Length() < Narrow + along * Lane && wrong < True) {

                wanted -= axis * Math.Clamp(along * context.Phase.Get("closing", 0.035), context.Phase.Get("slowest", Slowest), context.Phase.Get("fastest", Fastest));

            }

        }

        var missing = wanted - speed;

        state.ToGo = along;
        state.Shove = missing.Length() > context.Phase.Get("stray", Stray) ? missing / context.Phase.Get("prompt", Prompt) : double3.Zero;
        state.Contact = state.Part == Come && along < Catch && aside.Length() < Aside && wrong < True;

        return false;

    }

}

// Keeps its collar turned to a craft on its way back, and holds still once that is close.
public sealed class AwaitProgram : GuideProgram {

    private const double Seen = 20_000;
    private const double Still = 250;

    public override bool Update(GuideContext context, ref GuideState state) {

        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;
        context.Vessel.StageLit[context.Stage] &= !state.Engaged;

        var way = context.Mate is { } mate ? mate.CenterOfMass - context.Vessel.CenterOfMass : double3.Zero;
        var near = way.Length() is > 0 and < Seen;

        state.Loose = !near;
        state.Until = double.PositiveInfinity;

        if (!near) {

            state.Attitude = GuideMath.Attitude(double3.Normalize(context.Velocity), context.Up);

        } else if (way.Length() > Still || state.Part == 0) {

            state.Part = 1;
            state.Attitude = GuideMath.Attitude(way, context.Up);

        }

        return false;

    }

}
