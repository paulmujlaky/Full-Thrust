using Brutal.Numerics;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Flight.Guidance;

// Waits in orbit, nose along the way it flies.
public sealed class CoastProgram : GuideProgram {

    public override bool Update(GuideContext context, ref GuideState state) {

        var seconds = Seconds(context);

        state.Attitude = GuideMath.Attitude(double3.Normalize(context.Velocity), context.Up);
        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;
        state.EventTime = context.Vessel.Guide.PhaseStart + seconds;
        state.Until = state.EventTime;
        state.Loose = context.Phase.Steps.Count == 0;
        context.Vessel.StageLit[context.Stage] &= !state.Engaged;

        return context.Phase.Steps.Count == 0 && context.Elapsed >= seconds;

    }

    public override bool Ready(GuideContext context, in GuideState state) => context.Elapsed >= Seconds(context);

    // How long it waits: a while, or until so many hours before or after the arrival its way is laid for.
    private static double Seconds(GuideContext context) {

        var hours = context.Phase.Get("arrival", double.NaN);

        return double.IsNaN(hours) ? context.Phase.Get("seconds", 60) : context.Vessel.Guide.Arrive + hours * 3600 - context.Vessel.Guide.PhaseStart;

    }

}

// Changes the orbit's lowest and highest points, one burn for each that is off, at the opposite end of the orbit.
public sealed class TransferProgram : GuideProgram {

    private const int Plan = 0;
    private const int Wait = 1;
    private const int Burn = 2;

    // Metres a second below which a point that is off is not worth a burn.
    private const double Least = 4;

    // Places on the orbit to burn at, as `at` names them.
    private const int Now = 1;
    private const int Perigee = 2;
    private const int Apogee = 3;
    private const int Equator = 4;

    // Seconds from lighting the engines to a push worth counting, their propellant settled first.
    private const double Lead = Thrusters.SettleSeconds + 1.5;

    // Seconds past its place at which a burn that has not begun is put off.
    private const double Late = 60;

    // Below this eccentricity one place on the orbit is as good as another.
    private const double Round = 0.002;

    // Above it a burn near one end of the orbit cannot move that end.
    private const double Stretched = 0.05;

    // Share of the orbit's size by which a burn may turn the end it is at into the opposite one.
    private const double Turned = 0.001;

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

            // The orbit is not settled before the last burn has run down.
            if (context.Vessel.Thrust > 0) {

                state.Attitude = GuideMath.Attitude(along, context.Up);

                return false;

            }

            // The far point first, from down where a burn does most. Without one asked for it stays where it is.
            var raise = top > 0 && Cost(mu, orbit.Periapsis, orbit.Apoapsis, high) > Least;

            if (!raise && Cost(mu, orbit.Apoapsis, orbit.Periapsis, low) <= Least) {

                return true;

            }

            // A burn at one end of the orbit does nothing for that end.
            var at = (int)phase.Get("at", 0);
            var away = PlaceTime(context, orbit, (raise || top <= 0) && at != (raise ? Apogee : Perigee) ? at : 0, raise);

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
            state.Until = start - phase.Get("lead", 0);
            state.Loose = context.Time < start - phase.Get("lead", 0);

            if (context.Time < start && start - context.Time < 30_000_000) {

                return false;

            }

            state.Part = Burn;

        }

        state.EventTime = context.Time + spend;

        // Off its line it waits rather than push sideways, until it is too late for this time round.
        var aside = GuideMath.Angle(context.Nose, state.Attitude * double3.UnitY) > 0.15;

        state.Throttle = aside ? 0 : context.Limited(phase.Get("maxG", 4.5));

        if (aside && context.Vessel.Thrust <= 0 && context.Time > state.PartStart + spend / 2 + Late) {

            state.Part = Plan;

            return false;

        }

        var tail = context.Vessel.Thrust / context.Mass * context.Engine.Cycle.TailPush;

        // Past level with the other end, more push only moves the wrong one.
        var turned = Math.Sign(state.Bank) == -state.BankSign && state.BankSign * (radius / ((orbit.Periapsis + orbit.Apoapsis) / 2) - 1) > Turned;

        if (gain * Math.Sign(state.Bank) > tail && !turned) {

            return false;

        }

        // One point is right; the other may still need its own burn.
        state.Throttle = 0;
        context.Vessel.StageLit[context.Stage] = false;
        state.Part = Plan;

        return phase.Get("once", 0) > 0;

    }

    // Change of speed at one end of an orbit that moves its other end.
    private static double Cost(double mu, double here, double from, double to) => Math.Abs(Math.Sqrt(2 * mu * (1 / here - 1 / (here + to))) - Math.Sqrt(2 * mu * (1 / here - 1 / (here + from))));

    // Seconds until the vessel passes a place on its orbit: the one asked for, or the end where a burn moves the point that is off.
    private static double PlaceTime(GuideContext context, in OrbitalElements orbit, int place, bool raise) {

        // Time to turn round and settle the propellant.
        const double Turn = 60;

        var mu = context.Body.GravitationalParameter;
        var period = orbit.Period(mu);

        var wrong = orbit.Eccentricity > Stretched && raise == context.Position.Length() > (orbit.Periapsis + orbit.Apoapsis) / 2;

        if (place == Now && !wrong || !double.IsFinite(period) || place == 0 && orbit.Eccentricity < Round) {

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
