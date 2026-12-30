using Brutal.Numerics;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Flight.Guidance;

// Where a station is and will be, seen from the body it goes round.
internal static class StationWay {

    // Metres over the ground that a way there stays.
    public const double Lowest = 150_000;

    public static StateVector Of(GuideContext context, Vessel mate) {

        var frame = context.System.StateAt(context.Body.Index, context.Time);

        return new StateVector(mate.CenterOfMass - frame.Position, mate.Velocity - frame.Velocity);

    }

    // A place that goes round with it: metres ahead, up and to the right of it.
    public static StateVector Beside(in StateVector other, double ahead, double up, double right = 0) {

        var out3 = double3.Normalize(other.Position);
        var normal = double3.Normalize(double3.Cross(other.Position, other.Velocity));
        var along = double3.Cross(normal, out3);
        var spin = double3.Cross(other.Position, other.Velocity) / other.Position.LengthSquared();
        var radius = other.Position.Length();
        var angle = ahead / radius;
        var place = (out3 * Math.Cos(angle) + along * Math.Sin(angle)) * (radius + up) - normal * right;

        // It rises and sinks with the station, whose orbit is never quite round.
        return new StateVector(place, double3.Cross(spin, place) + double3.Normalize(place) * double3.Dot(other.Velocity, out3));

    }

}

// Waits in its lower orbit until one burn takes it to a place some way behind a station.
public sealed class ChaseProgram : BurnProgram {

    // Seconds it looks ahead for the burn and the steps it tries, least and most of the way there, and what an hour's wait is worth in metres a second.
    private const double Ahead = 40 * 3_600;
    private const double AheadStep = 150;
    private const double Shortest = 1_800;
    private const double Longest = 3_400;
    private const double WayStep = 100;
    private const double Hour = 1;

    protected override double Hold(GuideContext context) => context.Phase.Get("wait", 120);

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        if (context.Mate is not { } mate) {

            return null;

        }

        var mu = context.Body.GravitationalParameter;
        var time = context.Time;
        var own = new StateVector(context.Position, context.Velocity);
        var other = StationWay.Of(context, mate);
        var trail = context.Phase.Get("trail", 15_000);
        var push = Engines(context);
        var propagator = context.System.Propagator;

        (double3 Leave, double Cost)? Way(double leave, double arrive) {

            var from = propagator.Propagate(own, mu, leave - time);
            var there = StationWay.Beside(propagator.Propagate(other, mu, arrive - time), -trail, 0);

            if (Lambert.Solve(from.Position, there.Position, arrive - leave, mu, double3.Cross(own.Position, own.Velocity)) is not { } found) {

                return null;

            }

            if (OrbitalElements.FromState(new StateVector(from.Position, found.Leave), mu).Periapsis < context.Body.Radius + StationWay.Lowest) {

                return null;

            }

            return (found.Leave - from.Velocity, (found.Leave - from.Velocity).Length() + (there.Velocity - found.Arrive).Length());

        }

        Burn? Made(double leave, double arrive) {

            if (Way(leave, arrive) is not { } way) {

                return null;

            }

            var from = propagator.Propagate(own, mu, leave - time);

            return new Burn(leave - push.Seconds(way.Leave.Length()) / 2, Burn.Turned(from, way.Leave));

        }

        if (guess is { } last) {

            return Made(last.Start + push.Seconds(last.Speed.Length()) / 2, state.Arrive) ?? guess;

        }

        var lead = context.Phase.Get("lead", 0) + 300;
        var (least, best) = (double.PositiveInfinity, 0.0);
        var gate = new object();
        var arrival = 0.0;

        Parallel.For(0, (int)(Ahead / AheadStep), i => {

            var leave = time + lead + i * AheadStep;

            for (var length = Shortest; length <= Longest; length += WayStep) {

                if (Way(leave, leave + length) is not { } way) {

                    continue;

                }

                var cost = way.Cost + (leave - time) / 3_600 * Hour;

                lock (gate) {

                    if (cost < least || cost == least && leave < best) {

                        (least, best, arrival) = (cost, leave, leave + length);

                    }

                }

            }

        });

        state.Arrive = arrival;

        return double.IsFinite(least) ? Made(best, arrival) : null;

    }

}

// Takes up the station's own speed as it gets there.
public sealed class MatchProgram : BurnProgram {

    protected override double Hold(GuideContext context) => context.Vessel.Guide.Arrive - context.Phase.Get("lead", 0) - 400 - context.Vessel.Guide.PhaseStart;

    protected override Burn? Solve(GuideContext context, ref GuideState state, Burn? guess) {

        if (context.Mate is not { } mate) {

            return null;

        }

        var mu = context.Body.GravitationalParameter;
        var propagator = context.System.Propagator;
        var own = propagator.Propagate(new StateVector(context.Position, context.Velocity), mu, state.Arrive - context.Time);
        var other = propagator.Propagate(StationWay.Of(context, mate), mu, state.Arrive - context.Time);
        var along = double3.Normalize(double3.Cross(double3.Cross(other.Position, other.Velocity), other.Position));

        // However far off it comes out, it keeps that place.
        var there = StationWay.Beside(other, double3.Dot(own.Position - other.Position, along), own.Position.Length() - other.Position.Length());
        var speed = there.Velocity - own.Velocity;

        return new Burn(state.Arrive - Engines(context).Seconds(speed.Length()) / 2, Burn.Turned(own, speed));

    }

}

// Comes in under a station, turns its belly round for the crew there to look at, and goes round to the front of it.
public sealed class ApproachProgram : RendezvousProgram {

    // Parts after the last of the way there: holding under it, the turn, round to the front, and holding there.
    private const int Hold = 10;
    private const int Flip = 11;
    private const int Round = 12;
    private const int Front = 13;

    // Metres under it that its way leads to, that it turns over at, and that it stands off in front.
    private const double Under = 600;
    private const double FlipAt = 183;
    private const double Stand = 110;

    // Seconds a hold lasts, degrees a second of the turn, and metres a second it goes round at.
    private const double Rest = 45;
    private const double FlipRate = 0.75;
    private const double Pace = 0.55;

    // How it is held to its place: by what is off and what drifts.
    private const double Pull = 0.0016;
    private const double Damp = 0.075;
    private const double Most = 0.05;

    protected override StateVector Aim(in StateVector other) => StationWay.Beside(other, 0, -Under);

    protected override double Lowest => StationWay.Lowest;

    // Any sooner it would brake against the way it is on, which costs most of its gas.
    protected override double Seen => 250;

    protected override bool Finish(GuideContext context, ref GuideState state, in StateVector own, in StateVector other) {

        var angular = Math.Sqrt(context.Body.GravitationalParameter / Math.Pow(other.Position.Length(), 3));
        var up = double3.Normalize(other.Position);
        var ahead = double3.Normalize(GuideMath.Horizontal(other.Velocity, up));
        var since = context.Time - state.PartStart;
        var straight = context.Phase.Get("straight", 0) > 0;

        if (state.Part < Hold) {

            // Up towards it, slower the nearer it gets.
            state.Part = Hold;
            state.PartStart = context.Time;
            state.Bank = Math.Min((other.Position - own.Position).Length(), Under * 1.5);
            since = 0;

        }

        var radius = FlipAt;
        var angle = 0.0;
        var turn = 0.0;

        switch (state.Part) {

            case Hold:
                radius = Math.Max(state.Bank - Speed(state.Bank) * context.DeltaTime, FlipAt);

                // It waits for the craft rather than run away from it.
                var place = StationWay.Beside(other, 0, -state.Bank);

                state.Bank = (place.Position - own.Position).Length() < 0.25 * state.Bank ? radius : state.Bank;

                if (state.Bank <= FlipAt + 0.01 && (place.Position - own.Position).Length() < 12 && Daylight.Wait(context, context.Phase.Get("light", 0)) <= 0) {

                    // Bound for a collar that faces down, it is there.
                    if (straight) {

                        return true;

                    }

                    state.Part = Flip;
                    state.PartStart = context.Time;

                }

                radius = state.Bank;
                break;

            case Flip:
                turn = Math.Clamp((since - Rest) * FlipRate, 0, 360);

                if (since > Rest * 2 + 360 / FlipRate) {

                    state.Part = Round;
                    state.PartStart = context.Time;

                }

                break;

            case Round:
                var share = Math.Clamp(since * Pace / (Math.PI / 2 * (FlipAt + Stand) / 2), 0, 1);

                angle = share * Math.PI / 2;
                radius = double.Lerp(FlipAt, Stand, share);

                if (share >= 1) {

                    state.Part = Front;
                    state.PartStart = context.Time;

                }

                break;

            default:
                angle = Math.PI / 2;
                radius = Stand;
                break;

        }

        var spot = StationWay.Beside(other, radius * Math.Sin(angle), -radius * Math.Cos(angle));
        var off = own.Position - spot.Position;
        var drift = own.Velocity - spot.Velocity;

        // What its own orbit does to it there, taken off beforehand: up or down it feels three times the turn squared.
        var pull = up * (3 * angular * angular * double3.Dot(spot.Position - other.Position, up));

        state.EventTime = context.Time + 1;
        state.ToGo = drift.Length();
        state.Shove = GuideMath.Clamp(off * -Pull - drift * Damp, Most) - pull;

        if (straight && context.Mate is { } mate) {

            state.Attitude = doubleQuat.Normalize(mate.Rotation * FlightSimulation.Seat(context.Vessel, mate).Rotation);

            return false;

        }

        // Its open bay faces the station; under it the nose points ahead, in front of it up.
        var toward = up * Math.Cos(angle) - ahead * Math.Sin(angle);
        var nose = ahead * Math.Cos(angle) + up * Math.Sin(angle);
        var side = double3.Cross(nose, toward);

        state.Attitude = doubleQuat.Normalize(doubleQuat.CreateFromAxisAngle(side, turn * Math.PI / 180) * GuideMath.Attitude(nose, -toward));

        return state.Part == Front && since > Rest && off.Length() < 6 && drift.Length() < 0.12;

    }

    // Metres a second it comes up at from so far under it.
    private static double Speed(double distance) => Math.Clamp((distance - FlipAt) * 0.004 + 0.1, 0.1, 1.2);

}

// Backs off a station the way it came, and drops below it and away.
public sealed class LeaveProgram : GuideProgram {

    private const double Clear = 140;
    private const double Slow = 0.25;

    // Metres a second it brakes by at the end, and how hard its thrusters do it.
    private const double Drop = 1.5;
    private const double Hard = 0.06;

    public override bool Update(GuideContext context, ref GuideState state) {

        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;
        state.Attitude = context.Vessel.SasTarget;
        context.Vessel.StageLit[context.Stage] &= !state.Engaged;
        state.EventTime = context.Vessel.Guide.PhaseStart + context.Phase.Get("seconds", 600);

        if (context.Mate is not { } mate) {

            return true;

        }

        var other = StationWay.Of(context, mate);
        var spin = double3.Cross(other.Position, other.Velocity) / other.Position.LengthSquared();
        var off = context.Position - other.Position;
        var drift = context.Velocity - other.Velocity - double3.Cross(spin, off);
        var axis = mate.Rotation * FlightSimulation.CollarTurn(mate) * double3.UnitY;
        var along = double3.Dot(off, axis);

        if (state.Part == 0) {

            // Keeps to the line out of the collar until it is well clear.
            var facing = StationProgram.Facing(other.Position, other.Velocity) * FlightSimulation.Seat(context.Vessel, mate).Rotation;
            var aside = off - axis * along;

            state.Attitude = doubleQuat.Normalize(facing);
            state.EventTime = context.Time + 1;
            state.Shove = GuideMath.Clamp((axis * Slow - drift) * 0.2 - aside * 0.002, 0.05);

            if (context.Elapsed > 240 && along > Clear) {

                state.Part = 1;
                state.PartStart = context.Time;
                state.ToGo = Drop;

            }

            return false;

        }

        if (state.ToGo > 0) {

            var back = -double3.Normalize(context.Velocity);

            state.EventTime = context.Time + 1;
            state.Shove = back * Hard;
            state.ToGo -= Math.Max(double3.Dot(context.Vessel.Rotation * context.Vessel.RcsForce, back) / context.Mass, 0) * context.DeltaTime;

            return false;

        }

        state.Loose = true;
        state.Until = state.EventTime;

        return context.Elapsed >= context.Phase.Get("seconds", 600);

    }

}
