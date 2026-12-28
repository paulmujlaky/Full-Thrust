using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// What Super Heavy and the ship can lose on the way down and still be caught.
public class EngineLossTests {

    // Kills engines of some groups so many seconds into a landing burn, or drains its tanks, and notes which burn in it and at its end, and how far from the tower that is.
    private static (VesselFate Fate, HashSet<string> Lit, HashSet<string> Last, bool Aborted, double Off) Land(int stage, string[] groups, int dead, double after, double fuel = 1, VehicleDefinition? vehicle = null) {

        var simulation = MissionTests.Launch(vehicle: vehicle);
        var lit = new HashSet<string>();
        var last = new HashSet<string>();
        var system = TestData.EarthMoon();
        var aborted = false;
        var off = 0.0;
        var start = 0.0;
        var failed = false;

        MissionTests.Fly(simulation, 9000, () => simulation.Records.Any(r => r.Stage == stage), () => {

            MissionTests.Commit(simulation);

            if (simulation.Focus is not { Phase.Program: "landing", Fate: VesselFate.Flying } vessel || vessel.LowestStage != stage) {

                return;

            }

            var engines = vessel.Vehicle.Stages[stage].Engines;

            if (start == 0) {

                start = simulation.Time;

                foreach (var tank in vessel.Vehicle.Stages[stage].Tanks) {

                    vessel.Tanks[tank] *= fuel;

                }

            }

            var pad = (LaunchPad)simulation.Target(vessel)!;
            var place = pad.ToPad(system.WorldToBodyFixed(pad.Body, vessel.CenterOfMass, simulation.Time));

            aborted = vessel.Guide.Aborted;
            off = new double3(place.X - pad.Data.Catch!.Hinge[0], 0, place.Z - pad.Data.Catch.Hinge[2]).Length();

            if (!failed && simulation.Time - start >= after) {

                var pool = engines.Where(e => groups.Contains(vessel.Vehicle.Engines[e].Group)).ToArray();

                failed = true;

                for (var i = 0; i < dead; i++) {

                    EngineFailures.Fail(vessel, pool[i * pool.Length / dead]);

                }

            }

            if (vessel.UnderPower) {

                last = [.. engines.Where(e => vessel.Engines[e].Thrust > 0).Select(e => vessel.Vehicle.Engines[e].Group)];
                lit.UnionWith(last);

            }

        });

        return (simulation.Records.First(r => r.Stage == stage).Fate, lit, last, aborted, off);

    }

    [Theory]
    [InlineData("center", 1, VesselFate.Caught)]
    [InlineData("center", 2, VesselFate.Caught)]
    [InlineData("center", 3, VesselFate.Lost)]
    [InlineData("middle", 1, VesselFate.Caught)]
    [InlineData("middle", 2, VesselFate.Caught)]
    [InlineData("middle", 3, VesselFate.Lost)]
    public void TheBoosterStandsTwoDeadEnginesAndNoMore(string ring, int dead, VesselFate fate) {

        var landed = Land(0, ring == "center" ? ["center"] : ["inner", "staging"], dead, 0);

        Assert.Equal(fate, landed.Fate);
        Assert.DoesNotContain("outer", landed.Lit);

    }

    // Rehearsed plans climb flatter and bring the booster back lighter and slower than the kit's own numbers.
    [Theory]
    [InlineData("center", 0, 0, VesselFate.Caught)]
    [InlineData("center", 1, 0, VesselFate.Caught)]
    [InlineData("center", 1, 9, VesselFate.Caught)]
    [InlineData("center", 2, 0, VesselFate.Caught)]
    [InlineData("center", 3, 0, VesselFate.Lost)]
    [InlineData("middle", 2, 0, VesselFate.Caught)]
    [InlineData("middle", 3, 0, VesselFate.Lost)]
    public void SoItIsOnARehearsedPlan(string ring, int dead, double after, VesselFate fate) {

        var tuning = new MissionTuning { EndPitch = 16, Reserve = { ["booster"] = 411_500 } };
        var made = VehicleCompiler.Compile(TestData.Catalog.Vehicle("starship-v3")!, TestData.Catalog.Mission("starship-return")!, TestData.Library, tuning);
        var landed = Land(0, ring == "center" ? ["center"] : ["inner", "staging"], dead, after, vehicle: VehicleDefinition.Build(made.Data));

        Assert.Equal(fate, landed.Fate);
        Assert.Equal(fate == VesselFate.Lost, landed.Aborted);

    }

    [Theory]
    [InlineData(1, 1, VesselFate.Caught)]
    [InlineData(1, 6, VesselFate.Caught)]
    [InlineData(2, 1, VesselFate.Lost)]
    [InlineData(2, 6, VesselFate.Lost)]
    public void TheShipStandsOneDeadEngineInTheFlipAndNoMore(int dead, double after, VesselFate fate) => Assert.Equal(fate, Land(1, ["sea"], dead, after).Fate);

    [Fact]
    public void AMiddleEngineStaysOnForADeadCenterOne() => Assert.Contains(Land(0, ["center"], 1, 0).Last, g => g is "inner" or "staging");

    [Theory]
    [InlineData(0, 3, 0, 1)]
    [InlineData(0, 6, 6, 1)]
    [InlineData(0, 13, 8, 1)]
    [InlineData(0, 0, 0, 0.3)]
    [InlineData(1, 2, 3, 1)]
    [InlineData(1, 3, 5, 1)]
    [InlineData(1, 0, 0, 0.3)]
    public void AHopelessCatchEndsBesideTheTower(int stage, int dead, double after, double fuel) {

        var landed = Land(stage, stage == 0 ? ["center", "inner", "staging"] : ["sea"], dead, after, fuel);

        Assert.Equal(VesselFate.Lost, landed.Fate);
        Assert.True(landed.Aborted);
        Assert.InRange(landed.Off, 30, 150);

    }

    [Fact]
    public void WithThreeDeadBeforeTheChoiceThereIsNoCatch() {

        var simulation = MissionTests.Launch();

        MissionTests.Fly(simulation, 250, () => simulation.Focus is { LowestStage: 0, HighestStage: 0 } booster && simulation.CanChoose(booster));

        var focus = simulation.Focus!;

        foreach (var e in focus.Vehicle.Stages[0].Engines.Take(2)) {

            EngineFailures.Fail(focus, e);

        }

        Assert.True(simulation.Checks(focus).Engines);

        EngineFailures.Fail(focus, focus.Vehicle.Stages[0].Engines[2]);

        Assert.False(simulation.Checks(focus).Engines);

    }

    [Fact]
    public void TheShipRollsOntoItsSideAMinuteAfterStaging() {

        var simulation = MissionTests.Launch();
        var system = TestData.EarthMoon();

        (double Up, double Right) Belly() {

            var ship = simulation.Vessels.First(v => !v.IsDebris && v.HighestStage == 1);
            var up = double3.Normalize(ship.CenterOfMass - system.StateAt(ship.Environment.Body, simulation.Time).Position);
            var belly = ship.Rotation * double3.UnitX;

            return (double3.Dot(belly, up), double3.Dot(belly, double3.Normalize(double3.Cross(ship.Rotation * double3.UnitY, up))));

        }

        MissionTests.Fly(simulation, 195, () => false);
        Assert.True(Belly().Up > 0.85, $"Belly up {Belly().Up:F2}.");

        // Clockwise as seen from behind.
        MissionTests.Fly(simulation, 290, () => false);
        Assert.True(Belly().Right > 0.99, $"Belly right {Belly().Right:F2}.");

    }

    // A few burns run rich in fuel, the same ones for the same luck.
    [Fact]
    public void AFewBurnsRunRich() {

        var vessel = MissionTests.Launch().Focus!;
        var burns = 0;
        var rich = 0;

        for (var seed = 1UL; seed <= 400; seed++) {

            var failures = new EngineFailures(seed * 7919) { Rate = FailureRate.Off };
            var again = new EngineFailures(seed * 7919) { Rate = FailureRate.Off };
            var first = Burn(failures);

            Assert.Equal(first, Burn(again));

            burns += first.Length;
            rich += first.Count(r => r > 0);

            Assert.All(first, r => Assert.InRange(r, 0, 1));

        }

        Assert.InRange((double)rich / burns, 0.015, 0.035);

        double[] Burn(EngineFailures failures) {

            for (var e = 0; e < vessel.Engines.Length; e++) {

                vessel.Engines[e] = new EngineState { Level = 1 };

            }

            failures.Update(vessel, 0.01);

            return [.. vessel.Engines.Select(e => e.Rich)];

        }

    }

}
