using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// From a low orbit down to a place on the Moon, as Apollo's guidance flew it: one long brake, a turn upright to see the ground, and a slow last stretch.
public sealed class MoonLandingProgram : GuideProgram {

    private const int Wait = 0;
    private const int Brake = 1;
    private const int Approach = 2;
    private const int Touch = 3;

    // Throttles between which the engine may not run for long: it is either all the way up or under that.
    private const double Full = 0.925;
    private const double Most = 0.6;
    private const double Back = 0.57;

    // Where the brake and the approach end: metres short of the place and over it, and metres a second onwards and up.
    private static readonly double4 HighGate = new(7_500, 2_300, 150, -44);
    private static readonly double4 LowGate = new(12, 55, 3, -3);

    // Metres a second squared it is to slow down by as it gets there.
    private const double BrakeEnd = 1.9;
    private const double ApproachEnd = 0.45;

    // Metres over the ground at which the probes under the feet touch.
    private const double Probe = 1.2;

    // The place, from the middle of the Moon and fixed to it.
    public static double3 Place(CelestialBody moon, PhaseData phase) {

        var way = CelestialSystem.BodyFixedPoint(moon, phase.Get("latitude", 0) * Math.PI / 180, phase.Get("longitude", 0) * Math.PI / 180, 0) / moon.Radius;

        return way * (moon.Radius + moon.GroundHeight(way, 2));

    }

    // The next time from `from` on that the orbit is an angle short of the place.
    public static double Passing(GuideContext context, double angle, double from) {

        const double Step = 10;

        var moon = context.Body;
        var place = Place(moon, context.Phase);
        var start = new StateVector(context.Position, context.Velocity);
        var normal = double3.Normalize(double3.Cross(start.Position, start.Velocity));
        var last = double.NaN;

        for (var t = from; t < from + 9_000; t += Step) {

            var here = context.System.Propagator.Propagate(start, moon.GravitationalParameter, t - context.Time).Position;
            var there = moon.RotationAt(t) * place;
            var off = Math.IEEERemainder(Math.Atan2(double3.Dot(double3.Cross(here, there), normal), double3.Dot(here, there)) - angle, 2 * Math.PI);

            if (last > 0 && off <= 0 && last - off < 1) {

                return t - Step * off / (off - last);

            }

            last = off;

        }

        return from;

    }

    public override bool Update(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var moon = context.Body;
        var site = Place(moon, phase);
        var turn = moon.RotationAt(context.Time);
        var up = double3.Normalize(turn * site);
        var ground = double3.Cross(moon.AngularVelocity, context.Position);
        var speed = context.Velocity - ground;

        // Of its feet, once they touch.
        var place = context.Position - turn * site - up * (context.Vessel.Mass.CenterOfMass.Y - context.Vessel.Sole);

        state.HasAttitude = true;
        state.Engines = 1;

        if (state.Part == Wait) {

            var lead = phase.Get("lead", 0);

            if (context.First || state.PartStart == 0) {

                state.PartStart = Passing(context, phase.Get("range", 480_000) / moon.Radius, context.Time) - Thrusters.SettleSeconds;

            }

            state.EventTime = state.PartStart;
            state.Throttle = 0;
            state.Loose = context.Time < state.PartStart - lead;
            state.Until = state.PartStart - lead;
            state.Attitude = GuideMath.Attitude(-double3.Normalize(context.Velocity), context.Up);

            if (context.Time < state.PartStart) {

                return false;

            }

            state.Part = Brake;
            state.PlaneNormal = double3.Zero;

        }

        // Level towards the place, kept once it is nearly there.
        if (state.Part < Touch) {

            state.PlaneNormal = double3.Normalize(double3.Cross(up, GuideMath.Horizontal(-place, up)));

        }

        var ahead = double3.Cross(state.PlaneNormal, up);
        var side = state.PlaneNormal;
        var height = context.Vessel.Environment.GroundAltitude - (context.Vessel.Mass.CenterOfMass.Y - context.Vessel.Sole);
        var weight = context.Vessel.Environment.Gravity - context.System.FrameAcceleration(moon.Index, context.Time);
        double3 wanted;

        if (state.Part < Touch) {

            var gate = state.Part == Brake ? HighGate : LowGate;
            var goal = ahead * -gate.X + up * gate.Y;
            var end = ahead * gate.Z + up * gate.W;
            var slow = state.Part == Brake ? BrakeEnd : ApproachEnd;

            // The time to go that has it slow down by just that much at the end, with the push changing evenly until then.
            var run = double3.Dot(goal - place, ahead);
            var b = 2 * double3.Dot(speed, ahead) + 4 * gate.Z;
            var left = Math.Max((-b + Math.Sqrt(b * b + 24 * slow * Math.Max(run, 0))) / (2 * slow), 1);

            state.EventTime = context.Time + left + (state.Part == Brake ? 120 : 30);
            wanted = (goal - place) * (6 / (left * left)) - (speed * 4 + end * 2) / left;

            if (left < 3 || run < 5) {

                state.Part++;

            }

        } else {

            var sink = -Math.Clamp(height / 9, 0.9, 3.5);
            var home = GuideMath.Horizontal(place, up);
            var drift = GuideMath.Clamp(home * -0.12, 3);

            wanted = up * ((sink - double3.Dot(speed, up)) * 0.8) + (drift - GuideMath.Horizontal(speed, up)) * 0.45;
            wanted = GuideMath.Horizontal(wanted, up) * Math.Min(1, 0.6 / Math.Max(GuideMath.Horizontal(wanted, up).Length(), 1e-6)) + up * double3.Dot(wanted, up);

        }

        var push = wanted - weight;
        var full = context.FullThrust(0, out _) / context.Mass;
        var throttle = push.Length() / Math.Max(full, 1e-3);

        state.Throttle = throttle > (state.Goal > 0 ? Back : Most) ? Full : Math.Max(throttle, 0.1);
        state.Goal = state.Throttle == Full ? 1 : 0;
        state.ToGo = speed.Length();

        // On its side it flies windows up, and stands up into facing where it goes.
        state.Attitude = GuideMath.Attitude(push, double3.Cross(side, push));

        if (state.Part == Touch && height < Probe) {

            state.Throttle = 0;
            context.Vessel.StageLit[context.Stage] = false;
            state.Attitude = GuideMath.Attitude(up, double3.Cross(side, up));

        }

        return false;

    }

}

// Stands on the Moon until its time is up and the other craft comes by overhead.
public sealed class SurfaceProgram : GuideProgram {

    public override bool Update(GuideContext context, ref GuideState state) {

        state.HasAttitude = false;
        state.Throttle = 1;
        state.Engines = 1;

        if (state.Part == 0) {

            state.EventTime = Overhead(context, context.Vessel.Guide.PhaseStart + context.Phase.Get("hours", 21.6) * 3600);
            state.Part = 1;

        }

        state.Until = state.EventTime;

        return false;

    }

    public override bool Ready(GuideContext context, in GuideState state) => state.Part == 1 && context.Time >= state.EventTime;

    // When the other craft next is an angle short of being right over it.
    private static double Overhead(GuideContext context, double from) {

        const double Step = 5;

        if (context.Mate is not { } mate) {

            return from;

        }

        var body = context.Body;
        var frame = context.System.StateAt(body.Index, context.Time);
        var other = new StateVector(mate.CenterOfMass - frame.Position, mate.Velocity - frame.Velocity);
        var normal = double3.Normalize(double3.Cross(other.Position, other.Velocity));
        var here = context.System.WorldToBodyFixed(body.Index, context.Vessel.CenterOfMass, context.Time);
        var angle = context.Phase.Get("short", 0) * Math.PI / 180;
        var last = double.NaN;

        for (var t = from; t < from + 9_000; t += Step) {

            var there = context.System.Propagator.Propagate(other, body.GravitationalParameter, t - context.Time).Position;
            var place = body.RotationAt(t) * here;
            var off = Math.IEEERemainder(Math.Atan2(double3.Dot(double3.Cross(there, place), normal), double3.Dot(there, place)) - angle, 2 * Math.PI);

            if (last > 0 && off <= 0 && last - off < 1) {

                return t - Step * off / (off - last);

            }

            last = off;

        }

        return from;

    }

}

// Up from the Moon: straight at first, then over into the plane of the craft that waits in orbit.
public sealed class MoonRiseProgram : GuideProgram {

    // Metres a second it climbs at before it leans over.
    private const double Clear = 12;

    private readonly InsertionProgram _insertion = new();

    public override bool Update(GuideContext context, ref GuideState state) {

        if (context.Mate is { } mate) {

            var frame = context.System.StateAt(context.Body.Index, context.Time);

            state.PlaneNormal = double3.Normalize(double3.Cross(mate.CenterOfMass - frame.Position, mate.Velocity - frame.Velocity));

        }

        _insertion.Update(context, ref state);

        if (state.Step == 0 && double3.Dot(context.AirVelocity, context.Up) < Clear && context.Vessel.Environment.GroundAltitude < 500) {

            state.Attitude = GuideMath.Attitude(context.Up, context.Vessel.Rotation * double3.UnitX);
            state.Throttle = 1;

        }

        return false;

    }

    public override bool Ready(GuideContext context, in GuideState state) => _insertion.Ready(context, state);

}
