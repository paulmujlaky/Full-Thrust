using Brutal.Numerics;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// How far time may be passed over without simulating it, and what comes then.
public sealed partial class FlightSimulation {

    // Metres over the air, or the highest ground without any, at which simulating begins.
    private const double Above = 1_000;

    // How far ahead a rule is looked for in seconds at most, and in how many steps.
    private const double RuleAhead = 86_400;
    private const int RuleSteps = 180;

    private readonly string[] _near;

    public WarpGate Gate {

        get {

            var gate = WarpGate.Open;

            foreach (var vessel in _vessels) {

                var (time, reason) = Due(vessel);

                if (time <= Time) {

                    time = Time;

                }

                var own = vessel == Focus;

                // Something is named rather by what the craft in focus does than by any other.
                if (time < gate.Time || own && time == gate.Time) {

                    gate = gate with { Time = time, Reason = reason, ByHand = own && !vessel.Guide.Engaged };

                }

                if (own) {

                    gate = gate with { Watch = Watched(vessel, time) };

                }

            }

            return gate;

        }

    }

    // Universal time warp must stop at, or infinity; now where everything needs simulating.
    public double WarpLimit => Gate.Time;

    public bool Allows(TimeWarpMode mode, double rate, out string reason) {

        reason = "";

        if (rate <= 1) {

            return true;

        }

        if (mode == TimeWarpMode.Rails) {

            var gate = Gate;

            reason = gate.Time > Time ? "" : gate.Reason;

            return gate.Time > Time;

        }

        // What is worked out beside the game would come too late.
        if (_vessels.Exists(v => v.Guide.Solving is { IsCompleted: false })) {

            reason = "Planning burn";

            return false;

        }

        return true;

    }

    // When there is something to see of a vessel, up to which it only turns and waits.
    private double Watched(Vessel vessel, double due) {

        if (vessel.UnderPower || vessel.Pending.Count > 0 || Aloft(vessel) && _system[vessel.Environment.Body].InAtmosphere(vessel.Environment.Altitude)) {

            return Time;

        }

        return vessel.Guide.Engaged && !vessel.Spent && vessel.Guide.EventTime > Time ? vessel.Guide.EventTime : due;

    }

    // When a vessel next needs simulating, and why.
    private (double Time, string Reason) Due(Vessel vessel) {

        if (vessel.UnderPower) {

            return (Time, "Engines running");

        }

        if (vessel.Settle > 0 || About(vessel)) {

            return (Time, "Thrusters firing");

        }

        if (Aloft(vessel) && _system[vessel.Environment.Body].InAtmosphere(vessel.Environment.Altitude)) {

            return (Time, "In the air");

        }

        var due = (Time: double.PositiveInfinity, Reason: "");

        void Take(double time, string reason) => due = time < due.Time ? (time, reason) : due;

        foreach (var (time, _) in vessel.Pending) {

            Take(time, "Next step");

        }

        if (vessel.Fate != VesselFate.Flying || vessel.IsDebris || vessel.Situation == VesselSituation.Docked) {

            return due;

        }

        if (!vessel.Guide.Engaged && (vessel.Controls.Input != double3.Zero || vessel.Controls.Translate != double3.Zero)) {

            return (Time, "Turning");

        }

        if (vessel.Guide.Engaged && !vessel.Spent) {

            Take(vessel.Guide.Until, vessel.Phase!.Name);

        }

        if (due.Time <= Time || !Aloft(vessel)) {

            return due;

        }

        var (clear, near) = Clear(vessel);

        Take(Time + clear, near);

        var rules = vessel.Vehicle.Data.Rules;

        for (var r = 0; r < rules.Count && due.Time > Time; r++) {

            if (Minds(vessel, r)) {

                Take(Comes(vessel, rules[r].When, due.Time), rules[r].Name);

            }

        }

        return due;

    }

    // Neither held by anything nor lying about.
    private static bool Aloft(Vessel vessel) => vessel.Situation is not (VesselSituation.Held or VesselSituation.Docked) && !vessel.IsDebris && !Resting(vessel);

    // Pushed by its thrusters, or told to light its engines, which are only waiting for their propellant.
    private static bool About(Vessel vessel) => vessel.Shove != double3.Zero || vessel.Controls.Throttle > 0.005 && Array.Exists(vessel.Vehicle.Engines, e => vessel.Stages[e.Stage] && vessel.StageLit[e.Stage] && vessel.EngineOn[e.Index] && !vessel.Engines[e.Index].Failed && !vessel.Engines[e.Index].Starved);

    private static bool Resting(Vessel vessel) => vessel.Environment.GroundAltitude < RestingAltitude && vessel.Environment.AirSpeed < RestingSpeed;

    // Seconds in which a vessel left alone surely meets neither air nor ground, and what is in its way then.
    private (double Seconds, string Reason) Clear(Vessel vessel) {

        var world = new StateVector(vessel.CenterOfMass, vessel.Velocity);
        var clear = (Seconds: double.PositiveInfinity, Reason: "");

        foreach (var body in _system.Bodies) {

            var seen = SpacePath.From(_system, body, world, Time);
            var shell = body.Radius + (body.AtmosphereModel?.Height ?? body.Terrain?.MaxHeight ?? 0) + Above;

            if (body.Index == vessel.Environment.Body && SpacePath.Plain(body, OrbitalElements.FromState(seen, body.GravitationalParameter))) {

                return (AirMeeting.Seconds(body.GravitationalParameter, shell, seen), body.HasAtmosphere ? "Entry" : _near[body.Index]);

            }

            if (SpacePath.Clear(body, shell, seen) is var seconds && seconds < clear.Seconds) {

                clear = (seconds, _near[body.Index]);

            }

        }

        return clear;

    }

    // When a rule comes true for a craft that only coasts, or `until` if not by then.
    private double Comes(Vessel vessel, ConditionData when, double until) {

        if (when.Of is not ("time" or "arrival" or "altitude" or "height" or "speed")) {

            return until;

        }

        if (Holds(vessel, when)) {

            return Time;

        }

        if (when.Of == "time") {

            return when.Above ? vessel.LiftoffTime + when.Value : until;

        }

        if (when.Of == "arrival") {

            return !when.Above && vessel.Guide.EventTime > Time ? vessel.Guide.EventTime - when.Value : until;

        }

        var body = _system[vessel.Environment.Body];
        var start = SpacePath.From(_system, body, new StateVector(vessel.CenterOfMass, vessel.Velocity), Time);
        var last = Math.Min(until, Time + RuleAhead);

        bool True(double time) {

            var state = _system.Propagator.Propagate(start, body.GravitationalParameter, time - Time);
            var value = when.Of == "speed" ? (state.Velocity - double3.Cross(body.AngularVelocity, state.Position)).Length() : state.Position.Length() - body.Radius;

            return when.Above ? value > when.Value : value <= when.Value;

        }

        for (var i = 1; i <= RuleSteps; i++) {

            var (before, after) = (double.Lerp(Time, last, (i - 1.0) / RuleSteps), double.Lerp(Time, last, i / (double)RuleSteps));

            if (!True(after)) {

                continue;

            }

            while (after - before > 0.01) {

                var middle = (before + after) / 2;

                (before, after) = True(middle) ? (before, middle) : (middle, after);

            }

            return before;

        }

        return last;

    }

}
