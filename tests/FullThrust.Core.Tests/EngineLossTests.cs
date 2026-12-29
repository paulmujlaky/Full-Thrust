using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// What Super Heavy and the ship can lose on the way down and still be caught.
public class EngineLossTests {

    // Kills engines of some groups so many seconds into a landing burn, or drains its tanks, and notes which burn in it and at its end, and how far from the tower that is.
    private static (VesselFate Fate, HashSet<string> Lit, HashSet<string> Last, bool Aborted, double Off) Land(int stage, string[] groups, int dead, double after, double fuel = 1) {

        var simulation = MissionTests.Launch();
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

    [Theory]
    [InlineData(1, 1, VesselFate.Caught)]
    [InlineData(1, 6, VesselFate.Caught)]
    [InlineData(2, 1, VesselFate.Lost)]
    [InlineData(2, 6, VesselFate.Lost)]
    public void TheShipStandsOneDeadEngineInTheFlipAndNoMore(int dead, double after, VesselFate fate) => Assert.Equal(fate, Land(1, ["sea"], dead, after).Fate);

    [Fact]
    public void AMiddleEngineStaysOnForADeadCenterOne() => Assert.Contains(Land(0, ["center"], 1, 0).Last, g => g is "inner" or "staging");

    [Theory]
    [InlineData(0, 13, 8, 1)]
    [InlineData(0, 0, 0, 0.3)]
    [InlineData(1, 2, 3, 1)]
    public void AHopelessCatchEndsBesideTheTower(int stage, int dead, double after, double fuel) {

        var landed = Land(stage, stage == 0 ? ["center", "inner", "staging"] : ["sea"], dead, after, fuel);

        Assert.Equal(VesselFate.Lost, landed.Fate);
        Assert.True(landed.Aborted);
        Assert.InRange(landed.Off, 30, 150);

    }

}
