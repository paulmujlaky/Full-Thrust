using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Tests;

public class SpaceTrackTests {

    // On its way to the Moon, found backwards from low over its far side.
    private static StateVector Outbound(Bodies.CelestialSystem system, double arrive, double before, out double perilune) {

        var moon = system.Find("Moon")!;
        var frame = system.StateAt(moon.Index, arrive);
        var out_ = double3.Normalize(frame.Position);
        var along = double3.Normalize(double3.Cross(out_, double3.Cross(frame.Position, frame.Velocity)));

        perilune = moon.Radius + 200_000;

        var there = new StateVector(frame.Position + out_ * perilune, frame.Velocity + along * 2_500);

        return SpacePath.Advance(system, there, arrive, arrive - before);

    }

    [Fact]
    public void PassesTheMoonWhereItDoes() {

        var system = TestData.EarthMoon();
        var moon = system.Find("Moon")!;
        var arrive = 300_000.0;
        var from = arrive - 150_000;
        var state = Outbound(system, arrive, 150_000, out var perilune);
        var track = new SpaceTrack(system, state, from);
        var pass = track.Pass(moon.Index);

        Assert.NotNull(pass);
        Assert.False(pass.Value.Meets);
        Assert.InRange(pass.Value.Time, arrive - 5, arrive + 5);
        Assert.InRange(pass.Value.Distance, perilune - 500, perilune + 500);

    }

    [Fact]
    public void HoldsWhileOnlyFallingAndNotAfterAPush() {

        var system = TestData.EarthMoon();
        var from = 150_000.0;
        var state = Outbound(system, 300_000, 150_000, out _);
        var track = new SpaceTrack(system, state, from);

        foreach (var later in new[] { 1_000.0, 40_000, 120_000, 149_000, 150_000, 160_000 }) {

            var there = SpacePath.Advance(system, state, from, from + later);

            Assert.True(track.Holds(there, from + later), $"off after {later} s by {(track.At(from + later).Position - there.Position).Length()} m and {(track.At(from + later).Velocity - there.Velocity).Length()} m/s");
            Assert.False(track.Holds(there with { Velocity = there.Velocity + new double3(0.2, 0, 0) }, from + later));

        }

    }

    // It is worked out between two frames.
    [Fact]
    public void IsWorkedOutQuickly() {

        var system = TestData.EarthMoon();
        var state = Outbound(system, 300_000, 150_000, out _);

        _ = new SpaceTrack(system, state, 150_000);

        var clock = System.Diagnostics.Stopwatch.StartNew();

        for (var i = 0; i < 10; i++) {

            _ = new SpaceTrack(system, state, 150_000);

        }

        Assert.True(clock.Elapsed.TotalMilliseconds / 10 < 40, $"{clock.Elapsed.TotalMilliseconds / 10} ms");
        Console.WriteLine($"track {clock.Elapsed.TotalMilliseconds / 10:F1} ms, {new SpaceTrack(system, state, 150_000).Times.Count} points");

    }

    [Fact]
    public void EndsWhereItMeetsTheAir() {

        var system = TestData.EarthMoon();
        var earth = system.Find("Earth")!;
        var state = new StateVector(new double3(2.0e8, 0, 0), new double3(-1_000, 0, 200));
        var track = new SpaceTrack(system, state, 0);

        Assert.True(track.Pass(earth.Index) is { Meets: true } pass && Math.Abs(pass.Time - track.End) < 1);
        Assert.InRange(track.From(earth.Index)[^1].Length() - earth.Radius, 119_900, 120_100);

    }

    [Fact]
    public void FlownWayIsSeenFromABodyThatDoesNotTurn() {

        var system = TestData.EarthMoon();
        var moon = system.Find("Moon")!;
        var way = new FlownWay();
        var head = (FlownPoint?)null;
        var place = double3.Zero;

        // A straight line past the root, noted down over the turning Earth.
        for (var i = 0; i < 200; i++) {

            var time = i * 600.0;

            place = new double3(-6.0e7 + i * 1.0e6, 0, 3.0e7);
            head = FlownPoint.Extend(head, 0, system.WorldToBodyFixed(0, place, time), time);

            if (i % 50 == 0) {

                way.Update(system, head, 0);

            }

        }

        way.Update(system, head, 0);

        Assert.Equal(200, way.Points.Length);

        foreach (var point in way.Points) {

            Assert.InRange(point.Z, 3.0e7 - 1, 3.0e7 + 1);

        }

        way.Update(system, head, moon.Index);

        Assert.True((way.Points[^1] - (place - system.StateAt(moon.Index, 199 * 600.0).Position)).Length() < 1);

    }

    [Fact]
    public void FlownWayGoesRoundOnlyOnce() {

        var system = TestData.EarthMoon();
        var way = new FlownWay();
        var head = (FlownPoint?)null;

        for (var i = 0; i < 300; i++) {

            var angle = i * 2 * Math.PI / 100;

            head = FlownPoint.Extend(head, 0, system.WorldToBodyFixed(0, new double3(Math.Cos(angle), 0, Math.Sin(angle)) * 7.0e6, i * 60.0), i * 60.0);

        }

        way.Update(system, head, 0);

        Assert.InRange(way.Points.Length, 100, 102);

    }

}
