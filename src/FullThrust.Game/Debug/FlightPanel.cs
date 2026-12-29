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

    private const int EventsShown = 3;

    private static readonly Mishap[] Mishaps = Enum.GetValues<Mishap>();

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

        ImGui.SetNextWindowPos(new float2(10, 355), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(340, 330), ImGuiCond.FirstUseEver);

        if (ImGui.Begin("Flight##panel"u8)) {

            DrawVehicles();

            if (_flight.Simulation.Focus is { } vessel) {

                DrawState(vessel);
                DrawStages(vessel);
                DrawControls(vessel);
                DrawMishaps(vessel);
                DrawPad();
                DrawVessels(vessel);

            }

            DrawLog();

        }

        ImGui.End();

    }

    private void DrawVehicles() {

        if (_flight.Vehicle is { } vehicle && _flight.Models is { } models && ImGui.Button($"Reset {vehicle.Name} to pad")) {

            _flight.Spawn(vehicle, models, _home, _clock.UniversalTime);

        }

    }

    private void DrawState(Vessel vessel) {

        var environment = vessel.Environment;
        var body = _system[environment.Body];
        var up = double3.Normalize(vessel.CenterOfMass - _system.StateAt(body.Index, _flight.Simulation.Time).Position);

        ImGui.SeparatorText(vessel.Name);
        ImGui.Text($"{Distance(environment.GroundAltitude < 20_000 ? environment.GroundAltitude : environment.Altitude)}  {environment.AirSpeed:F0} m/s  climb {double3.Dot(environment.AirVelocity, up):F0} m/s");
        ImGui.Text($"Mach {environment.Mach:F2}  Q {environment.DynamicPressure / 1000:F1} kPa");

        var orbit = _flight.Simulation.Orbit(vessel);

        if (orbit.IsClosed) {

            ImGui.Text($"Ap {Distance(orbit.Apoapsis - body.Radius)}  Pe {Distance(orbit.Periapsis - body.Radius)}");

        } else {

            ImGui.Text($"Escape  Pe {Distance(orbit.Periapsis - body.Radius)}");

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

            var armed = vessel.StageLit[s] && running == 0 && vessel.Controls.Throttle < 0.005 ? "  (armed)" : "";

            ImGui.Text($"{stage.Data.Name}: {vessel.Propellant(s) / 1000:F1} t  {running}/{vessel.EngineCount[s]} of {stage.Engines.Length} engines{armed}");
            ImGui.ProgressBar((float)(vessel.Propellant(s) / capacity), new float2(-1, 6), ""u8);

            foreach (var t in stage.Tanks) {

                var gas = vessel.Gas[t];

                ImGui.Text($"  {vehicle.Tanks[t].Propellant}{(vehicle.Tanks[t].Reserve ? " reserve" : "")} gas: {gas.Pressure / 1e5:F2} bar  {gas.Mass:F0} kg  {gas.Temperature:F0} K");

            }

            ImGui.Text($"  Open:{Open(vessel, s)}");

        }

    }

    // The ports open now, by index and what they are for.
    private static string Open(Vessel vessel, int stage) {

        var text = "";

        for (var p = 0; p < vessel.Valves.Length; p++) {

            var port = vessel.Vehicle.Ports[p];

            text += port.Stage == stage && vessel.Valves[p].Level > 0 ? $" {port.Kind}{p}" : "";

        }

        return text;

    }

    private void DrawControls(Vessel vessel) {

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

    }

    private void DrawMishaps(Vessel vessel) {

        if (!ImGui.CollapsingHeader("Failures"u8)) {

            return;

        }

        for (var i = 0; i < Mishaps.Length; i++) {

            if (i % 4 != 0) {

                ImGui.SameLine();

            }

            if (ImGui.Button(Mishaps[i].ToString())) {

                _flight.Simulation.Cause(vessel, Mishaps[i]);

            }

        }

    }

    // The parts of the launch pad worked by hand; each slider sets where its part is heading.
    private void DrawPad() {

        foreach (var pad in _flight.Simulation.Pads) {

            if (pad.Body != _home.Index || !pad.Standing || !ImGui.CollapsingHeader("Launch pad"u8, ImGuiTreeNodeFlags.DefaultOpen)) {

                continue;

            }

            for (var c = 0; c < pad.Data.Channels.Count; c++) {

                if (pad.Data.Channels[c].Label is not { } label) {

                    continue;

                }

                var target = (float)pad.Target(c);

                if (ImGui.SliderFloat(label, ref target, 0, 1, $"{pad.Value(c) * 100:F0}%%")) {

                    pad.Set(c, target);

                }

            }

        }

    }

    private void DrawVessels(Vessel focus) {

        var vessels = _flight.Simulation.Vessels;

        if (vessels.Count < 2) {

            return;

        }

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

        ImGui.Separator();

        for (var i = Math.Max(0, log.Count - EventsShown); i < log.Count; i++) {

            ImGui.TextDisabled(log[i]);

        }

    }

}
