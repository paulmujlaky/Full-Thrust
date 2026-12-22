using Brutal.ImGuiApi;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight;

namespace FullThrust.Game.Debug;

// The vehicle on the pad or in flight: what to launch, how it is doing, and the controls that have no key.
public sealed class FlightPanel : IDebugPanel {

    private readonly FlightController _flight;
    private readonly CelestialSystem _system;
    private readonly CelestialBody _home;
    private readonly SimulationClock _clock;

    public FlightPanel(FlightController flight, CelestialSystem system, CelestialBody home, SimulationClock clock) {

        _flight = flight;
        _system = system;
        _home = home;
        _clock = clock;

    }

    public string Title => "Flight";

    public bool Visible { get; set; } = true;

    public void Draw() {

        ImGui.SetNextWindowPos(new float2(30, 420), ImGuiCond.FirstUseEver);

        if (ImGui.Begin("Flight"u8)) {

            DrawVehicles();

            if (_flight.Simulation.Focus is { } vessel) {

                DrawState(vessel);
                DrawStages(vessel);
                DrawControls(vessel);
                DrawVessels(vessel);

            }

            DrawLog();

        }

        ImGui.End();

    }

    // One vehicle for now: the panel only puts it back on the pad.
    private void DrawVehicles() {

        if (_flight.Vehicle is { } vehicle && ImGui.Button($"Reset {vehicle.Name} to pad")) {

            _flight.Spawn(vehicle, _home, _clock.UniversalTime);

        }

    }

    private void DrawState(Vessel vessel) {

        var environment = vessel.Environment;
        var body = _system[environment.Body];
        var weight = vessel.Mass.Mass * environment.Gravity.Length();
        var up = double3.Normalize(vessel.CenterOfMass - _system.StateAt(body.Index, _flight.Simulation.Time).Position);

        ImGui.SeparatorText(vessel.Name);
        ImGui.Text($"{vessel.Situation}  altitude {Distance(environment.GroundAltitude < 20_000 ? environment.GroundAltitude : environment.Altitude)}  speed {environment.AirSpeed:F0} m/s");
        ImGui.Text($"climb {double3.Dot(environment.AirVelocity, up):F0} m/s  Mach {environment.Mach:F2}  Q {environment.DynamicPressure / 1000:F1} kPa");
        ImGui.Text($"mass {vessel.Mass.Mass / 1000:F1} t  thrust {vessel.Thrust / 1000:F0} kN  TWR {(weight > 0 ? vessel.Thrust / weight : 0):F2}");

        var orbit = _flight.Simulation.Orbit(vessel);

        if (orbit.IsClosed) {

            ImGui.Text($"apoapsis {Distance(orbit.Apoapsis - body.Radius)}  periapsis {Distance(orbit.Periapsis - body.Radius)}");

        } else {

            ImGui.Text($"escape  periapsis {Distance(orbit.Periapsis - body.Radius)}");

        }

    }

    private static string Distance(double metres) => Math.Abs(metres) < 10_000 ? $"{metres:F0} m" : $"{metres / 1000:F1} km";

    private void DrawStages(Vessel vessel) {

        var vehicle = vessel.Vehicle;

        for (var s = vessel.Stages.Length - 1; s >= 0; s--) {

            var stage = vehicle.Stages[s];

            if (!vessel.Stages[s] || stage.Tanks.Length == 0) {

                continue;

            }

            var capacity = 0.0;
            var running = 0;

            foreach (var t in stage.Tanks) {

                capacity += vehicle.Tanks[t].Capacity;

            }

            foreach (var e in stage.Engines) {

                running += vessel.Engines[e].Level > 0.5 ? 1 : 0;

            }

            var modes = stage.Data.EngineModes;
            var armed = vessel.StageLit[s] && running == 0 && vessel.Controls.Throttle < 0.005 ? "  (armed)" : "";

            ImGui.Text($"{stage.Data.Name}: {vessel.Propellant(s) / 1000:F1} t  {running}/{stage.Engines.Length} engines{armed}{(modes.Count > 0 ? $"  [{modes[vessel.StageMode[s]].Name}]" : "")}");
            ImGui.ProgressBar((float)(vessel.Propellant(s) / capacity), new float2(-1, 6), ""u8);

        }

    }

    private void DrawControls(Vessel vessel) {

        ImGui.SeparatorText("Controls"u8);

        var throttle = (float)vessel.Controls.Throttle;

        if (ImGui.SliderFloat("Throttle"u8, ref throttle, 0, 1, "%.2f"u8)) {

            vessel.Controls.Throttle = throttle;

        }

        if (_flight.Simulation.NextStepName(vessel) is { } next && ImGui.Button($"Stage: {next}")) {

            _flight.Simulation.Stage(vessel);

        }

        ImGui.Checkbox("SAS (T)"u8, ref vessel.Controls.Sas);
        ImGui.SameLine();
        ImGui.Checkbox("RCS (R)"u8, ref vessel.Controls.Rcs);
        ImGui.SameLine();

        var venting = vessel.Venting;

        if (ImGui.Checkbox("Vent (V)"u8, ref venting)) {

            _flight.Simulation.ToggleVent(vessel);

        }

        var groups = vessel.Vehicle.Groups;

        for (var g = 0; g < groups.Length; g++) {

            ImGui.SameLine();

            var deployed = vessel.GroupTarget[g] > 0.5;

            if (ImGui.Checkbox(groups[g], ref deployed)) {

                _flight.Simulation.ToggleGroup(vessel, groups[g]);

            }

        }

        ImGui.TextDisabled("Shift/Ctrl throttle, Z full, X idle, W/S pitch, A/D yaw, Q/E roll, Space stage"u8);
        ImGui.TextDisabled("I engines on/off, M engine set, G legs, F fins or flaps, V vent main tanks, [ ] switch vessel"u8);

    }

    private void DrawVessels(Vessel focus) {

        var vessels = _flight.Simulation.Vessels;

        if (vessels.Count < 2) {

            return;

        }

        ImGui.SeparatorText("Vessels"u8);

        foreach (var vessel in vessels) {

            if (!vessel.IsDebris && ImGui.RadioButton($"{vessel.Name}##{vessel.Id}", vessel == focus)) {

                _flight.Simulation.Focus = vessel;

            }

        }

    }

    private void DrawLog() {

        var log = _flight.Simulation.Log;

        if (log.Count == 0) {

            return;

        }

        ImGui.SeparatorText("Events"u8);

        foreach (var line in log) {

            ImGui.TextDisabled(line);

        }

    }

}
