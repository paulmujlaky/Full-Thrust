using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class NoiseTests {

    [Fact]
    public void TabledTurnsMatchRepeatedRotation() {

        var g = new double3(0.3, -1.2, 0.7);
        var repeated = g;

        for (var turns = 0; turns < 20; turns++) {

            var tabled = Noise.RotateBack(g, turns);

            Assert.Equal(repeated.X, tabled.X, 1e-9);
            Assert.Equal(repeated.Y, tabled.Y, 1e-9);
            Assert.Equal(repeated.Z, tabled.Z, 1e-9);

            repeated = Noise.RotateBack(repeated);

        }

    }

    [Fact]
    public void ValueOnlyNoiseMatchesTheFullOne() {

        var random = new Random(4);

        for (var i = 0; i < 500; i++) {

            var p = new double3(random.NextDouble() * 2e6 - 1e6, random.NextDouble() * 2e6 - 1e6, random.NextDouble() * 2e6 - 1e6);

            Assert.Equal(Noise.Gradient(p, 17, out _), Noise.Gradient(p, 17), 1e-12);

        }

    }

    [Fact]
    public void GradientDerivativeMatchesFiniteDifferences() {

        var random = new Random(3);

        for (var i = 0; i < 200; i++) {

            var p = new double3(random.NextDouble() * 40 - 20, random.NextDouble() * 40 - 20, random.NextDouble() * 40 - 20);
            var value = Noise.Gradient(p, 9, out var derivative);
            const double h = 1e-5;

            Assert.Equal((Noise.Gradient(p + new double3(h, 0, 0), 9) - value) / h, derivative.X, 1e-3);
            Assert.Equal((Noise.Gradient(p + new double3(0, h, 0), 9) - value) / h, derivative.Y, 1e-3);
            Assert.Equal((Noise.Gradient(p + new double3(0, 0, h), 9) - value) / h, derivative.Z, 1e-3);

        }

    }

}
