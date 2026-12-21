using Brutal.ImGuiApi;
using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Game.Rendering.Volumetrics;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Debug;

public sealed class WeatherPanel : IDebugPanel {

    private static readonly WeatherPreset[] Presets = Enum.GetValues<WeatherPreset>();
    private static readonly StormArchetype[] Archetypes = Enum.GetValues<StormArchetype>();
    private static readonly WeatherBiome[] Biomes = Enum.GetValues<WeatherBiome>();

    private readonly WeatherSystem _weather;
    private readonly CloudSource _clouds;

    public WeatherPanel(WeatherSystem weather, CloudSource clouds) {

        _weather = weather;
        _clouds = clouds;

    }

    public string Title => "Weather";

    public bool Visible { get; set; } = true;

    public void Draw() {

        ImGui.SetNextWindowPos(new float2(650, 20), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowCollapsed(true, ImGuiCond.FirstUseEver);

        if (!ImGui.Begin("Weather"u8)) {

            ImGui.End();

            return;

        }

        DrawTelemetry();
        DrawPresets();
        DrawStormControls();
        DrawSurfaceControls();
        DrawLightningControls();

        ImGui.End();

    }

    private void DrawTelemetry() {

        ImGui.SeparatorText("Local Conditions"u8);

        var bodyName = _weather.Body?.Name ?? "none";
        var visKm = float.IsInfinity(_weather.Visibility) ? "clear" : $"{_weather.Visibility / 1000.0f:F1} km";

        ImGui.Text($"Body: {bodyName}   Biome: {_weather.CurrentBiome}");
        ImGui.Text($"Temp: {_weather.TemperatureC:F1} C   Humidity: {_weather.Humidity * 100:F0}%   Vis: {visKm}");
        ImGui.Text($"Wind: {_weather.Wind.Length():F1} m/s   Gust: {_weather.Gustiness:F2}   Shear: {_weather.UpperShearSpeed:F0} m/s");
        ImGui.Text($"Clouds: cover {_weather.Local.X:F2}  cumuliform {_weather.Local.Y:F2}  depth {_weather.Local.Z:F2}");
        ImGui.Text($"Altitude: base {_weather.Nearby.Z:F0} m  top {_weather.Nearby.W:F0} m");
        ImGui.Text($"Storm: {_weather.ActiveArchetype()}  anvil {_weather.LocalStorm.X:F2}  core {_weather.LocalStorm.Y:F2}  shelf {_weather.LocalStorm.Z:F2}");
        ImGui.Text($"Precip: rain {_weather.RainRate:F2}  snow {_weather.SnowRate:F2}  dust {_weather.DustRate:F2}");
        ImGui.Text($"Ground: wet {_weather.Wetness:F2}  puddles {_weather.PuddleFill:F2}  snow {_weather.DynamicSnowCover:F2}  dust {_weather.DustFilm:F2}");

    }

    private void DrawPresets() {

        ImGui.SeparatorText("Preset & Region"u8);

        var currentPreset = _weather.Preset.ToString();

        if (ImGui.BeginCombo("Weather Preset"u8, currentPreset)) {

            for (var i = 0; i < Presets.Length; i++) {

                var preset = Presets[i];
                var selected = preset == _weather.Preset;

                if (ImGui.Selectable(preset.ToString(), selected)) {

                    _weather.Preset = preset;

                }

                if (selected) {

                    ImGui.SetItemDefaultFocus();

                }

            }

            ImGui.EndCombo();

        }

        var currentBiome = _weather.ForcedBiome?.ToString() ?? "Auto (Terrain)";

        if (ImGui.BeginCombo("Biome Override"u8, currentBiome)) {

            if (ImGui.Selectable("Auto (Terrain)"u8, _weather.ForcedBiome is null)) {

                _weather.ForcedBiome = null;

            }

            for (var i = 0; i < Biomes.Length; i++) {

                var biome = Biomes[i];
                var selected = _weather.ForcedBiome == biome;

                if (ImGui.Selectable(biome.ToString(), selected)) {

                    _weather.ForcedBiome = biome;

                }

            }

            ImGui.EndCombo();

        }

        var currentStorm = _weather.ForcedStorm?.ToString() ?? "Auto";

        if (ImGui.BeginCombo("Storm Archetype"u8, currentStorm)) {

            if (ImGui.Selectable("Auto"u8, _weather.ForcedStorm is null)) {

                _weather.ForcedStorm = null;

            }

            for (var i = 0; i < Archetypes.Length; i++) {

                var archetype = Archetypes[i];
                var selected = _weather.ForcedStorm == archetype;

                if (ImGui.Selectable(archetype.ToString(), selected)) {

                    _weather.ForcedStorm = archetype;

                }

            }

            ImGui.EndCombo();

        }

        if (ImGui.Button("Center Weather on Camera"u8)) {

            _weather.CenterRegionOnCamera();

        }

        var hours = (float)_weather.HoursOffset;

        if (ImGui.SliderFloat("Weather Hours"u8, ref hours, -48.0f, 48.0f, "%.1f h"u8)) {

            _weather.HoursOffset = hours;

        }

    }

    private void DrawStormControls() {

        ImGui.SeparatorText("Clouds & Atmosphere"u8);

        var visible = _clouds.Visible;

        if (ImGui.Checkbox("Clouds visible"u8, ref visible)) {

            _clouds.Visible = visible;

        }

        var coverage = _clouds.CoverageScale;

        if (ImGui.SliderFloat("Coverage scale"u8, ref coverage, 0.0f, 1.5f, "%.2f"u8)) {

            _clouds.CoverageScale = coverage;

        }

        var stormScale = _weather.StormIntensityScale;

        if (ImGui.SliderFloat("Storm intensity"u8, ref stormScale, 0.25f, 2.0f, "%.2f"u8)) {

            _weather.StormIntensityScale = stormScale;
            _weather.MapDirty = true;

        }

        var windScale = _weather.WindScale;

        if (ImGui.SliderFloat("Wind scale"u8, ref windScale, 0.0f, 2.5f, "%.2f"u8)) {

            _weather.WindScale = windScale;

        }

        var fogScale = _weather.FogScale;

        if (ImGui.SliderFloat("Fog scale"u8, ref fogScale, 0.0f, 2.5f, "%.2f"u8)) {

            _weather.FogScale = fogScale;

        }

    }

    private void DrawSurfaceControls() {

        ImGui.SeparatorText("Ground Wetness & Puddles"u8);

        var overrideWet = _weather.WetnessOverride >= 0.0f;

        if (ImGui.Checkbox("Manual wetness"u8, ref overrideWet)) {

            _weather.WetnessOverride = overrideWet ? _weather.Wetness : -1.0f;

        }

        if (overrideWet) {

            var wet = _weather.WetnessOverride;

            if (ImGui.SliderFloat("Wetness"u8, ref wet, 0.0f, 1.0f, "%.2f"u8)) {

                _weather.WetnessOverride = wet;

            }

        }

        var overridePuddles = _weather.PuddleOverride >= 0.0f;

        if (ImGui.Checkbox("Manual puddles"u8, ref overridePuddles)) {

            _weather.PuddleOverride = overridePuddles ? _weather.PuddleFill : -1.0f;

        }

        if (overridePuddles) {

            var puddles = _weather.PuddleOverride;

            if (ImGui.SliderFloat("Puddle fill"u8, ref puddles, 0.0f, 1.0f, "%.2f"u8)) {

                _weather.PuddleOverride = puddles;

            }

        }

        var puddleScale = _weather.PuddleScale;

        if (ImGui.SliderFloat("Puddle scale"u8, ref puddleScale, 0.35f, 2.5f, "%.2f"u8)) {

            _weather.PuddleScale = puddleScale;

        }

    }

    private void DrawLightningControls() {

        ImGui.SeparatorText("Lightning"u8);

        var auto = _weather.AutoLightning;

        if (ImGui.Checkbox("Auto lightning"u8, ref auto)) {

            _weather.AutoLightning = auto;

        }

        ImGui.SameLine();
        ImGui.Text($"Active bolts: {_weather.Lightning.ActiveBolts.Count}");

        var rateScale = _weather.LightningRateScale;

        if (ImGui.SliderFloat("Strike rate scale"u8, ref rateScale, 0.0f, 4.0f, "%.2fx"u8)) {

            _weather.LightningRateScale = rateScale;

        }

        if (ImGui.Button("Cloud-to-Ground"u8)) {

            _weather.TriggerLightning(LightningKind.CloudToGround);

        }

        ImGui.SameLine();

        if (ImGui.Button("Intracloud"u8)) {

            _weather.TriggerLightning(LightningKind.Intracloud);

        }

        ImGui.SameLine();

        if (ImGui.Button("Anvil Crawler"u8)) {

            _weather.TriggerLightning(LightningKind.AnvilCrawler);

        }

    }

}
