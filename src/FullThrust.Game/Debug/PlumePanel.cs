using Brutal.ImGuiApi;
using Brutal.Numerics;
using FullThrust.Game.Flight;
using FullThrust.Game.Flight.Exhaust;
using FullThrust.Game.Rendering;
using FullThrust.Game.Rendering.Exhaust;

namespace FullThrust.Game.Debug;

// Live Waterfall-style plume inspector: environment overrides, propellant preset swap, layer toggles, and GPU timings.
public sealed class PlumePanel : IDebugPanel {

    private readonly ExhaustSystem _exhaust;
    private readonly PlumeRenderer _plumes;
    private readonly FlightController _flight;
    private readonly Renderer _renderer;

    public PlumePanel(ExhaustSystem exhaust, PlumeRenderer plumes, FlightController flight, Renderer renderer) {

        _exhaust = exhaust;
        _plumes = plumes;
        _flight = flight;
        _renderer = renderer;

    }

    public string Title => "Plumes";

    public bool Visible { get; set; }

    public void Draw() {

        ImGui.SetNextWindowPos(new float2(380, 420), ImGuiCond.FirstUseEver);

        if (ImGui.Begin("Plumes"u8)) {

            DrawStatus();
            DrawQuickActions();
            DrawPropellantOverride();
            DrawAtmosphereOverride();
            DrawLayers();
            DrawTuning();

        }

        ImGui.End();

    }

    private void DrawStatus() {

        var plumeMs = _renderer.PassMs(_plumes);

        ImGui.Text($"Engines: {_exhaust.ActiveEngineCount}  Clusters: {_exhaust.ClusterCount}  Strikes: {_exhaust.StrikeCount}");
        ImGui.Text($"GPU: plumes {plumeMs:F2} ms");

    }

    private void DrawQuickActions() {

        ImGui.SeparatorText("Test Stand"u8);

        if (_flight.Simulation.Focus is { } vessel && vessel.ActiveStage is >= 0 and var stage) {

            var lit = vessel.StageLit[stage];

            if (ImGui.Button(lit ? "Cutoff"u8 : "Static Fire"u8)) {

                if (!lit) {

                    vessel.Controls.Throttle = 1.0;

                }

                _flight.Simulation.SetLit(vessel, stage, !lit);

            }

            ImGui.SameLine();

        }

        if (ImGui.Button("Replay Ignition"u8)) {

            _exhaust.Debug.ReplayIgnitionRequested = true;

        }

    }

    private void DrawPropellantOverride() {

        ImGui.SeparatorText("Propellant Preset"u8);

        var current = _exhaust.Debug.EffectOverride;

        if (ImGui.RadioButton("Vehicle Default"u8, string.IsNullOrEmpty(current))) {

            _exhaust.Debug.EffectOverride = null;

        }

        var effects = _exhaust.Catalog.Effects;

        for (var i = 0; i < effects.Count; i++) {

            var id = effects[i].Id;

            if (ImGui.RadioButton(id, string.Equals(current, id, StringComparison.OrdinalIgnoreCase))) {

                _exhaust.Debug.EffectOverride = id;

            }

        }

    }

    private void DrawAtmosphereOverride() {

        ImGui.SeparatorText("Atmosphere"u8);

        var debug = _exhaust.Debug;

        ImGui.Checkbox("Override Ambient Pressure"u8, ref debug.OverrideAtmosphere);

        if (debug.OverrideAtmosphere) {

            var pressure = 101325.0 * Math.Pow(10.0, -debug.AtmosphereThinning * 7.5);
            var label = pressure >= 1000.0 ? $"{pressure / 1000.0:F1} kPa" : $"{pressure:F2} Pa";

            ImGui.SliderFloat("SL -> Vacuum"u8, ref debug.AtmosphereThinning, 0.0f, 1.0f, $"%.2f ({label})");

        }

    }

    private void DrawLayers() {

        ImGui.SeparatorText("Waterfall Layers"u8);

        var debug = _exhaust.Debug;

        ImGui.Checkbox("Engine Near-Field"u8, ref debug.ShowEngineLayer);
        ImGui.SameLine();
        ImGui.Checkbox("Mach Diamonds"u8, ref debug.ShowDiamondsLayer);

        ImGui.Checkbox("Merged Cluster"u8, ref debug.ShowClusterLayer);
        ImGui.SameLine();
        ImGui.Checkbox("Afterburn Sheath"u8, ref debug.ShowSheathLayer);

        ImGui.Checkbox("Vacuum Fan"u8, ref debug.ShowVacuumLayer);
        ImGui.SameLine();
        ImGui.Checkbox("Impingement / Wall-Jet"u8, ref debug.ShowImpingementLayer);

        ImGui.Checkbox("Ignition Transients"u8, ref debug.ShowTransients);
        ImGui.SameLine();
        ImGui.Checkbox("Draw Debug Bounds"u8, ref debug.ShowDebugBounds);

    }

    private void DrawTuning() {

        ImGui.SeparatorText("Tuning"u8);

        var debug = _exhaust.Debug;

        ImGui.SliderFloat("Radiance Scale"u8, ref debug.RadianceScale, 0.1f, 3.0f, "%.2f"u8);
        ImGui.SliderFloat("Diamond Boost"u8, ref debug.DiamondBoost, 0.0f, 3.0f, "%.2f"u8);
        ImGui.SliderFloat("Turbulence"u8, ref debug.TurbulenceBoost, 0.0f, 2.5f, "%.2f"u8);
        ImGui.SliderFloat("Merge Distance"u8, ref debug.MergeDistanceScale, 0.4f, 2.5f, "%.2f"u8);

    }

}
