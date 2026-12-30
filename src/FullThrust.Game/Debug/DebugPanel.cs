using Brutal.ImGuiApi;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Diagnostics;
using FullThrust.Core.Flight;
using FullThrust.Core.Simulation;
using FullThrust.Game.Controls;
using FullThrust.Game.Flight;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Debug;

// F3: what a frame costs, and what has no key: the free camera, failures, the launch pad's parts and starting over.
public sealed class DebugPanel {

    private const int PassesShown = 3;

    private static readonly Mishap[] Mishaps = Enum.GetValues<Mishap>();

    private readonly FrameStats _stats;
    private readonly Renderer _renderer;
    private readonly FlightController _flight;
    private readonly CelestialBody _home;
    private readonly SimulationClock _clock;
    private readonly CameraController _camera;

    public DebugPanel(FrameStats stats, Renderer renderer, FlightController flight, CelestialBody home, SimulationClock clock, CameraController camera) {

        _stats = stats;
        _renderer = renderer;
        _flight = flight;
        _home = home;
        _clock = clock;
        _camera = camera;

    }

    public void Draw() {

        ImGui.SetNextWindowPos(new float2(10, 10), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(340, 420), ImGuiCond.FirstUseEver);

        if (ImGui.Begin("Debug"u8)) {

            ImGui.Text($"{_stats.Fps:F0} FPS  GPU {_renderer.Profiler.FrameMs:F1} ms");
            ImGui.PlotLines("##frametimes"u8, _stats.History, _stats.HistoryOffset, ""u8, 0, 33.3f, new float2(-1, 30));

            DrawCostliestPasses();
            DrawCamera();

            if (_flight.Vehicle is { } vehicle && _flight.Models is { } models && ImGui.Button($"Reset {vehicle.Name} to pad")) {

                _flight.Spawn(vehicle, models, _home, _clock.UniversalTime);

            }

            if (_flight.Simulation.Focus is { } vessel) {

                DrawMishaps(vessel);
                DrawPad(vessel);

            }

        }

        ImGui.End();

    }

    private void DrawCostliestPasses() {

        var profiler = _renderer.Profiler;
        var count = Math.Min(_renderer.Passes.Count, GpuProfiler.MaxScopes);

        foreach (var pass in Enumerable.Range(0, count).OrderByDescending(profiler.ScopeMs).Take(PassesShown)) {

            ImGui.TextDisabled($"{_renderer.Passes[pass].Name} {profiler.ScopeMs(pass):F2} ms");

        }

    }

    private void DrawCamera() {

        var free = _camera.IsFree;

        if (ImGui.Checkbox("Free camera"u8, ref free)) {

            _camera.SetFree(free, _clock.UniversalTime);

        }

        if (free) {

            ImGui.TextDisabled($"WASD, Q E, right mouse. Wheel: speed x{_camera.Fly.SpeedScale:G2}");

        }

    }

    private void DrawMishaps(Vessel vessel) {

        ImGui.SeparatorText("Failures"u8);

        for (var i = 0; i < Mishaps.Length; i++) {

            if (i % 4 != 0) {

                ImGui.SameLine();

            }

            if (ImGui.Button(Mishaps[i].ToString())) {

                _flight.Simulation.Cause(vessel, Mishaps[i]);

            }

        }

    }

    // Each slider sets where its part is heading.
    private void DrawPad(Vessel vessel) {

        if (_flight.Simulation.HomePad(vessel) is not { Standing: true } pad || !ImGui.CollapsingHeader("Launch pad"u8)) {

            return;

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
