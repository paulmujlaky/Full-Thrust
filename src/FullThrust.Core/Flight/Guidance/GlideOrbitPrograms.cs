using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// Where an orbit meets the air.
public static class AirMeeting {

    // Metres over the body at which entry is said to begin (PUB).
    public const double Interface = 121_920;

    // Shares of the speed of a round orbit down there past which the lift would carry it out again, and radians steeper for each more: from what the flights of STS-1, STS-31 and STS-135 slowed by (EST).
    private const double Quick = 1.0074;
    private const double Steeper = 2.3;

    // Radians it falls too shallow down there for an entry that begins at an angle, infinity if it never comes so low.
    private static double Short(double mu, double radius, in StateVector state, double angle) {

        return angle + Steeper * Math.Max(Speed(mu, radius, state) / Math.Sqrt(mu / radius) - Quick, 0) - Angle(mu, radius, state);

    }

    // Whether it falls steep enough.
    public static bool Steep(double mu, double radius, in StateVector state, double angle) => Short(mu, radius, state, angle) <= 0;

    private static double Speed(double mu, double radius, in StateVector state) => Math.Sqrt(Math.Max(state.Velocity.LengthSquared() + 2 * mu * (1 / radius - 1 / state.Position.Length()), 1));

    // Radians below level that it falls at once down there, or minus infinity if it never comes so low.
    private static double Angle(double mu, double radius, in StateVector state) {

        var speed = Speed(mu, radius, state);
        var cosine = double3.Cross(state.Position, state.Velocity).Length() / (radius * speed);

        return cosine < 1 ? Math.Acos(cosine) : double.NegativeInfinity;

    }

    // Seconds until it is down there, or infinity.
    public static double Seconds(double mu, double radius, in StateVector state) {

        var orbit = OrbitalElements.FromState(state, mu);

        if (state.Position.Length() <= radius) {

            return 0;

        }

        if (!orbit.IsClosed || orbit.Periapsis >= radius || orbit.Apoapsis <= radius) {

            return double.PositiveInfinity;

        }

        var there = Math.Tau - Math.Acos(Math.Clamp((orbit.SemiMajorAxis * (1 - orbit.Eccentricity * orbit.Eccentricity) / radius - 1) / orbit.Eccentricity, -1, 1));
        var share = (Mean(there, orbit.Eccentricity) - Mean(orbit.TrueAnomaly, orbit.Eccentricity)) / Math.Tau;

        return (share - Math.Floor(share)) * orbit.Period(mu);

    }

    // Speed to take off here and now to meet the air at an angle.
    public static double Slowing(double mu, double radius, in StateVector state, double angle) {

        var (least, most) = (0.0, 600.0);

        for (var i = 0; i < 24; i++) {

            var middle = (least + most) / 2;
            var slowed = new StateVector(state.Position, state.Velocity * (1 - middle / state.Velocity.Length()));

            if (!Steep(mu, radius, slowed, angle)) {

                least = middle;

            } else {

                most = middle;

            }

        }

        return (least + most) / 2;

    }

    private static double Mean(double anomaly, double eccentricity) {

        var eccentric = 2 * Math.Atan2(Math.Sqrt(1 - eccentricity) * Math.Sin(anomaly / 2), Math.Sqrt(1 + eccentricity) * Math.Cos(anomaly / 2));

        return eccentric - eccentricity * Math.Sin(eccentric);

    }

}

// Goes round until the burn that brings a glide to the runway is due.
public sealed class RunwayOrbitProgram : GuideProgram {

    private const int Refinements = 8;
    private const double Close = 3_000;

    // Shifts of a planned burn in seconds past which it is another pass.
    private const double Same = 1_200;

    // Seconds before searching anew, and metres of flying aside that one more time round is worth.
    private const double Again = 60;
    private const double Patience = 250_000;

    // Seconds of a step through the burn, and steps at the most.
    private const double Step = 4;
    private const int MostSteps = 400;

    public override bool Update(GuideContext context, ref GuideState state) {

        var lead = context.Phase.Get("lead", 300);

        if (context.First) {

            state.EventTime = 0;

        }

        // Planned once settled on the orbit, again when a chance has gone by, and set right on the way there as the thrusters push the orbit about.
        if (context.Pad is not null && context.Vessel.Thrust <= 0 && context.Elapsed > 2 && context.Time > state.PartStart) {

            var when = state.EventTime;
            var known = when > context.Time;

            if (!known || !Settle(context, ref when, out state.MissAcross) || Math.Abs(when - state.EventTime) > Same) {

                when = Plan(context, lead, out state.MissAcross);

            }

            state.EventTime = when;
            state.PartStart = context.Time + Math.Max((when - lead - context.Time) / 2, Again);

        }

        state.Glide.Enter(GlideLeg.Wait, context.Time);
        state.Until = state.EventTime > 0 ? state.EventTime - lead : state.PartStart;
        state.Attitude = GuideMath.Attitude(double3.Normalize(context.Velocity), -context.Up);
        state.HasAttitude = true;
        state.Loose = true;
        state.Throttle = 0;
        state.Engines = 0;
        context.Vessel.StageLit[context.Stage] &= !state.Engaged;

        return state.EventTime > 0 && context.Time >= state.EventTime - lead;

    }

    // First moment to light the engines from which the runway is within reach, or 0 if none comes up in the time searched. A pass just after it that lies much closer is worth waiting for.
    private static double Plan(GuideContext context, double lead, out double across) {

        var phase = context.Phase;
        var body = context.Body;
        var mu = body.GravitationalParameter;
        var start = new StateVector(context.Position, context.Velocity);
        var orbit = OrbitalElements.FromState(start, mu);
        var period = orbit.Period(mu);

        across = 0;

        if (!double.IsFinite(period) || orbit.Periapsis < body.Radius + AirMeeting.Interface) {

            return 0;

        }

        var when = context.Time + lead + phase.Get("rest", 120);
        var latest = when + phase.Get("searchDays", 2) * 86_400;
        var reach = phase.Get("crossRange", 1_400_000);
        var best = 0.0;
        var least = double.PositiveInfinity;
        var waited = 0;

        while (when < latest) {

            if (Settle(context, ref when, out var aside, true) && Math.Abs(aside) < reach && Math.Abs(aside) + waited * Patience < least) {

                (best, least, across) = (when, Math.Abs(aside) + waited * Patience, aside);

            }

            waited += best > 0 ? 1 : 0;

            if (waited > 3) {

                break;

            }

            when += period * 0.5;

        }

        return best;

    }

    // Shifts a time to light the engines to where the way left from the air is right, always on if need be, and says how far aside the runway then lies.
    private static bool Settle(GuideContext context, ref double when, out double aside, bool on = false) {

        var body = context.Body;
        var start = new StateVector(context.Position, context.Velocity);
        var push = context.FullThrust(0, out var flow);
        var period = OrbitalElements.FromState(start, body.GravitationalParameter).Period(body.GravitationalParameter);
        var rate = 2 * Math.PI / period - body.AngularVelocity.Length() * Math.Cos(start.Inclination(body.AngularVelocity));

        aside = double.PositiveInfinity;

        for (var i = 0; i < Refinements; i++) {

            (var over, aside) = Miss(context, context.System.Propagator.Propagate(start, body.GravitationalParameter, when - context.Time), when, push, flow);

            if (on && i == 0 && over > 0) {

                over -= 2 * Math.PI * body.Radius;

            }

            when -= over / (rate * body.Radius);

            if (Math.Abs(over) < Close) {

                return double.IsFinite(aside);

            }

        }

        return false;

    }

    // Metres by which a burn begun at a state brings it to the air too near the runway, and that the runway lies left of its way.
    private static (double Over, double Aside) Miss(GuideContext context, StateVector state, double time, double push, double flow) {

        var phase = context.Phase;
        var body = context.Body;
        var mu = body.GravitationalParameter;
        var radius = body.Radius + AirMeeting.Interface;
        var angle = phase.Get("angle", 1.2) * Math.PI / 180;
        var mass = context.Mass;

        // The burn takes minutes, so it is flown through rather than taken as a knock.
        for (var i = 0; i < MostSteps && push > 0 && !AirMeeting.Steep(mu, radius, state, angle) && mass > context.Mass * 0.5; i++) {

            var way = double3.Normalize(state.Velocity);
            var slow = push / mass;
            var near = AirMeeting.Steep(mu, radius, new StateVector(state.Position, state.Velocity - way * (slow * Step)), angle);
            var step = near ? Math.Min(AirMeeting.Slowing(mu, radius, state, angle) / slow, Step) : Step;
            var middle = state.Position + state.Velocity * (step / 2);

            state.Velocity += (middle * (-mu / Math.Pow(middle.Length(), 3)) - way * slow) * step;
            state.Position = middle + state.Velocity * (step / 2);
            mass -= flow * step;
            time += step;

            if (near) {

                break;

            }

        }

        var seconds = AirMeeting.Seconds(mu, radius, state);

        if (!double.IsFinite(seconds)) {

            return (0, double.PositiveInfinity);

        }

        var meeting = context.System.Propagator.Propagate(state, mu, seconds);
        var normal = double3.Normalize(double3.Cross(meeting.Position, meeting.Velocity));
        var place = double3.Normalize(meeting.Position);

        time += seconds;

        var now = body.RotationAt(time) * double3.Normalize(context.Pad!.Center);
        var then = body.RotationAt(time + phase.Get("glide", 1_890)) * double3.Normalize(context.Pad.Center);
        var away = GuideMath.Angle(place, now) * Math.Sign(double3.Dot(double3.Cross(normal, place), now));

        return (phase.Get("range", 8_150_000) - away * body.Radius, Math.Asin(Math.Clamp(double3.Dot(then, normal), -1, 1)) * body.Radius);

    }

}

// Brakes until its way meets the air at the angle an entry begins at.
public sealed class RunwayDeorbitProgram : GuideProgram {

    private const int Wait = 0;
    private const int Fire = 1;
    private const int Rest = 2;

    // Seconds the engines take to run down.
    private const double Quiet = 4;

    public override bool Update(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var vessel = context.Vessel;
        var backward = double3.Normalize(-context.Velocity);
        var mu = context.Body.GravitationalParameter;
        var radius = context.Body.Radius + AirMeeting.Interface;
        var angle = phase.Get("angle", 1.2) * Math.PI / 180;
        var here = new StateVector(context.Position, context.Velocity);

        state.Glide.Enter(GlideLeg.Burn, context.Time);
        state.Attitude = GuideMath.Attitude(backward, context.Up);
        state.HasAttitude = true;
        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 1;
        state.Throttle = 0;
        state.ToGo = state.Part == Rest ? 0 : AirMeeting.Slowing(mu, radius, here, angle);

        if (state.Part == Wait) {

            var cycle = context.Engine.Cycle;

            if (context.Time < state.EventTime - Thrusters.SettleSeconds - cycle.MainAt - cycle.Rise / 2 || GuideMath.Angle(context.Nose, backward) > 0.15) {

                return false;

            }

            state.Part = Fire;
            state.PartStart = context.Time;
            state.Goal = state.ToGo;

        }

        if (state.Part == Fire) {

            var made = vessel.Thrust / context.Mass;
            var dry = Array.TrueForAll(context.StageDefinition.Engines, e => vessel.Engines[e].Starved || vessel.Engines[e].Failed || !vessel.EngineOn[e]);

            state.EventTime = context.Time + (made > 0.01 ? state.ToGo / made : 0);
            state.Throttle = phase.Get("throttle", 1);

            if (state.ToGo > made * context.Engine.Cycle.TailPush && !dry) {

                return false;

            }

            state.Part = Rest;
            state.PartStart = context.Time;

        }

        state.Throttle = 0;
        vessel.StageLit[context.Stage] &= !state.Engaged;

        return vessel.Thrust <= 0 && context.Time - state.PartStart > Quiet;

    }

}
