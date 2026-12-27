using System.Diagnostics;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Physics;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;
using Xunit.Abstractions;

namespace FullThrust.Core.Tests;

public class ArtemisTests(ITestOutputHelper output) {

    private const double Hour = 3600;
    private const double Day = 86_400;

    // The end pitch the planner finds for this rocket's first orbit.
    private const double Pitch = 24;

    // Newton, seconds and kilograms of Orion's main engine and of the craft with it.
    private static readonly Push Orion = new(26_700, 26_700 / (316 * 9.80665), 26_000);
    private static readonly Push Small = new(0, 0, 1);

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(15)]
    [InlineData(24)]
    public void ASmallPushLeadsRoundTheMoonAndHome(int day) {

        var system = TestData.EarthMoon();
        var earth = system.Root;
        var moon = earth.Children[0];

        var begin = day * Day;
        var flyby = moon.Radius + 6.5e6;
        var home = earth.Radius + 40_000;

        var clock = Stopwatch.StartNew();
        var free = FlybyWay.Free(system, moon, begin, earth.Radius + 300_000, flyby, home);

        output.WriteLine($"planned in {clock.ElapsedMilliseconds} ms");
        Assert.NotNull(free);

        // From the low point of an orbit of a day, lying as planned.
        var plan = free.Value;
        var ahead = double3.Normalize(double3.Cross(double3.Cross(plan.Start, double3.Normalize(system.StateAt(moon.Index, plan.Arrive).Position)), plan.Start));
        var radius = earth.Radius + 300_000;
        var size = Math.Cbrt(earth.GravitationalParameter * Math.Pow(23.6 * Hour / (2 * Math.PI), 2));
        var speed = Math.Sqrt(earth.GravitationalParameter * (2 / radius - 1 / size));

        if (double3.Dot(double3.Cross(plan.Start, ahead), FlybyWay.Against(system, moon, plan.Arrive)) > 0) {

            ahead = -ahead;

        }

        var from = begin - Hour;
        var state = SpacePath.Advance(system, new StateVector(plan.Start * radius, ahead * speed), begin, from);

        var guess = FlybyWay.Spread(system, earth, state, from, Orion, new Burn(begin, new double3(plan.Speed - speed, 0, 0)));

        Assert.NotNull(guess);

        var burn = FlybyWay.Reach(system, moon, earth, state, from, Orion, guess.Value, flyby, plan.Arrive, true);

        Assert.NotNull(burn);

        var (after, end) = burn.Value.Fly(system, earth, state, from, Orion);
        var middle = SpacePath.Advance(system, after, end, end + Day);
        var trim = FlybyWay.Return(system, moon, earth, middle, end + Day, Small, new Burn(end + Day, default), flyby, home, false);

        Assert.NotNull(trim);

        (after, end) = trim.Value.Fly(system, earth, middle, end + Day, Small);

        var pass = FlybyWay.Pass(system, moon, after, end)!.Value;
        var back = FlybyWay.Perigee(system, moon, pass)!.Value;

        output.WriteLine($"burn {burn.Value.Speed.Length():F1} m/s, trim {trim.Value.Speed.Length():F1} m/s, Moon after {(pass.Time - begin) / Hour:F1} h at {(pass.Seen.Position.Length() - moon.Radius) / 1000:F0} km, home {(back.Time - pass.Time) / Hour:F1} h later at {(back.State.Position.Length() - earth.Radius) / 1000:F1} km");

        Assert.InRange(burn.Value.Speed.Length(), 330, 420);
        Assert.InRange(trim.Value.Speed.Length(), 0, 60);
        Assert.InRange(pass.Seen.Position.Length() - moon.Radius, 6.4e6, 6.6e6);
        Assert.InRange(back.State.Position.Length() - earth.Radius, 30_000, 50_000);

    }

    [Fact]
    public void ADistantOrbitHolds() {

        var system = TestData.EarthMoon();
        var moon = system.Root.Children[0];
        var state = DistantOrbit.Crossing(system, moon, 5 * Day, 7e7);
        var (nearest, furthest) = (double.MaxValue, 0.0);

        SpacePath.Advance(system, state, 5 * Day, 33 * Day, (now, time) => {

            var range = (now.Position - system.StateAt(moon.Index, time).Position).Length();

            nearest = Math.Min(nearest, range);
            furthest = Math.Max(furthest, range);

            return true;

        });

        output.WriteLine($"{nearest / 1000:F0} to {furthest / 1000:F0} km");

        Assert.InRange(nearest, 6e7, 7.1e7);
        Assert.InRange(furthest, 7e7, 9.5e7);

    }

    // The whole flight from the pad to the water.
    [Theory]
    [InlineData("artemis-1", 24, 28)]
    [InlineData("artemis-2", 7, 10)]
    public void FliesHome(string id, double fewest, double most) {

        var system = TestData.EarthMoon();
        var earth = system.Root;
        var mission = TestData.Catalog.Mission(id)!;
        var start = LaunchWindow.Find(system, mission, TestData.Library.Site(mission.Site))!.Value;
        var compiled = VehicleCompiler.Compile(TestData.Catalog.Vehicle("sls")!, mission, TestData.Library, new MissionTuning { EndPitch = Pitch, Start = start });

        Assert.Empty(compiled.Problems);
        output.WriteLine($"day {start / Day:F2}");

        using var bodies = new FreeRigidBodyWorld();
        var simulation = new FlightSimulation(system, bodies) { Autopilot = true };
        var pad = simulation.Pads.First(p => p.Name == compiled.Data.Site);
        var vessel = simulation.Spawn(VehicleDefinition.Build(compiled.Data), pad.Body, pad.Mount, pad.Frame, start);
        var burned = "";

        simulation.Engage(vessel, true);

        while (simulation.Time < start + most * Day && vessel.Fate == VesselFate.Flying && vessel.Phase is not null) {

            var limit = simulation.WarpLimit;

            if (simulation.Allows(TimeWarpMode.Rails, 100, out _) && double.IsFinite(limit) && limit - simulation.Time > 30) {

                simulation.Coast(Math.Min(simulation.Time + Math.Max((limit - simulation.Time) * 0.5, 10), limit - 15));

            } else {

                simulation.Step(0.04, simulation.Time + 0.04);

            }

            if (vessel.Phase?.Id is { } phase && phase != burned && vessel.Guide.Part == 3 && vessel.Guide.Gained > 0) {

                burned = phase;
                output.WriteLine($"{(simulation.Time - start) / Hour,7:F1} h  {phase} {vessel.Guide.Burn.Speed.Length():F1} m/s");

            }

        }

        var place = system.WorldToBodyFixed(earth.Index, vessel.Position, simulation.Time);

        output.WriteLine($"{(simulation.Time - start) / Day:F1} days, lat {Math.Asin(place.Y / place.Length()) * 180 / Math.PI:F1} lon {Math.Atan2(-place.Z, place.X) * 180 / Math.PI:F1}");

        Assert.Equal(VesselFate.Splashed, vessel.Fate);
        Assert.InRange((simulation.Time - start) / Day, fewest, most);

    }

}
