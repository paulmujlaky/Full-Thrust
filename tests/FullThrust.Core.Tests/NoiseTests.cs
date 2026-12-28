using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class NoiseTests {

    private static IEnumerable<double3> Points(int seed, int count, double reach) {

        var random = new Random(seed);

        return Enumerable.Range(0, count).Select(_ => new double3(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5) * (2 * reach)).ToArray();

    }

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
    public void GradientDerivativeMatchesFiniteDifferences() {

        foreach (var p in Points(3, 200, 20)) {

            const double h = 1e-5;
            var value = Noise.Gradient(p, 9, out var derivative);

            Assert.Equal((Noise.Gradient(p + new double3(h, 0, 0), 9, out _) - value) / h, derivative.X, 1e-3);
            Assert.Equal((Noise.Gradient(p + new double3(0, h, 0), 9, out _) - value) / h, derivative.Y, 1e-3);
            Assert.Equal((Noise.Gradient(p + new double3(0, 0, h), 9, out _) - value) / h, derivative.Z, 1e-3);

        }

    }

    [Fact]
    public void LatticeNoiseHasNoStepsAndNoLean() {

        var sum = 0.0;
        var squares = 0.0;
        var together = 0.0;
        const int count = 20_000;

        foreach (var p in Points(5, count, 4e6)) {

            LatticeNoise.Pair(p, 17, out var a, out var b);

            Assert.Equal(LatticeNoise.Gradient(p, 17), a);
            Assert.InRange(a, -1.2, 1.2);

            sum += a;
            squares += a * a;
            together += a * b;

            // Across the wall of its cell the noise goes on where it left off.
            var wall = new double3(Math.Floor(p.X), p.Y, p.Z);

            Assert.Equal(LatticeNoise.Gradient(wall - new double3(1e-6, 0, 0), 17), LatticeNoise.Gradient(wall + new double3(1e-6, 0, 0), 17), 1e-4);

        }

        Assert.Equal(0, sum / count, 0.01);
        Assert.InRange(Math.Sqrt(squares / count), 0.2, 0.4);
        Assert.Equal(0, together / count, 0.005);

    }

    [Fact]
    public void StripesRunAlongTheirAxis() {

        var axis = double3.Normalize(new double3(0.4, -0.7, 0.5)) * 1.7;

        foreach (var p in Points(6, 2000, 1000)) {

            const double h = 1e-3;
            var wave = LatticeNoise.Phasor(p, axis, 3, out var quadrature);

            Assert.InRange(wave * wave + quadrature * quadrature, 0, 1.01);

            // Where the corners agree the wave is whole, and turns as fast as its axis says.
            if (wave * wave + quadrature * quadrature > 0.8) {

                var turned = Math.Atan2(LatticeNoise.Phasor(p + axis * h, axis, 3, out var next), next) - Math.Atan2(wave, quadrature);

                turned -= Math.Round(turned / Math.Tau) * Math.Tau;
                Assert.InRange(Math.Abs(turned) / (Math.Tau * h * axis.LengthSquared()), 0.4, 1.8);

            }

        }

    }

}
