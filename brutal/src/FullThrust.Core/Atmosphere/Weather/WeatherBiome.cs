namespace FullThrust.Core.Atmosphere.Weather;

public enum WeatherBiome {

    OpenOcean,
    CoastalShelf,
    EquatorialRainforest,
    TropicalSavanna,
    AridDesert,
    Mediterranean,
    TemperateMaritime,
    TemperateContinental,
    BorealTaiga,
    PolarTundra,
    AlpineHighland,

}

public readonly record struct BiomeClimateProfile {

    public WeatherBiome Biome { get; init; }

    public double BaseCover { get; init; }
    public double ConvectivePotential { get; init; }
    public double AnvilProbability { get; init; }
    public double FogPropensity { get; init; }

    public double DustPropensity { get; init; }
    public double SnowTendency { get; init; }
    public double HumidityFloor { get; init; }
    public double HumidityCeiling { get; init; }

    public double WindScale { get; init; }
    public double LightningScale { get; init; }
    public double PuddleRetention { get; init; }

    public static BiomeClimateProfile For(WeatherBiome biome) => biome switch {

        WeatherBiome.OpenOcean => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.48,
            ConvectivePotential = 0.42,
            AnvilProbability = 0.35,
            FogPropensity = 0.2,

            DustPropensity = 0.0,
            SnowTendency = 0.0,
            HumidityFloor = 0.68,
            HumidityCeiling = 0.94,

            WindScale = 1.25,
            LightningScale = 0.55,
            PuddleRetention = 0.0,

        },

        WeatherBiome.CoastalShelf => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.56,
            ConvectivePotential = 0.5,
            AnvilProbability = 0.45,
            FogPropensity = 0.65,

            DustPropensity = 0.05,
            SnowTendency = 0.05,
            HumidityFloor = 0.65,
            HumidityCeiling = 0.97,

            WindScale = 1.15,
            LightningScale = 0.75,
            PuddleRetention = 0.65,

        },

        WeatherBiome.EquatorialRainforest => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.68,
            ConvectivePotential = 0.95,
            AnvilProbability = 0.92,
            FogPropensity = 0.45,

            DustPropensity = 0.0,
            SnowTendency = 0.0,
            HumidityFloor = 0.78,
            HumidityCeiling = 0.99,

            WindScale = 0.75,
            LightningScale = 1.35,
            PuddleRetention = 1.0,

        },

        WeatherBiome.TropicalSavanna => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.38,
            ConvectivePotential = 0.72,
            AnvilProbability = 0.7,
            FogPropensity = 0.12,

            DustPropensity = 0.22,
            SnowTendency = 0.0,
            HumidityFloor = 0.42,
            HumidityCeiling = 0.88,

            WindScale = 0.95,
            LightningScale = 1.1,
            PuddleRetention = 0.75,

        },

        WeatherBiome.AridDesert => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.1,
            ConvectivePotential = 0.18,
            AnvilProbability = 0.15,
            FogPropensity = 0.02,

            DustPropensity = 0.95,
            SnowTendency = 0.0,
            HumidityFloor = 0.12,
            HumidityCeiling = 0.42,

            WindScale = 1.15,
            LightningScale = 0.25,
            PuddleRetention = 0.22,

        },

        WeatherBiome.Mediterranean => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.26,
            ConvectivePotential = 0.35,
            AnvilProbability = 0.3,
            FogPropensity = 0.24,

            DustPropensity = 0.15,
            SnowTendency = 0.02,
            HumidityFloor = 0.38,
            HumidityCeiling = 0.78,

            WindScale = 0.95,
            LightningScale = 0.45,
            PuddleRetention = 0.55,

        },

        WeatherBiome.TemperateMaritime => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.66,
            ConvectivePotential = 0.48,
            AnvilProbability = 0.42,
            FogPropensity = 0.7,

            DustPropensity = 0.0,
            SnowTendency = 0.18,
            HumidityFloor = 0.64,
            HumidityCeiling = 0.97,

            WindScale = 1.15,
            LightningScale = 0.65,
            PuddleRetention = 0.95,

        },

        WeatherBiome.TemperateContinental => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.48,
            ConvectivePotential = 0.76,
            AnvilProbability = 0.82,
            FogPropensity = 0.3,

            DustPropensity = 0.08,
            SnowTendency = 0.35,
            HumidityFloor = 0.45,
            HumidityCeiling = 0.92,

            WindScale = 1.0,
            LightningScale = 1.2,
            PuddleRetention = 0.85,

        },

        WeatherBiome.BorealTaiga => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.6,
            ConvectivePotential = 0.32,
            AnvilProbability = 0.25,
            FogPropensity = 0.5,

            DustPropensity = 0.0,
            SnowTendency = 0.72,
            HumidityFloor = 0.58,
            HumidityCeiling = 0.92,

            WindScale = 1.0,
            LightningScale = 0.35,
            PuddleRetention = 0.8,

        },

        WeatherBiome.PolarTundra => new BiomeClimateProfile {

            Biome = biome,

            BaseCover = 0.54,
            ConvectivePotential = 0.12,
            AnvilProbability = 0.05,
            FogPropensity = 0.42,

            DustPropensity = 0.0,
            SnowTendency = 1.0,
            HumidityFloor = 0.52,
            HumidityCeiling = 0.88,

            WindScale = 1.3,
            LightningScale = 0.05,
            PuddleRetention = 0.1,

        },

        _ => new BiomeClimateProfile {

            Biome = WeatherBiome.AlpineHighland,

            BaseCover = 0.52,
            ConvectivePotential = 0.6,
            AnvilProbability = 0.5,
            FogPropensity = 0.55,

            DustPropensity = 0.06,
            SnowTendency = 0.85,
            HumidityFloor = 0.45,
            HumidityCeiling = 0.92,

            WindScale = 1.35,
            LightningScale = 0.85,
            PuddleRetention = 0.5,

        },

    };

}

public static class BiomeClassifier {

    public static WeatherBiome Classify(double latitudeDeg, double elevationMetres, double temperatureC, double moisture, double landShare) {

        var absLat = Math.Abs(latitudeDeg);

        if (landShare < 0.18) {

            return WeatherBiome.OpenOcean;

        }

        if (landShare < 0.55) {

            return temperatureC < -4 ? WeatherBiome.PolarTundra : WeatherBiome.CoastalShelf;

        }

        if (elevationMetres > 2100 && temperatureC < 8) {

            return WeatherBiome.AlpineHighland;

        }

        if (temperatureC < -2 || absLat > 66) {

            return WeatherBiome.PolarTundra;

        }

        if (moisture < 0.24 && temperatureC > 6) {

            return WeatherBiome.AridDesert;

        }

        if (absLat < 16 && temperatureC > 20) {

            return moisture > 0.58 ? WeatherBiome.EquatorialRainforest : WeatherBiome.TropicalSavanna;

        }

        if (temperatureC < 6 && absLat > 50) {

            return WeatherBiome.BorealTaiga;

        }

        if (absLat < 40 && moisture < 0.46 && temperatureC > 13) {

            return WeatherBiome.Mediterranean;

        }

        if (moisture > 0.68 && absLat > 34 && absLat < 62) {

            return WeatherBiome.TemperateMaritime;

        }

        return WeatherBiome.TemperateContinental;

    }

    public static double DustPotential(double latitudeDeg, double temperatureC, double moisture, double landShare) {

        var arid = 1.0 - SmoothStep(0.14, 0.34, moisture);
        var warm = SmoothStep(4.0, 20.0, temperatureC);
        var subtropical = 0.45 + 0.55 * Math.Exp(-Math.Pow((Math.Abs(latitudeDeg) - 25.0) / 16.0, 2.0));

        return Math.Clamp(landShare * arid * warm * subtropical, 0.0, 1.0);

    }

    public static double ConvectivePotential(double latitudeDeg, double elevationMetres, double temperatureC, double moisture, double landShare) {

        var warmth = SmoothStep(4.0, 26.0, temperatureC);
        var humid = SmoothStep(0.28, 0.78, moisture);
        var tropical = Math.Exp(-Math.Pow(latitudeDeg / 18.0, 2.0));
        var continental = SmoothStep(0.3, 0.85, landShare) * Math.Exp(-Math.Pow((Math.Abs(latitudeDeg) - 38.0) / 18.0, 2.0));
        var orographic = SmoothStep(600.0, 2600.0, elevationMetres) * humid * 0.45;

        return Math.Clamp(warmth * humid * (0.45 + 0.55 * Math.Max(tropical, continental)) + orographic, 0.0, 1.0);

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);

        return t * t * (3.0 - 2.0 * t);

    }

}
