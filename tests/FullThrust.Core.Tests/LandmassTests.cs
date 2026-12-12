using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class LandmassTests {

    private static double Smooth(double3 d) => 1000 * d.X + 300 * d.Y * d.Z - 200 * d.Z * d.Z;

    private static IEnumerable<double3> Directions(int count, int seed) {

        var random = new Random(seed);

        for (var i = 0; i < count; i++) {

            yield return double3.Normalize(new double3(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5));

        }

    }

    [Fact]
    public void GridReproducesASmoothFieldEverywhere() {

        var grid = CubeGrid.Build(64, Smooth);

        foreach (var direction in Directions(4000, 1)) {

            Assert.True(Math.Abs(grid.Sample(direction) - Smooth(direction)) < 2, $"{grid.Sample(direction):F2} vs {Smooth(direction):F2}");

        }

    }

    [Fact]
    public void GridIsContinuousAcrossFaceEdges() {

        var grid = CubeGrid.Build(32, d => Smooth(d) + 400 * Math.Sin(9 * d.X) * Math.Cos(7 * d.Y));

        // Walk great circles that cross every face edge, in steps far below a texel.
        foreach (var axis in new[] { double3.UnitX, double3.UnitY, double3.Normalize(new double3(1, 1, 0.3)) }) {

            var start = double3.Normalize(double3.Cross(axis, new double3(0.2, 0.3, 0.9)));
            var other = double3.Cross(axis, start);
            var previous = grid.Sample(start);

            for (var i = 1; i <= 20000; i++) {

                var angle = i * Math.Tau / 20000;
                var value = grid.Sample(start * Math.Cos(angle) + other * Math.Sin(angle));

                Assert.True(Math.Abs(value - previous) < 3, $"jump of {Math.Abs(value - previous):F2} at step {i}");

                previous = value;

            }

        }

    }

    [Fact]
    public void LandmassSurvivesAWriteAndRead() {

        var heights = CubeGrid.Build(48, d => 6000 * d.X * d.Y - 3000 * d.Z);
        var relief = CubeGrid.Build(48, d => 400 + 300 * d.Y);
        var landmass = new Landmass(48, [heights.Texels, relief.Texels]);
        using var stream = new MemoryStream();

        landmass.Write(stream, [1, 4]);
        stream.Position = 0;

        var copy = Landmass.Read(stream);

        Assert.Equal(48, copy.FaceSize);
        Assert.Equal(landmass.MinHeight, copy.MinHeight, 0.6);
        Assert.Equal(landmass.MaxHeight, copy.MaxHeight, 0.6);

        foreach (var direction in Directions(1000, 2)) {

            Assert.Equal(landmass.Sample(LandmassChannel.Height, direction), copy.Sample(LandmassChannel.Height, direction), 0.6);
            Assert.Equal(landmass.Sample(LandmassChannel.Relief, direction), copy.Sample(LandmassChannel.Relief, direction), 2.1);

        }

    }

}
