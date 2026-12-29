using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Physics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// New Glenn, and New Shepard, which goes up and down without an orbit and brings its crew back under parachutes.
public class BlueOriginTests {

    private const double Step = 0.02;

    private static MissionPlan Plan(string vehicle, string mission) => new MissionPlanner(TestData.EarthMoon(), TestData.Library) { Threads = 4 }.Plan(StageBuilder.Copy(TestData.Catalog.Vehicle(vehicle)!), TestData.Catalog.Mission(mission)!);

    private static (FlightSimulation Simulation, Vessel Vessel) Stand(string vehicle) {

        var simulation = new FlightSimulation(TestData.EarthMoon(), new FreeRigidBodyWorld()) { Autopilot = true };
        var definition = TestData.Vehicle(vehicle);
        var pad = simulation.Pads.First(p => p.Name == definition.Data.Site);

        return (simulation, simulation.Spawn(definition, pad.Body, pad.Mount, pad.Frame, 0));

    }

    [Theory]
    [InlineData("new-glenn-orbit")]
    [InlineData("new-glenn-transfer")]
    public void NewGlennDeliversAndLandsAtSea(string mission) {

        var plan = Plan("new-glenn", mission);

        Assert.Empty(plan.Problems);

        var booster = plan.Rehearsal.Stages.Find(s => s.Stage == "booster")!;

        Assert.Equal(VesselFate.Landed, booster.Fate);
        Assert.InRange(booster.Range, 300_000, 1_200_000);

    }

    // Only the vessel looked at has a body of its own, so each has to come down well when the other one is.
    [Theory]
    [InlineData("booster")]
    [InlineData("capsule")]
    public void NewShepardLandsWhicheverIsLookedAt(string looked) {

        var (simulation, stack) = Stand("new-shepard");
        var speed = 0.0;
        var most = 0;

        // Nobody is asked about anything.
        simulation.Autopilot = false;
        simulation.Engage(stack, true);

        while (simulation.Time < 900 && (simulation.Vessels.Count < 2 || simulation.Vessels.Any(v => v.Fate == VesselFate.Flying))) {

            if (simulation.Vessels.FirstOrDefault(v => v.Fate == VesselFate.Flying && v.LowestStage == v.HighestStage && v.Vehicle.Stages[v.LowestStage].Data.Id == looked) is { } vessel) {

                simulation.Focus = vessel;

            }

            simulation.Step(Step, simulation.Time + Step);

            if (Capsule(simulation) is { Fate: VesselFate.Flying } capsule) {

                speed = capsule.Velocity.Length() > 0 ? capsule.Environment.AirSpeed : speed;
                most = Math.Max(most, capsule.Canopies.Count(c => c.Phase == CanopyPhase.Out && c.Spread > 0.95));

            }

        }

        Assert.Equal(2, simulation.Vessels.Count);
        Assert.All(simulation.Vessels, v => Assert.Equal(VesselFate.Landed, v.Fate));
        Assert.InRange(simulation.Records.Single(r => r.Vessel != Capsule(simulation)!.Id).Miss, 0, 5);
        Assert.InRange(Capsule(simulation)!.Peak, 100_000, 115_000);
        Assert.DoesNotContain(Capsule(simulation)!.Canopies, c => c.Torn);
        Assert.Equal(3, most);

        // Jets under it take most of what the parachutes leave, about seven metres per second.
        Assert.InRange(speed, 0, 4);

    }

    private static Vessel? Capsule(FlightSimulation simulation) => simulation.Vessels.FirstOrDefault(v => v.LowestStage == v.HighestStage && v.Vehicle.Stages[v.LowestStage].Data.Id == "capsule");

    // A capsule let go over the ground, falling at a speed.
    private static (FlightSimulation Simulation, Vessel Capsule) Drop(double height, double speed) {

        var (simulation, stack) = Stand("new-shepard");
        var up = double3.Normalize(stack.CenterOfMass);

        stack.Situation = VesselSituation.Flying;
        simulation.Separate(stack, 0);
        stack.Position += up * height;
        stack.Velocity -= up * speed;

        return (simulation, stack);

    }

    private static void Open(Vessel vessel, string group) => vessel.GroupTarget[vessel.Vehicle.GroupIndex(group)] = 1;

    [Fact]
    public void ParachutesOpenOverTimeAndHoldTheirLoad() {

        var (simulation, capsule) = Drop(1500, 40);
        var main = Array.FindIndex(capsule.Vehicle.Parts, p => p.Data.Parachute?.Group == "mains");

        Open(capsule, "mains");
        MissionTests.Fly(simulation, 1, () => false);

        Assert.Equal(CanopyPhase.Out, capsule.Canopies[main].Phase);
        Assert.True(capsule.Canopies[main].Spread < 0.4);

        MissionTests.Fly(simulation, 40, () => false);

        // It breathes, so it is never quite still.
        Assert.InRange(capsule.Canopies[main].Spread, 0.85, 1.12);
        Assert.InRange(capsule.Environment.AirSpeed, 5.5, 9.5);
        Assert.True(double3.Dot(capsule.Rotation * double3.UnitY, double3.Normalize(capsule.CenterOfMass)) > 0.95);

    }

    [Fact]
    public void ParachutesTearInTooMuchAir() {

        var (simulation, capsule) = Drop(3000, 280);

        Open(capsule, "mains");
        MissionTests.Fly(simulation, 6, () => false);

        Assert.Contains(capsule.Canopies, c => c.Torn && c.Phase == CanopyPhase.Gone);

    }

}
