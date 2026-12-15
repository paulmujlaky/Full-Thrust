using System.Globalization;

namespace FullThrust.Core.Atmosphere.Weather;

public sealed record WeatherSettings {

    public WeatherPreset Preset { get; init; } = WeatherPreset.Auto;

    public int Seed { get; init; } = 1;

    public double HoursOffset { get; init; }

    public double RegionRadius { get; init; } = 0.032;

    public WeatherBiome? ForcedBiome { get; init; }

    public StormArchetype? ForcedStorm { get; init; }

    public static WeatherSettings Parse(string? preset, string? seed, string? hours, string? biome = null, string? storm = null) {

        var settings = new WeatherSettings();

        if (!string.IsNullOrWhiteSpace(preset)) {

            settings = settings with { Preset = ParsePreset(preset) };

        }

        if (!string.IsNullOrWhiteSpace(seed)) {

            settings = settings with { Seed = int.Parse(seed, CultureInfo.InvariantCulture) };

        }

        if (!string.IsNullOrWhiteSpace(hours)) {

            settings = settings with { HoursOffset = double.Parse(hours, CultureInfo.InvariantCulture) };

        }

        if (!string.IsNullOrWhiteSpace(biome)) {

            settings = settings with { ForcedBiome = Enum.Parse<WeatherBiome>(biome, ignoreCase: true) };

        }

        if (!string.IsNullOrWhiteSpace(storm)) {

            settings = settings with { ForcedStorm = Enum.Parse<StormArchetype>(storm, ignoreCase: true) };

        }

        return settings;

    }

    private static WeatherPreset ParsePreset(string value) {

        if (value.Equals("climate", StringComparison.OrdinalIgnoreCase)) {

            return WeatherPreset.Auto;

        }

        if (value.Equals("storm", StringComparison.OrdinalIgnoreCase)) {

            return WeatherPreset.Thunderstorm;

        }

        if (value.Equals("fog", StringComparison.OrdinalIgnoreCase)) {

            return WeatherPreset.CoastalFog;

        }

        return Enum.Parse<WeatherPreset>(value, ignoreCase: true);

    }

}
