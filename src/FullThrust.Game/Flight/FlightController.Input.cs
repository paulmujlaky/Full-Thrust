using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Game.Platform;

namespace FullThrust.Game.Flight;

// What the pilot's keys do to the vessel in focus.
public sealed partial class FlightController {

    private const double ThrottleRate = 0.6;

    // Seconds a way out of the climb stays on offer.
    private const double OfferTime = 10;

    private double _offeredFor;

    // Seconds within which the key that destroys the vehicle has to be pressed again.
    private const double ArmedTime = 2.5;

    private double _armedFor;

    // Whether the next press destroys the vehicle.
    public bool Armed => _armedFor > 0;

    // The way out of the climb that a key would take now, and whether there is none after it.
    public AbortMode Offered { get; private set; }

    public bool OfferedLast { get; private set; }

    // Which way the display's buttons push the vessel, along its own axes, for the frame to come.
    public double3 Push { get; set; }

    // Only while the camera follows the vessel, as the free camera uses the same keys.
    public void HandleInput(ActionMap actions, double realSeconds) {

        if (Lost is not null || Simulation.Focus is not { Fate: VesselFate.Flying } vessel) {

            return;

        }

        if (_launching && vessel.Situation != VesselSituation.Held) {

            _launching = false;
            Simulation.Engage(vessel, false);

        }

        HandleStick(vessel, actions, realSeconds);
        vessel.Controls.Translate = Push;
        Push = double3.Zero;

        if (actions.WasPressed(GameAction.NextStep)) {

            Proceed(vessel);

        }

        if (actions.WasPressed(GameAction.Assist)) {

            Simulation.Engage(vessel, _launching || !vessel.Guide.Engaged);
            _launching = false;

        }

        _armedFor -= realSeconds;

        if (actions.WasPressed(GameAction.Terminate) && vessel.Situation != VesselSituation.Docked) {

            if (Armed) {

                _armedFor = 0;
                Simulation.Terminate(vessel);

                return;

            }

            _armedFor = ArmedTime;

        }

        _offeredFor -= realSeconds;

        if (_offeredFor <= 0 || Offered != AbortMode.None && !Simulation.AbortModes(vessel).Contains(Offered)) {

            Offered = AbortMode.None;

        }

        if (actions.WasPressed(GameAction.Catch)) {

            if (Offered != AbortMode.None) {

                Simulation.Abort(vessel, Offered);
                Offered = AbortMode.None;

            } else {

                Simulation.Choose(vessel, CatchChoice.Catch);

            }

        }

        if (actions.WasPressed(GameAction.Divert)) {

            Simulation.Choose(vessel, CatchChoice.Divert);
            Offer(vessel);

        }

        if (actions.WasPressed(GameAction.FewerEngines)) {

            Simulation.StepEngines(vessel, -1);

        }

        if (actions.WasPressed(GameAction.MoreEngines)) {

            Simulation.StepEngines(vessel, 1);

        }

        if (actions.WasPressed(GameAction.Hold)) {

            vessel.Controls.Sas = !vessel.Controls.Sas;
            vessel.SasTarget = vessel.Rotation;

        }

        if (actions.WasPressed(GameAction.Thrusters)) {

            vessel.Controls.Rcs = !vessel.Controls.Rcs;

        }

        if (actions.WasPressed(GameAction.Vent)) {

            Simulation.ToggleVent(vessel);

        }

        if (actions.WasPressed(GameAction.Deploy) && vessel.Winged) {

            if (Next(vessel) is { } part) {

                Simulation.ToggleGroup(vessel, part);

            }

        } else if (actions.WasPressed(GameAction.Deploy)) {

            foreach (var group in vessel.Vehicle.Groups) {

                Simulation.ToggleGroup(vessel, group);

            }

        }

    }

    public const string Gear = "gear";
    private const string Chute = "chute";

    // Mach number under which the wheels may come out.
    private const double GearMach = 0.6;

    private bool _braking;

    // One after the other, best first, and then none.
    private void Offer(Vessel vessel) {

        var open = Simulation.AbortModes(vessel);
        var next = 0;

        for (var i = 0; i < open.Count; i++) {

            next = open[i] == Offered ? i + 1 : next;

        }

        Offered = next < open.Count ? open[next] : AbortMode.None;
        OfferedLast = next >= open.Count - 1;
        _offeredFor = OfferTime;

    }

    // Touching the stick or the throttle takes back control from the assist.
    private void HandleStick(Vessel vessel, ActionMap actions, double realSeconds) {

        // The belly faces +X, so W tips the nose towards it about Z and D turns the nose to the right about X.
        var stick = new double3(actions.Axis(GameAction.YawLeft, GameAction.YawRight), actions.Axis(GameAction.RollLeft, GameAction.RollRight), actions.Axis(GameAction.PitchDown, GameAction.PitchUp));
        var lever = actions.Axis(GameAction.ThrottleDown, GameAction.ThrottleUp);
        var full = actions.WasPressed(GameAction.FullThrottle);
        var cut = actions.WasPressed(GameAction.CutThrottle);
        var throttled = lever != 0 || full || cut;

        if (vessel.Situation == VesselSituation.Held && vessel.Guide.Engaged) {

            return;

        }

        if (stick != double3.Zero || throttled) {

            Simulation.Engage(vessel, false);

        }

        ref var controls = ref vessel.Controls;

        controls.Input = stick;

        if (vessel is { Winged: true, Gliding: true }) {

            HandleBrake(vessel, full ? -1 : cut ? 1 : -lever * realSeconds, full || cut);
            return;

        }

        if (!throttled) {

            return;

        }

        controls.Throttle = full ? 1 : cut ? 0 : Math.Clamp(controls.Throttle + ThrottleRate * realSeconds * lever, 0, 1);

        // Throttled right down its engines are off, so the next push of the lever is a relight.
        if (vessel.Situation == VesselSituation.Flying && vessel.ActiveStage is >= 0 and var stage && vessel.StageLit[stage] != controls.Throttle > 0) {

            Simulation.SetLit(vessel, stage, controls.Throttle > 0);

        }

    }

    // What a glider's pilot lowers next: the wheels, and on them the chute.
    public string? Next(Vessel vessel) {

        if (vessel.Guide.Engaged || !vessel.Winged || !vessel.Gliding) {

            return null;

        }

        var part = vessel.WheelsDown > 0 ? Chute : Gear;

        return vessel.Vehicle.GroupIndex(part) is >= 0 and var group && vessel.GroupTarget[group] < 0.5 && (part == Chute || vessel.Environment.Mach < GearMach) ? part : null;

    }

    // The lever works the speedbrake in a glide. Until it is touched that opens as the guidance would have it.
    private void HandleBrake(Vessel vessel, double change, bool whole) {

        _braking = !vessel.Guide.Engaged && (_braking || change != 0);

        if (vessel.Guide.Engaged || vessel.Vehicle.GroupIndex("speedbrake") is not (>= 0 and var group)) {

            return;

        }

        ref var target = ref vessel.GroupTarget[group];

        target = !_braking ? vessel.Guide.Glide.BrakeWanted : whole ? Math.Max(change, 0) : Math.Clamp(target + ThrottleRate * change, 0, 1);

    }

    private void Proceed(Vessel vessel) {

        if (vessel.Situation == VesselSituation.Held && !vessel.Guide.Engaged) {

            _launching = true;
            Simulation.Engage(vessel, true);

        }

        Simulation.Stage(vessel);

    }

    // Another vehicle still flying, if there is one.
    public Vessel? Other {

        get {

            var vessels = Simulation.Vessels;
            var current = Lost is null ? Simulation.Focus : null;
            var from = current is null ? -1 : IndexOf(vessels, current);

            // Round the list from the one in focus, so that switching on and on comes past them all.
            for (var i = 1; i <= vessels.Count; i++) {

                var next = vessels[(from + i) % vessels.Count];

                if (next != current && !next.IsDebris && next.Fate == VesselFate.Flying && next.Situation != VesselSituation.Docked && !next.Spent) {

                    return next;

                }

            }

            return null;

        }

    }

    private static int IndexOf(IReadOnlyList<Vessel> vessels, Vessel vessel) {

        for (var i = 0; i < vessels.Count; i++) {

            if (vessels[i] == vessel) {

                return i;

            }

        }

        return -1;

    }

    public void SwitchVehicle() {

        if (Other is { } other) {

            Lost = null;
            Simulation.Focus = other;

        }

    }

}
