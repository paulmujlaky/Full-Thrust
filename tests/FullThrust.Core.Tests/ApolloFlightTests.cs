using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Physics;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;
using Xunit.Abstractions;

namespace FullThrust.Core.Tests;

// Apollo 11, against the times in NASA SP-4029.
public class ApolloFlightTests(ITestOutputHelper output) {

    private const double Latitude = 0.674 * Math.PI / 180;
    private const double Longitude = 23.473 * Math.PI / 180;

    // From the pad to the sea, as the planner makes of it. The real one took 195.3 hours.
    [Fact]
    public void GoesToTheMoonAndBack() {

        var (vehicle, mission) = (StageBuilder.Copy(TestData.Catalog.Vehicle("saturn-v")!), TestData.Catalog.Mission("apollo-11")!);
        var plan = new MissionPlanner(TestData.EarthMoon(), TestData.Library) { Threads = 4 }.Plan(vehicle, mission);
        var flown = plan.Rehearsal;

        output.WriteLine($"start {plan.Tuning.Start:F0} s, pitch {plan.Tuning.EndPitch}, {flown.Left:F0} kg left in orbit, {flown.Duration / 3600:F1} h, {string.Join(" ", plan.Problems)}");

        Assert.Empty(plan.Problems);
        Assert.Null(flown.Stuck);
        Assert.InRange(flown.Duration / 3600, 185, 205);
        Assert.Contains(flown.Stages, s => s.Stage == "command-module" && s.Fate == VesselFate.Splashed);
        Assert.DoesNotContain(flown.Stages, s => s.Stage.StartsWith("lm-") && s is { Fate: VesselFate.Lost, Spent: false });

        var folder = Directory.CreateTempSubdirectory("full-thrust-plans").FullName;

        try {

            var cache = new PlanCache(folder, TestData.Library, [TestData.EarthMoonPath]);

            cache.Keep(vehicle, mission, plan);

            var kept = cache.Find(vehicle, mission);

            Assert.NotNull(kept);
            Assert.Equal(plan.Tuning.Start, kept.Tuning.Start);
            Assert.Equal(flown.Duration, kept.Rehearsal.Duration);

        } finally {

            Directory.Delete(folder, true);

        }

    }

    // From an orbit round the Moon down to Tranquility, up again and back to the command module.
    [Fact]
    public void LanderComesBackToItsMothership() {

        var data = VehicleCompiler.Compile(TestData.Catalog.Vehicle("saturn-v")!, TestData.Catalog.Mission("apollo-11")!, TestData.Library).Data;

        data.Phases.Find(p => p.Id == "service-module-extraction")!.Next = "service-module-undocking";

        var vehicle = VehicleDefinition.Build(data);
        var system = TestData.EarthMoon();
        using var bodies = new FreeRigidBodyWorld();
        var simulation = new FlightSimulation(system, bodies) { Autopilot = true };
        var moon = system.Find("Moon")!;
        var stack = simulation.Spawn(vehicle, 0, new double3(system.Root.Radius, 0, 0), doubleQuat.Identity, 0);

        Orbit(stack, system, moon, moon.Radius + 111_000);
        simulation.Release(stack);
        stack.Guide = new GuideState { Phase = vehicle.PhaseIndex("s-ivb-release"), Engaged = true, Arrive = -23.2 * 3600 };

        var lander = (Vessel?)null;
        var (fastest, left, apart, landed) = (0.0, 0.0, 0.0, 0.0);

        while (simulation.Time < 60 * 3600) {

            Step(simulation);

            lander ??= simulation.Vessels.FirstOrDefault(v => v.Phase?.Id == "lm-ascent-free");

            if (lander is null) {

                continue;

            }

            if (landed == 0 && lander.Situation == VesselSituation.Held) {

                landed = simulation.Time;
                left = lander.Propellant(lander.LowestStage);

                var place = double3.Normalize(CelestialSystem.BodyFixedPoint(moon, Latitude, Longitude, 0));

                apart = (double3.Normalize(system.WorldToBodyFixed(moon.Index, lander.CenterOfMass, simulation.Time)) - place).Length() * moon.Radius;

            }

            fastest = landed == 0 ? lander.Environment.AirSpeed : fastest;

            if (landed > 0 && lander.Situation == VesselSituation.Docked) {

                break;

            }

        }

        output.WriteLine($"touched down at {fastest:F1} m/s, {apart:F0} m off, {left:F0} kg left; docked {(simulation.Time - landed) / 3600:F1} h later");

        Assert.NotNull(lander);
        Assert.Equal(VesselSituation.Docked, lander.Situation);
        Assert.InRange(fastest, 0, 3);
        Assert.InRange(apart, 0, 200);
        Assert.InRange(left, 250, 1_000);
        Assert.InRange((simulation.Time - landed) / 3600, 22, 30);

    }

    private static void Orbit(Vessel stack, CelestialSystem system, CelestialBody moon, double radius) {

        for (var p = 0; p < stack.Parts.Length; p++) {

            stack.Parts[p] &= stack.Vehicle.Parts[p].Stage >= 2 && stack.Vehicle.Parts[p].Data.Jettison != "escape";

        }

        (stack.Stages[0], stack.Stages[1]) = (false, false);
        stack.Flown = true;
        stack.UpdateMass();

        // Over the landing site when the lander gets there.
        var place = double3.Normalize(moon.RotationAt(5 * 3600) * CelestialSystem.BodyFixedPoint(moon, Latitude, Longitude, 0));
        var along = double3.Normalize(double3.Cross(place, moon.AngularVelocity));
        var frame = system.StateAt(moon.Index, 0);

        stack.Rotation = GuideMath.Attitude(along, place);
        stack.Position = frame.Position + place * radius - stack.Rotation * stack.Mass.CenterOfMass;
        stack.Velocity = frame.Velocity + along * Math.Sqrt(moon.GravitationalParameter / radius);
        stack.AngularVelocity = double3.Zero;
        stack.SasTarget = stack.Rotation;

    }

    private static void Step(FlightSimulation simulation) {

        var limit = simulation.WarpLimit;

        if (simulation.Allows(TimeWarpMode.Rails, 100, out _) && double.IsFinite(limit) && limit - simulation.Time > 30) {

            simulation.Coast(Math.Min(simulation.Time + Math.Max((limit - simulation.Time) * 0.5, 10), limit - 15));

            return;

        }

        simulation.Step(0.04, simulation.Time + 0.04);

    }

}
