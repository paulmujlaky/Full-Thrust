using Brutal.ImGuiApi;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Simulation;
using FullThrust.Game.Controls;

namespace FullThrust.Game.Debug;

// Time, camera focus, orbit lines and the bodies of the system.
public sealed class WorldPanel : IDebugPanel {

    private readonly CelestialSystem _system;
    private readonly OrbitDebugDraw _orbits;
    private readonly CameraController _camera;
    private readonly TimeWarpController _warp;
    private readonly SimulationClock _clock;

    public WorldPanel(CelestialSystem system, OrbitDebugDraw orbits, CameraController camera, TimeWarpController warp, SimulationClock clock) {

        _system = system;
        _orbits = orbits;
        _camera = camera;
        _warp = warp;
        _clock = clock;

    }

    public string Title => "World";

    public bool Visible { get; set; } = true;

    public void Draw() {

        ImGui.SetNextWindowPos(new float2(730, 30), ImGuiCond.FirstUseEver);

        if (ImGui.Begin("World"u8)) {

            DrawTime();
            DrawCamera();
            DrawOrbitLines();
            DrawBodies();

        }

        ImGui.End();

    }

    private void DrawTime() {

        var (d, h, m, s) = TimeFormat.Split(_clock.UniversalTime);

        ImGui.SeparatorText("Time (P pause, . , warp, / stop)"u8);
        ImGui.Text($"UT {d}d {h:00}:{m:00}:{s:00}  warp x{_warp.Rate:F0} {_warp.Mode}{(_clock.Paused ? "  PAUSED" : "")}");

    }

    private void DrawCamera() {

        ImGui.SeparatorText("Camera focus (Tab)"u8);

        for (var i = 0; i < _camera.TargetCount; i++) {

            if (i > 0) {

                ImGui.SameLine();

            }

            if (ImGui.RadioButton(_camera.TargetLabel(i), _camera.TargetIndex == i)) {

                _camera.Focus(i);

            }

        }

    }

    private void DrawOrbitLines() {

        ImGui.SeparatorText("Orbit lines"u8);

        var enabled = _orbits.Enabled;

        if (ImGui.Checkbox("Draw orbits"u8, ref enabled)) {

            _orbits.Enabled = enabled;

        }

        var bodies = _orbits.DrawBodyOrbits;

        if (ImGui.Checkbox("Body orbits"u8, ref bodies)) {

            _orbits.DrawBodyOrbits = bodies;

        }

        var spheres = _orbits.DrawSpheresOfInfluence;

        if (ImGui.Checkbox("Spheres of influence"u8, ref spheres)) {

            _orbits.DrawSpheresOfInfluence = spheres;

        }

        var step = _orbits.DegreesPerSegment;

        if (ImGui.SliderFloat("Degrees per segment"u8, ref step, 0.1f, 5f, "%.1f"u8)) {

            _orbits.DegreesPerSegment = step;

        }

    }

    private void DrawBodies() {

        if (!ImGui.CollapsingHeader("Bodies"u8)) {

            return;

        }

        foreach (var body in _system.Bodies) {

            ImGui.Text($"{body.Name}: R {body.Radius / 1000:F0} km  GM {body.GravitationalParameter:E4}");

            if (body.Parent is not null) {

                var distance = (_system.Position(body.Index) - _system.Position(body.Parent.Index)).Length();

                ImGui.Text($"   SOI {body.SphereOfInfluence / 1000:F0} km  period {body.OrbitalPeriod / 86400:F3} d  distance {distance / 1000:F0} km");

            }

            if (body.Atmosphere is { } atmosphere) {

                ImGui.Text($"   atmosphere {atmosphere.Height / 1000:F0} km  {atmosphere.SurfacePressure:F0} Pa  {atmosphere.Layers.Count} layers");

            }

        }

    }

}
