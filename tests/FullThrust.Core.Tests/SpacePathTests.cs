using System.Diagnostics;
using Brutal.Numerics;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;
using Xunit.Abstractions;

namespace FullThrust.Core.Tests;

public class SpacePathTests(ITestOutputHelper output) {

    [Fact]
    public void NearABodyItIsAConic() {

        var system = TestData.EarthMoon();

        foreach (var (name, height, speed) in new[] { ("Earth", 185_000.0, 9_700.0), ("Moon", 110_000.0, 1_700.0) }) {

            var body = system.Find(name)!;
            var seen = new StateVector(new double3(body.Radius + height, 0, 0), new double3(0, speed * 0.3, speed));
            var frame = system.StateAt(body.Index, 1000);
            var end = SpacePath.Advance(system, new StateVector(seen.Position + frame.Position, seen.Velocity + frame.Velocity), 1000, 41_000);
            var conic = system.Propagator.Propagate(seen, body.GravitationalParameter, 40_000);

            Assert.True((SpacePath.From(system, body, end, 41_000).Position - conic.Position).Length() < 60, $"{name}: {(SpacePath.From(system, body, end, 41_000).Position - conic.Position).Length()} m off");

        }

    }

    [Fact]
    public void AWayToTheMoonIsFound() {

        var system = TestData.EarthMoon();
        var earth = system.Find("Earth")!;
        var moon = system.Find("Moon")!;
        var arrive = 76 * 3600.0;
        var target = double3.Normalize(system.StateAt(moon.Index, arrive).Position);
        var pole = double3.Normalize(earth.AngularVelocity);

        // A parking orbit whose plane holds the Moon as it will be.
        var side = double3.Normalize(double3.Cross(pole, target));
        var radius = earth.Radius + 185_000;
        var state = new StateVector(side * radius, target * Math.Sqrt(earth.GravitationalParameter / radius));
        var push = new Push(1_001_000, 1_001_000 / (421 * 9.80665), 135_000);
        var clock = Stopwatch.StartNew();
        var guess = MoonWay.Leave(system, moon, earth, state, 0, 5400, push, arrive)!.Value;

        output.WriteLine($"guess {guess} {clock.ElapsedMilliseconds} ms");

        var (after, end) = guess.Fly(system, earth, state, 0, push);
        var first = MoonWay.Arrive(system, moon, after, end);

        output.WriteLine($"first {first} {clock.ElapsedMilliseconds} ms");

        var over = double3.Normalize(moon.RotationAt(arrive + 86_400) * Bodies.CelestialSystem.BodyFixedPoint(moon, 0.674 * Math.PI / 180, 23.473 * Math.PI / 180, 0));

        clock.Restart();

        var burn = MoonWay.Reach(system, moon, earth, state, 0, push, guess, moon.Radius + 111_000, arrive, over, true);

        output.WriteLine($"burn {burn} {clock.ElapsedMilliseconds} ms");
        Assert.NotNull(burn);
        (after, end) = burn.Value.Fly(system, earth, state, 0, push);

        var arrival = MoonWay.Arrive(system, moon, after, end)!.Value;

        output.WriteLine($"perilune {arrival.Radius - moon.Radius} at {arrival.Time / 3600} h, fast {arrival.Fast}");
        Assert.InRange(arrival.Radius - moon.Radius, 110_000, 112_000);

    }

}
