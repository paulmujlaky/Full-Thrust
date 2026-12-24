using System.Globalization;

namespace FullThrust.Core.Atmosphere.Weather;

// Which weather the simulation grows, and hours it runs ahead of the game's clock: together they pick the day.
public sealed record WeatherSettings {

    public int Seed { get; init; } = 1;

    public double HoursOffset { get; init; }

    public static WeatherSettings Parse(string? seed, string? hours) => new() {

        Seed = string.IsNullOrWhiteSpace(seed) ? 1 : int.Parse(seed, CultureInfo.InvariantCulture),
        HoursOffset = string.IsNullOrWhiteSpace(hours) ? 0 : double.Parse(hours, CultureInfo.InvariantCulture),

    };

}
