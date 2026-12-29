namespace FullThrust.Core.Tests;

public class AtmosphereTests {

    [Theory]
    [InlineData(5_000, 54_048, 255.7)]
    [InlineData(11_000, 22_700, 216.8)]
    [InlineData(30_000, 1_197, 226.5)]
    public void PressureAndTemperatureFollowTheLayers(double altitude, double pressure, double temperature) {

        var sample = TestData.EarthMoon().Root.SampleAtmosphere(altitude);

        Assert.InRange(sample.Pressure, pressure * 0.97, pressure * 1.03);
        Assert.InRange(sample.Temperature, temperature - 1.0, temperature + 1.0);

    }

    [Fact]
    public void AirlessBodiesSampleVacuum() {

        var moon = TestData.EarthMoon().Find("Moon")!;

        Assert.False(moon.HasAtmosphere);
        Assert.True(moon.SampleAtmosphere(0).IsVacuum);

    }

}
