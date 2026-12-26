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

    [Fact]
    public void NewShepardIsPlannedWithoutAnOrbit() {

        var plan = Plan("new-shepard", "new-shepard-hop");

        Assert.Empty(plan.Problems);
        Assert.InRange(plan.Rehearsal.Height, 100_000, 115_000);
        Assert.Equal(2, plan.Rehearsal.Stages.Count);
        Assert.All(plan.Rehearsal.Stages, s => Assert.Equal(VesselFate.Landed, s.Fate));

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

    private static List<int> Mains(Vessel vessel) => [.. Enumerable.Range(0, vessel.Canopies.Length).Where(p => vessel.Vehicle.Parts[p].Data.Parachute?.Group == "mains")];

    [Fact]
    public void ParachutesSwayAndKeepOutOfEachOther() {

        var (simulation, capsule) = Drop(1500, 40);
        var mains = Mains(capsule);
        var nearest = double.MaxValue;
        var farthest = 0.0;
        var (least, most) = (double.MaxValue, 0.0);
        var touched = false;

        simulation.Wind = double3.Cross(double3.UnitY, double3.Normalize(capsule.CenterOfMass)) * 5;
        Open(capsule, "mains");
        MissionTests.Fly(simulation, 25, () => false);

        MissionTests.Fly(simulation, 90, () => {

            for (var a = 0; a < mains.Count; a++) {

                var one = capsule.Canopies[mains[a]];
                var next = capsule.Canopies[mains[(a + 1) % mains.Count]];
                var apart = (one.Place - next.Place).Length() / (Parachutes.Radius(capsule.Vehicle.Parts[mains[a]].Data.Parachute!, one) * 2);

                (nearest, farthest) = (Math.Min(nearest, apart), Math.Max(farthest, apart));
                touched |= one.Press.Length() > 0;

            }

            var sink = -double3.Dot(capsule.Environment.AirVelocity, double3.Normalize(capsule.CenterOfMass));

            (least, most) = (Math.Min(least, sink), Math.Max(most, sink));

            return false;

        });

        // They bump and give a little, but none goes through another.
        Assert.True(touched);
        Assert.InRange(nearest, 0.7, 1);
        Assert.InRange(farthest, nearest + 0.1, 1.9);
        Assert.InRange(least, 4, 7.5);
        Assert.InRange(most, 7.5, 12);

    }

    [Fact]
    public void WindCarriesWhatHangsUnderParachutes() {

        double3 Fall(double3 wind) {

            var (simulation, capsule) = Drop(1500, 40);

            simulation.Wind = wind;
            Open(capsule, "mains");
            MissionTests.Fly(simulation, 60, () => false);

            return capsule.CenterOfMass;

        }

        var (_, stack) = Stand("new-shepard");
        var east = double3.Normalize(double3.Cross(double3.UnitY, double3.Normalize(stack.CenterOfMass)));

        Assert.InRange(double3.Dot(Fall(east * 5) - Fall(double3.Zero), east), 150, 600);

    }

    [Fact]
    public void ParachutesComeToLieOnTheGround() {

        var (simulation, stack) = Stand("new-shepard");

        simulation.Autopilot = false;
        simulation.Engage(stack, true);
        MissionTests.Fly(simulation, 900, () => Capsule(simulation) is { Fate: VesselFate.Flying } flying && flying.Environment.GroundAltitude < 2000 && simulation.Time > 300);

        var capsule = Capsule(simulation)!;

        simulation.Focus = capsule;
        simulation.Wind = double3.Normalize(double3.Cross(double3.UnitY, capsule.CenterOfMass)) * 9;
        MissionTests.Fly(simulation, simulation.Time + 300, () => capsule.Fate != VesselFate.Flying);

        Assert.Equal(VesselFate.Landed, capsule.Fate);

        MissionTests.Fly(simulation, simulation.Time + 60, () => false);

        Assert.All(Mains(capsule), p => {

            Assert.True(capsule.Canopies[p].Down);
            Assert.InRange(capsule.Canopies[p].Height, 0, 1);
            Assert.InRange((capsule.Canopies[p].Place - capsule.Canopies[p].Foot).Length(), 3, 38);

        });

    }

    [Fact]
    public void ParachutesTearInTooMuchAir() {

        var (simulation, capsule) = Drop(3000, 280);

        Open(capsule, "mains");
        MissionTests.Fly(simulation, 6, () => false);

        Assert.Contains(capsule.Canopies, c => c.Torn && c.Phase == CanopyPhase.Gone);

    }

    [Fact]
    public void HopReadsAsOne() {

        var library = TestData.Library;
        var vehicle = TestData.Catalog.Vehicle("new-shepard")!;
        var mission = TestData.Catalog.Mission("new-shepard-hop")!;

        Assert.True(mission.Suborbital);
        Assert.Equal([Endings.Parachute], MissionChoices.For(vehicle, mission, "capsule", library));

        var lines = MissionOutline.Read(vehicle, mission, library);

        Assert.Contains(lines, l => l is { Title: "Highest point", Detail: "106 km" });
        Assert.Contains(lines, l => l is { Title: "Crew capsule", Detail: "Parachute landing" });
        Assert.DoesNotContain(lines, l => l.Title == "Reach orbit");

        Assert.Equal("Jacklyn", MissionOutline.Read(TestData.Catalog.Vehicle("new-glenn")!, TestData.Catalog.Mission("new-glenn-orbit")!, library).Find(l => l.Part == MissionPart.Ending)!.Detail);

    }

}
