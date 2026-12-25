using Brutal.Numerics;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Flight.Guidance;

// Waits in orbit, nose along the way it flies.
public sealed class CoastProgram : GuideProgram {

    public override bool Update(GuideContext context, ref GuideState state) {

        var seconds = context.Phase.Get("seconds", 60);

        state.Attitude = GuideMath.Attitude(double3.Normalize(context.Velocity), context.Up);
        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;
        state.EventTime = context.Vessel.Guide.PhaseStart + seconds;
        context.Vessel.StageLit[context.Stage] &= !state.Engaged;

        return context.Phase.Steps.Count == 0 && context.Elapsed >= seconds;

    }

    public override bool Ready(GuideContext context, in GuideState state) => context.Elapsed >= context.Phase.Get("seconds", 60);

}

// Changes the orbit's lowest and highest points, one burn for each that is off, at the opposite end of the orbit.
public sealed class TransferProgram : GuideProgram {

    private const int Plan = 0;
    private const int Wait = 1;
    private const int Burn = 2;

    // Metres either point may be off by, or this share of its height if that is more.
    private const double Near = 3_000;
    private const double NearShare = 0.02;
    private const double NearLow = 0.12;

    // Seconds from lighting the engines to a push worth counting, their propellant settled first.
    private const double Lead = Thrusters.SettleSeconds + 1.5;

    // Below this eccentricity one place on the orbit is as good as another.
    private const double Round = 0.002;

    public override bool Update(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var body = context.Body;
        var mu = body.GravitationalParameter;
        var orbit = OrbitalElements.FromState(new StateVector(context.Position, context.Velocity), mu);
        var low = phase.Get("perigee", 200_000) + body.Radius;
        var top = phase.Get("apogee", 0);
        var high = Math.Max(top + body.Radius, low);
        var along = double3.Normalize(context.Velocity);

        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 1;
        state.HasAttitude = true;

        if (state.Part == Plan) {

            state.Throttle = 0;
            context.Vessel.StageLit[context.Stage] &= !state.Engaged;

            // The far point first, from down where a burn does most. Without one asked for it stays where it is.
            var raise = top > 0 && Math.Abs(orbit.Apoapsis - high) > Math.Max(Near, top * NearShare);

            if (!raise && Math.Abs(orbit.Periapsis - low) <= Math.Max(Near, (low - body.Radius) * NearLow)) {

                return true;

            }

            var away = PlaceTime(context, orbit, raise || top <= 0 ? (int)phase.Get("at", 0) : 0, raise);

            state.Goal = raise ? high : low;
            state.BankSign = raise ? 1 : -1;
            state.Bank = state.Goal - (raise ? orbit.Apoapsis : orbit.Periapsis);
            state.PartStart = context.Time + away;
            state.Part = Wait;

        }

        // Where it burns the speed for the new orbit follows from its size: the point left behind stays put.
        var radius = context.Position.Length();
        var other = state.BankSign > 0 ? Math.Min(orbit.Periapsis, state.Goal) : Math.Max(orbit.Apoapsis, state.Goal);
        var axis = (state.Goal + (state.Part == Burn ? other : radius)) / 2;
        var wanted = Math.Sqrt(Math.Max(mu * (2 / radius - 1 / axis), 0));
        var gain = wanted - context.Velocity.Length();
        var full = context.FullThrust(context.Pressure, out var flow);
        var spend = full > 0 ? context.Mass * (1 - Math.Exp(-Math.Abs(gain) * flow / full)) / flow : 0;

        state.ToGo = Math.Abs(gain);
        state.Attitude = GuideMath.Attitude(along * Math.Sign(state.Bank), context.Up);

        if (state.Part == Wait) {

            var start = state.PartStart - spend / 2 - Lead;

            state.Throttle = 0;
            state.EventTime = start;

            if (context.Time < start && start - context.Time < 30_000_000) {

                return false;

            }

            state.Part = Burn;

        }

        state.EventTime = context.Time + spend;

        // Off its line it waits rather than push sideways.
        state.Throttle = GuideMath.Angle(context.Nose, state.Attitude * double3.UnitY) > 0.15 ? 0 : context.Limited(phase.Get("maxG", 4.5));

        var tail = context.Vessel.Thrust / context.Mass * context.Vessel.Vehicle.Engines[context.StageDefinition.Engines[0]].Engine.Data.Cycle.TailPush;

        if (gain * Math.Sign(state.Bank) > tail) {

            return false;

        }

        // One point is right; the other may still need its own burn.
        state.Throttle = 0;
        context.Vessel.StageLit[context.Stage] = false;
        state.Part = Plan;

        return phase.Get("once", 0) > 0;

    }

    // Seconds until the vessel passes a place on its orbit: the one asked for, or the end where a burn moves the point that is off.
    private static double PlaceTime(GuideContext context, in OrbitalElements orbit, int place, bool raise) {

        // now, perigee, apogee, equator.
        const int Now = 1;
        const int Perigee = 2;
        const int Apogee = 3;
        const int Equator = 4;

        // Time to turn round and settle the propellant.
        const double Turn = 60;

        var mu = context.Body.GravitationalParameter;
        var period = orbit.Period(mu);

        if (place == Now || !double.IsFinite(period) || place == 0 && orbit.Eccentricity < Round) {

            return Turn;

        }

        if (place == Equator) {

            var pole = double3.Normalize(context.Body.AngularVelocity);
            var start = new StateVector(context.Position, context.Velocity);
            var last = double3.Dot(context.Position, pole);
            var step = period / 720;

            for (var t = step; t < period; t += step) {

                var height = double3.Dot(context.System.Propagator.Propagate(start, mu, t).Position, pole);

                if (height * last <= 0 && t > Turn * 2) {

                    return t - step * Math.Abs(height) / Math.Max(Math.Abs(height) + Math.Abs(last), 1e-6);

                }

                last = height;

            }

            return Turn;

        }

        var mean = Mean(orbit.TrueAnomaly, orbit.Eccentricity);
        var end = place == Perigee || place != Apogee && raise ? 0 : Math.PI;
        var ahead = (end - mean) / (2 * Math.PI);

        ahead -= Math.Floor(ahead);

        var seconds = ahead * period;

        return seconds < Turn ? seconds + period : seconds;

    }

    // Mean anomaly of a true one.
    private static double Mean(double anomaly, double eccentricity) {

        var eccentric = 2 * Math.Atan2(Math.Sqrt(1 - eccentricity) * Math.Sin(anomaly / 2), Math.Sqrt(1 + eccentricity) * Math.Cos(anomaly / 2));

        return eccentric - eccentricity * Math.Sin(eccentric);

    }

}
