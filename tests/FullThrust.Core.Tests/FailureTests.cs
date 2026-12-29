using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// What becomes of a flight when more than an engine gives out.
public class FailureTests {

    private static FlightSimulation Fly(string vehicle, double until, Mishap? mishap = null, FailureRate rate = FailureRate.Off) {

        var simulation = MissionTests.Launch(rate, vehicle: TestData.Vehicle(vehicle));

        simulation.Scenic = true;
        MissionTests.Fly(simulation, until, () => false);

        if (mishap is { } what) {

            simulation.Cause(simulation.Focus!, what);

        }

        return simulation;

    }

    private static void Wait(FlightSimulation simulation, double seconds) => MissionTests.Fly(simulation, simulation.Time + seconds, () => false);

    [Fact]
    public void ABurstTankTakesTheStackApartFromBelow() {

        var simulation = Fly("starship-v3", 60, Mishap.Tank);

        Wait(simulation, 0.1);

        Assert.Equal(VesselFate.Lost, simulation.Records.Single().Fate);
        Assert.Equal(0, simulation.Records.Single().Stage);
        Assert.Contains(simulation.Vessels, v => v.Wild && v.LowestStage == 1);
        Assert.Contains(simulation.Blasts, b => b.Kind == BlastKind.Fireball && b.Radius > 100);

        Wait(simulation, 4);

        Assert.Equal(2, simulation.Records.Count(r => r.Fate == VesselFate.Lost));

    }

    [Fact]
    public void ItGoesUpOnThePadASecondAfterTheFire() {

        var simulation = Fly("starship-v3", 1, Mishap.Pad);

        Wait(simulation, 0.4);

        Assert.True(simulation.Focus!.Fires[0].Heat > 0.5);
        Assert.Empty(simulation.Blasts);

        Wait(simulation, 5);

        Assert.All(simulation.Records, r => Assert.Equal(VesselFate.Lost, r.Fate));
        Assert.NotEmpty(simulation.Scars);

        Wait(simulation, 60);

        // What was thrown lies on the ground by now, or has gone down in the sea.
        Assert.True(simulation.Wrecks.Count > 20);
        Assert.All(simulation.Wrecks, w => Assert.True(w.Resting || w.Afloat || w.Velocity.Length() < 40, $"{w.Kind} {w.Index} still goes {w.Velocity.Length():F0} m/s."));

        simulation.Forget();

        Assert.Empty(simulation.Scars);
        Assert.Empty(simulation.Wrecks);

    }

    [Fact]
    public void AJointCutsTheTankAndTheBoostersFlyOnUntilTheyAreBlownUp() {

        var simulation = Fly("space-shuttle", 60, Mishap.Joint);

        Wait(simulation, 2);

        Assert.Contains(simulation.Focus!.Troubles, t => t.Kind == Trouble.Joint && t.Way != double3.Zero);

        Wait(simulation, 19);

        Assert.Contains(simulation.Records, r => r.Fate == VesselFate.Lost);
        Assert.Contains(simulation.Vessels, v => v.Wild && v.Thrust > 0);

        Wait(simulation, 40);

        Assert.DoesNotContain(simulation.Vessels, v => v.Wild && v.Thrust > 0);

    }

    [Fact]
    public void KeroseneEnginesNeverBurnGreen() {

        var simulation = Fly("falcon-9", 40, Mishap.Green);

        Wait(simulation, 5);

        Assert.All(simulation.Focus!.Engines, e => Assert.Equal(0, e.Copper));

    }

    [Fact]
    public void AnEngineThatBurnsItsWallEndsGreen() {

        var simulation = Fly("new-glenn", 40, Mishap.Green);

        Wait(simulation, 5);

        var engine = simulation.Focus!.Engines.Single(e => e.Copper > 0);

        Assert.InRange(engine.Copper, 0.4, 1);
        Assert.False(engine.Failed);

        Wait(simulation, 4);

        Assert.Contains(simulation.Focus!.Engines, e => e.Failed && e.Bursts);
        Assert.Contains(simulation.Blasts, b => b.Kind == BlastKind.Engine);

    }

    [Fact]
    public void FireComesOutAtTheFootOfEveryStage() {

        foreach (var id in TestData.Vehicles().Select(v => (string)v[0])) {

            var simulation = MissionTests.Launch(vehicle: TestData.Vehicle(id));
            var vessel = simulation.Focus!;

            simulation.Cause(vessel, Mishap.Fire);

            var burning = Array.FindIndex(vessel.Fires, f => f.Heat > 0);
            var stage = vessel.Vehicle.Stages[burning];

            Assert.True(vessel.Fires[burning].Place.Y <= stage.Base + 1e-6, id);

        }

    }

    [Fact]
    public void ABoosterThatLosesTankPressureComesDownAtSea() {

        var simulation = MissionTests.Launch(vehicle: TestData.Vehicle("starship-v3"));
        Vessel? booster = null;

        MissionTests.Fly(simulation, 600, () => (booster = simulation.Vessels.FirstOrDefault(v => v.Phase?.Program == "boostback")) is not null);
        booster!.Troubles[0] = new StageTrouble { Rolled = true, Returned = true, Kind = Trouble.Slack, Fuse = 1 };
        MissionTests.Fly(simulation, 900, () => simulation.Records.Count > 0, () => MissionTests.Commit(simulation));

        Assert.Equal(VesselFate.Splashed, simulation.Records[0].Fate);

    }

    [Fact]
    public void TheChargesOpenEveryStage() {

        var simulation = Fly("falcon-9", 40);
        var focus = simulation.Focus!;

        simulation.Terminate(focus);

        Assert.Equal(2, simulation.Blasts.Count(b => b.Kind == BlastKind.Charge));
        Assert.DoesNotContain(focus, simulation.Vessels);
        Assert.True(simulation.Wrecks.Count > 30);

    }

    [Fact]
    public void StagesLetGoAboutAsOftenAsTheyDid() {

        var realistic = new EngineFailures(77) { Rate = FailureRate.Realistic };
        var frequent = new EngineFailures(77) { Rate = FailureRate.Frequent };
        var off = new EngineFailures(77);

        Assert.InRange(Enumerable.Range(0, 20_000).Count(_ => realistic.Strikes([0.03, 0.2])) / 20_000.0, 0.025, 0.035);
        Assert.InRange(Enumerable.Range(0, 20_000).Count(_ => frequent.Strikes([0.03, 0.2])) / 20_000.0, 0.19, 0.21);
        Assert.Equal(0, Enumerable.Range(0, 1000).Count(_ => off.Strikes([1, 1])));

    }

    [Fact]
    public void ShellCellsCoverTheHullOnce() {

        foreach (var stage in TestData.Vehicle("starship-v3").Stages) {

            var cells = HullShell.Cells(stage);
            var area = cells.Sum(c => (c.Top - c.Bottom) * (c.To - c.From));

            Assert.InRange(cells.Length, 6, HullShell.MostCells);
            Assert.Equal(stage.Data.Length * 2 * Math.PI, area, 6);

        }

    }

}
