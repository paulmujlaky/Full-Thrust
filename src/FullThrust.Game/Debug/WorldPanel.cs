using Brutal.ImGuiApi;
using Brutal.Numerics;
using FullThrust.Core.Simulation;
using FullThrust.Game.Controls;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Debug;

// Time, camera focus, orbit lines and the weather where the camera is.
public sealed class WorldPanel : IDebugPanel {

    private readonly OrbitDebugDraw _orbits;
    private readonly CameraController _camera;
    private readonly TimeWarpController _warp;
    private readonly SimulationClock _clock;
    private readonly WeatherSystem _weather;

    public WorldPanel(OrbitDebugDraw orbits, CameraController camera, TimeWarpController warp, SimulationClock clock, WeatherSystem weather) {

        _orbits = orbits;
        _camera = camera;
        _warp = warp;
        _clock = clock;
        _weather = weather;

    }

    public string Title => "World";

    public bool Visible { get; set; } = true;

    public void Draw() {

        ImGui.SetNextWindowPos(new float2(10, 210), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(340, 135), ImGuiCond.FirstUseEver);

        if (ImGui.Begin("World##panel"u8)) {

            var (d, h, m, s) = TimeFormat.Split(_clock.UniversalTime);

            ImGui.Text($"{d}d {h:00}:{m:00}:{s:00}  x{_warp.Rate:F0}{(_clock.Paused ? "  paused" : "")}");

            DrawCamera();
            DrawWeather();

            var orbits = _orbits.Enabled;

            if (ImGui.Checkbox("Orbit lines"u8, ref orbits)) {

                _orbits.Enabled = orbits;

            }

        }

        ImGui.End();

    }

    private void DrawCamera() {

        if (!ImGui.BeginCombo("Camera"u8, _camera.TargetLabel(_camera.TargetIndex))) {

            return;

        }

        for (var i = 0; i < _camera.TargetCount; i++) {

            if (ImGui.Selectable(_camera.TargetLabel(i), _camera.TargetIndex == i)) {

                _camera.Focus(i);

            }

        }

        ImGui.EndCombo();

    }

    private void DrawWeather() {

        if (_weather.Body is null) {

            return;

        }

        var falling = _weather.Snow > _weather.Rain ? "snow" : "rain";

        ImGui.Text($"{_weather.Temperature:F0} C  humidity {_weather.Humidity:P0}  wind {_weather.Wind.Length():F0} m/s");
        ImGui.Text($"Cloud {_weather.Probe.Overhead.X:P0}  base {_weather.Probe.Overhead.Z / 1000:F1} km  {falling} {Math.Max(_weather.Rain, _weather.Snow):P0}");

    }

}
