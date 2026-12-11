using System.Globalization;

namespace FullThrust.Core.Atmosphere.Weather;

// Everything that makes the weather reproducible: the preset over the site, the seed of the global model and how far into its history to start.
public sealed record WeatherSettings {

    public WeatherPreset Preset { get; init; } = WeatherPreset.Climate;

    public int Seed { get; init; } = 1;

    // Added to universal time, so one seed can be inspected at any hour of its weather.
    public double HoursOffset { get; init; }

    // Angular radius of the region a preset holds, in radians (about 250 km on Earth).
    public double RegionRadius { get; init; } = 0.04;

    public static WeatherSettings Parse(string? preset, string? seed, string? hours) {

        var settings = new WeatherSettings();

        if (preset is not null) {

            settings = settings with { Preset = Enum.Parse<WeatherPreset>(preset, ignoreCase: true) };

        }

        if (seed is not null) {

            settings = settings with { Seed = int.Parse(seed, CultureInfo.InvariantCulture) };

        }

        if (hours is not null) {

            settings = settings with { HoursOffset = double.Parse(hours, CultureInfo.InvariantCulture) };

        }

        return settings;

    }

}
