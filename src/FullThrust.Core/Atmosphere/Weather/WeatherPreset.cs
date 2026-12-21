namespace FullThrust.Core.Atmosphere.Weather;

public enum WeatherPreset {

    Auto,
    Clear,
    Fair,
    PartlyCloudy,
    Overcast,
    Rain,
    Thunderstorm,
    Supercell,
    SquallLine,
    Blizzard,
    DustStorm,
    CoastalFog,

}

public enum StormArchetype {

    None,
    ToweringCumulus,
    Multicell,
    Supercell,
    SquallLine,
    TropicalCyclone,
    BlizzardFront,
    DustHaboob,

}

public readonly record struct WeatherRegime {

    public double Cover { get; init; }
    public double Depth { get; init; }
    public double Cumuliform { get; init; }
    public double Cirrus { get; init; }

    public double Anvil { get; init; }
    public double StormCore { get; init; }
    public double ShelfCloud { get; init; }
    public double Precipitation { get; init; }

    public double FogDensity { get; init; }
    public double FogHeight { get; init; }
    public double DustDensity { get; init; }
    public double SnowBias { get; init; }

    public double Humidity { get; init; }
    public double Wetness { get; init; }
    public double Puddles { get; init; }
    public double WindSpeed { get; init; }

    public double LightningRate { get; init; }
    public StormArchetype Archetype { get; init; }

    public static WeatherRegime For(WeatherPreset preset) => preset switch {

        WeatherPreset.Clear => new WeatherRegime {

            Cover = 0.03,
            Depth = 0.12,
            Cumuliform = 1.0,
            Cirrus = 0.06,

            Humidity = 0.42,
            WindSpeed = 3.5,

        },

        WeatherPreset.Fair => new WeatherRegime {

            Cover = 0.28,
            Depth = 0.2,
            Cumuliform = 0.95,
            Cirrus = 0.24,

            Humidity = 0.56,
            WindSpeed = 5.5,

        },

        WeatherPreset.PartlyCloudy => new WeatherRegime {

            Cover = 0.52,
            Depth = 0.36,
            Cumuliform = 0.85,
            Cirrus = 0.35,

            Humidity = 0.65,
            WindSpeed = 7.0,
            Archetype = StormArchetype.ToweringCumulus,

        },

        WeatherPreset.Overcast => new WeatherRegime {

            Cover = 0.95,
            Depth = 0.34,
            Cumuliform = 0.14,
            Cirrus = 0.4,

            FogDensity = 0.00013,
            FogHeight = 900,
            Humidity = 0.88,
            Wetness = 0.25,
            Puddles = 0.08,
            WindSpeed = 8.0,

        },

        WeatherPreset.Rain => new WeatherRegime {

            Cover = 0.92,
            Depth = 0.62,
            Cumuliform = 0.35,
            Cirrus = 0.5,

            Anvil = 0.2,
            StormCore = 0.42,
            ShelfCloud = 0.18,
            Precipitation = 0.72,

            FogDensity = 0.00017,
            FogHeight = 1000,
            Humidity = 0.90,
            Wetness = 0.92,
            Puddles = 0.72,
            WindSpeed = 11.5,

            LightningRate = 1.5,
            Archetype = StormArchetype.Multicell,

        },

        WeatherPreset.Thunderstorm => new WeatherRegime {

            Cover = 0.86,
            Depth = 0.94,
            Cumuliform = 0.88,
            Cirrus = 0.78,

            Anvil = 0.85,
            StormCore = 0.88,
            ShelfCloud = 0.65,
            Precipitation = 0.92,

            FogDensity = 0.00015,
            FogHeight = 950,
            Humidity = 0.91,
            Wetness = 1.0,
            Puddles = 0.9,
            WindSpeed = 16.5,

            LightningRate = 16.0,
            Archetype = StormArchetype.Multicell,

        },

        WeatherPreset.Supercell => new WeatherRegime {

            Cover = 0.82,
            Depth = 1.0,
            Cumuliform = 0.96,
            Cirrus = 0.9,

            Anvil = 1.0,
            StormCore = 1.0,
            ShelfCloud = 0.95,
            Precipitation = 1.0,

            FogDensity = 0.00012,
            FogHeight = 900,
            Humidity = 0.90,
            Wetness = 1.0,
            Puddles = 0.98,
            WindSpeed = 22.0,

            LightningRate = 26.0,
            Archetype = StormArchetype.Supercell,

        },

        WeatherPreset.SquallLine => new WeatherRegime {

            Cover = 0.9,
            Depth = 0.92,
            Cumuliform = 0.78,
            Cirrus = 0.82,

            Anvil = 0.78,
            StormCore = 0.85,
            ShelfCloud = 1.0,
            Precipitation = 0.95,

            FogDensity = 0.00016,
            FogHeight = 880,
            Humidity = 0.91,
            Wetness = 1.0,
            Puddles = 0.92,
            WindSpeed = 24.0,

            LightningRate = 20.0,
            Archetype = StormArchetype.SquallLine,

        },

        WeatherPreset.Blizzard => new WeatherRegime {

            Cover = 0.96,
            Depth = 0.56,
            Cumuliform = 0.25,
            Cirrus = 0.55,

            Anvil = 0.15,
            StormCore = 0.45,
            ShelfCloud = 0.3,
            Precipitation = 0.95,

            FogDensity = 0.0022,
            FogHeight = 450,
            SnowBias = 1.0,
            Humidity = 0.92,
            Wetness = 0.15,
            Puddles = 0.0,
            WindSpeed = 21.0,

            LightningRate = 0.3,
            Archetype = StormArchetype.BlizzardFront,

        },

        WeatherPreset.DustStorm => new WeatherRegime {

            Cover = 0.32,
            Depth = 0.34,
            Cumuliform = 0.45,
            Cirrus = 0.25,

            Anvil = 0.12,
            StormCore = 0.25,
            ShelfCloud = 0.55,
            Precipitation = 0.82,

            FogDensity = 0.0018,
            FogHeight = 520,
            DustDensity = 1.0,
            Humidity = 0.2,
            Wetness = 0.0,
            Puddles = 0.0,
            WindSpeed = 22.5,

            LightningRate = 1.2,
            Archetype = StormArchetype.DustHaboob,

        },

        WeatherPreset.CoastalFog => new WeatherRegime {

            Cover = 0.62,
            Depth = 0.12,
            Cumuliform = 0.05,
            Cirrus = 0.12,

            FogDensity = 0.0085,
            FogHeight = 130,
            Humidity = 0.98,
            Wetness = 0.48,
            Puddles = 0.12,
            WindSpeed = 2.5,

        },

        _ => default,

    };

}
