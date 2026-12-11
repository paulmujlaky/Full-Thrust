namespace FullThrust.Core.Atmosphere.Weather;

// Weather forced over a region around a site; Climate leaves the global model alone.
public enum WeatherPreset {

    Climate,
    Clear,
    Fair,
    Overcast,
    Storm,
    Fog,

}

// What a preset holds over its region. Cover, depth, cumuliform share and cirrus match the weather map's channels.
public readonly record struct WeatherRegime {

    public double Cover { get; init; }

    // 0 a shallow stratus sheet, 1 cumulonimbus filling the troposphere.
    public double Depth { get; init; }

    public double Cumuliform { get; init; }

    public double Cirrus { get; init; }

    // Extinction per metre of ground fog at the surface.
    public double Fog { get; init; }

    public double FogHeight { get; init; }

    // Relative humidity of the boundary layer, which swells its haze.
    public double Humidity { get; init; }

    // 0 dry ground to 1 soaked.
    public double Wetness { get; init; }

    // Surface wind speed in metres per second, on top of the prevailing flow.
    public double Wind { get; init; }

    // Flashes per minute within the region.
    public double Lightning { get; init; }

    public static WeatherRegime For(WeatherPreset preset) => preset switch {

        WeatherPreset.Clear => new WeatherRegime { Cover = 0.02, Depth = 0.15, Cumuliform = 1.0, Cirrus = 0.12, Humidity = 0.45, Wind = 3 },
        WeatherPreset.Fair => new WeatherRegime { Cover = 0.3, Depth = 0.2, Cumuliform = 1.0, Cirrus = 0.3, Humidity = 0.6, Wind = 5 },
        WeatherPreset.Overcast => new WeatherRegime { Cover = 0.97, Depth = 0.3, Cumuliform = 0.15, Cirrus = 0.35, Humidity = 0.85, Wetness = 0.2, Wind = 7 },
        WeatherPreset.Storm => new WeatherRegime { Cover = 0.88, Depth = 1.0, Cumuliform = 0.85, Cirrus = 0.75, Humidity = 0.95, Wetness = 1.0, Wind = 14, Lightning = 12, Fog = 0.0004, FogHeight = 600 },
        WeatherPreset.Fog => new WeatherRegime { Cover = 0.55, Depth = 0.08, Cumuliform = 0.0, Cirrus = 0.1, Humidity = 0.98, Wetness = 0.45, Wind = 1, Fog = 0.012, FogHeight = 90 },
        _ => default,

    };

}
