using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Game.Platform;

namespace FullThrust.Game.Flight;

// What the pilot's keys do to the vessel in focus.
public sealed partial class FlightController {

    private const double ThrottleRate = 0.6;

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

        if (actions.WasPressed(GameAction.NextStep)) {

            Proceed(vessel);

        }

        if (actions.WasPressed(GameAction.Assist)) {

            Simulation.Engage(vessel, _launching || !vessel.Guide.Engaged);
            _launching = false;

        }

        if (actions.WasPressed(GameAction.Catch)) {

            Simulation.Choose(vessel, CatchChoice.Catch);

        }

        if (actions.WasPressed(GameAction.Divert)) {

            Simulation.Choose(vessel, CatchChoice.Divert);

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

        if (actions.WasPressed(GameAction.Deploy)) {

            foreach (var group in vessel.Vehicle.Groups) {

                Simulation.ToggleGroup(vessel, group);

            }

        }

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

        if (!throttled) {

            return;

        }

        controls.Throttle = full ? 1 : cut ? 0 : Math.Clamp(controls.Throttle + ThrottleRate * realSeconds * lever, 0, 1);

        // Throttled right down its engines are off, so the next push of the lever is a relight.
        if (vessel.Situation == VesselSituation.Flying && vessel.ActiveStage is >= 0 and var stage && vessel.StageLit[stage] != controls.Throttle > 0) {

            Simulation.SetLit(vessel, stage, controls.Throttle > 0);

        }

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

                if (next != current && !next.IsDebris && next.Fate == VesselFate.Flying && !next.Spent) {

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
