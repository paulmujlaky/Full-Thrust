using Brutal.Numerics;
using FullThrust.Core.Flight.Guidance;

namespace FullThrust.Core.Tests;

public class FallPredictorTests {

    private static readonly FallShape Shape = new() { DragArea = 60, FinArea = 40, EndFirst = true, Mass = 300_000 };

    [Fact]
    public void ThePathRunsFromTheStartToWhereTheFallEnds() {

        var earth = TestData.EarthMoon().Root;
        var start = new double3(earth.Radius + 60_000, 0, 0);
        var velocity = new double3(700, 0, -900);
        var path = new double3[FallPredictor.PathPoints];

        var alone = FallPredictor.Run(earth, start, velocity, 500, 0, Shape);
        var traced = FallPredictor.Run(earth, start, velocity, 500, 0, Shape, path);

        Assert.True(traced.Landed);
        Assert.Equal(alone, traced with { Points = 0 });
        Assert.True((earth.RotationAt(500) * path[0] - start).Length() < 0.01);
        Assert.Equal(traced.Point, path[traced.Points - 1]);
        Assert.Equal(earth.Radius, traced.Point.Length(), 1.0);

    }

    [Fact]
    public void ThePathOfAnOrbitIsCutShort() {

        var earth = TestData.EarthMoon().Root;
        var radius = earth.Radius + 250_000;
        var start = new double3(radius, 0, 0);
        var velocity = new double3(0, 0, -Math.Sqrt(earth.GravitationalParameter / radius));
        var path = new double3[FallPredictor.PathPoints];

        var traced = FallPredictor.Run(earth, start, velocity, 0, 0, Shape, path);
        var seconds = FallPredictor.PathArc * radius / velocity.Length();
        var end = earth.RotationAt(seconds) * path[traced.Points - 1];

        Assert.False(traced.Landed);
        Assert.InRange(traced.Points, 20, 200);
        Assert.Equal(FallPredictor.PathArc, Math.Acos(double3.Dot(end, start) / (end.Length() * radius)), 0.002);

    }

}
