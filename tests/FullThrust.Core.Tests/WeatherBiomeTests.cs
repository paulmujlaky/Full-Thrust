using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class WeatherBiomeTests {

    [Fact]
    public void ClassifierIdentifiesDistinctBiomes() {

        Assert.Equal(WeatherBiome.OpenOcean, BiomeClassifier.Classify(25, 0, 22, 0.8, 0.05));
        Assert.Equal(WeatherBiome.CoastalShelf, BiomeClassifier.Classify(40, 20, 14, 0.75, 0.35));
        Assert.Equal(WeatherBiome.EquatorialRainforest, BiomeClassifier.Classify(4, 150, 27, 0.85, 0.95));
        Assert.Equal(WeatherBiome.TropicalSavanna, BiomeClassifier.Classify(10, 300, 26, 0.4, 0.95));
        Assert.Equal(WeatherBiome.AridDesert, BiomeClassifier.Classify(24, 400, 28, 0.12, 0.95));
        Assert.Equal(WeatherBiome.PolarTundra, BiomeClassifier.Classify(74, 100, -14, 0.4, 0.95));
        Assert.Equal(WeatherBiome.AlpineHighland, BiomeClassifier.Classify(46, 3200, -1, 0.65, 0.95));
        Assert.Equal(WeatherBiome.TemperateMaritime, BiomeClassifier.Classify(50, 120, 11, 0.82, 0.9));
        Assert.Equal(WeatherBiome.TemperateContinental, BiomeClassifier.Classify(43, 280, 13, 0.52, 0.95));

    }

    [Fact]
    public void DesertHasHighDustAndLowConvectivePotentialComparedToRainforest() {

        var desertDust = BiomeClassifier.DustPotential(24, 30, 0.1, 1.0);
        var forestDust = BiomeClassifier.DustPotential(2, 27, 0.85, 1.0);
        var desertConv = BiomeClassifier.ConvectivePotential(24, 200, 30, 0.1, 1.0);
        var forestConv = BiomeClassifier.ConvectivePotential(2, 200, 27, 0.85, 1.0);

        Assert.True(desertDust > 0.7);
        Assert.Equal(0.0, forestDust, 4);
        Assert.True(forestConv > desertConv + 0.5);

    }

    [Fact]
    public void SurfaceClimateMapPopulatesBothLayersWithinPhysicalBounds() {

        var earth = TestData.EarthMoon().Bodies[0];
        var terrain = Assert.IsType<PlanetTerrain>(earth.Terrain);
        var landmass = terrain.Landmass;
        var climate = terrain.Climate;
        var width = 64;
        var height = 32;
        var map = SurfaceClimateMap.Build(landmass, climate, 6_371_000, width, height, 0);
        var stride = width * height * SurfaceClimateMap.ChannelsPerLayer;

        Assert.Equal(stride * SurfaceClimateMap.Layers, map.Length);

        for (var i = 0; i < width * height; i++) {

            var o0 = i * SurfaceClimateMap.ChannelsPerLayer;
            var o1 = stride + o0;

            Assert.InRange(map[o0], 0f, (float)SurfaceClimateMap.MaxLift);
            Assert.InRange(map[o0 + 1], -65f, 45f);
            Assert.InRange(map[o0 + 2], 0f, 1f);
            Assert.InRange(map[o0 + 3], 0f, 1f);

            Assert.InRange(map[o1], 0f, 1f);
            Assert.InRange(map[o1 + 1], 0f, 1f);
            Assert.InRange(map[o1 + 2], 0f, 1f);
            Assert.InRange(map[o1 + 3], 0f, 1f);

        }

    }

}
