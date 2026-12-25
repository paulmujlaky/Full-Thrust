using Brutal.Numerics;
using FullThrust.Core.Atmosphere;
using FullThrust.Core.Flight;
using FullThrust.Core.Physics;

namespace FullThrust.Core.Tests;

public class HeatingTests {

    private const int Ship = 1;

    // The ship alone at the worst of its entry, 62 km up at 5.7 km/s, with the air coming from `flow` in its own frame.
    private static Vessel Entering(double3 flow) {

        var simulation = new FlightSimulation(TestData.EarthMoon(), new FreeRigidBodyWorld());
        var pad = simulation.Pads[0];
        var vessel = simulation.Spawn(MissionTests.Vehicle(), pad.Body, pad.Mount, pad.Frame, 0);

        vessel.Stages[0] = false;
        vessel.UpdatePoses(0);

        for (var p = 0; p < vessel.Parts.Length; p++) {

            vessel.Parts[p] = vessel.Vehicle.Parts[p].Stage == Ship;

        }

        Blow(vessel, flow, 5700, 2.1e-4);

        return vessel;

    }

    private static void Blow(Vessel vessel, double3 flow, double speed, double density) {

        vessel.Environment = vessel.Environment with {

            Air = new AtmosphereSample(15, density, 240, 310),
            AirVelocity = vessel.Rotation * double3.Normalize(flow) * speed,
            AirSpeed = speed,

        };

    }

    // Nose up at 65 degrees to the flow, turned about its axis by `roll` from belly first.
    private static double3 Flow(double roll) {

        var side = Math.Sin(65 * Math.PI / 180);

        return new double3(side * Math.Cos(roll), Math.Cos(65 * Math.PI / 180), -side * Math.Sin(roll));

    }

    [Fact]
    public void WallsWarmAlikeInShortAndLongSteps() {

        var fine = Entering(Flow(0));
        var coarse = Entering(Flow(0));
        var whole = Entering(Flow(0));

        for (var i = 0; i < 30_000; i++) {

            Heating.Update(fine, 0.02);

        }

        for (var i = 0; i < 60; i++) {

            Heating.Update(coarse, 10);

        }

        Heating.Update(whole, 1e6);

        Assert.InRange(coarse.StageHeat[Ship].Tiles / fine.StageHeat[Ship].Tiles, 0.98, 1.02);
        Assert.InRange(coarse.StageHeat[Ship].Lee / fine.StageHeat[Ship].Lee, 0.95, 1.05);
        Assert.InRange(whole.StageHeat[Ship].Tiles / fine.StageHeat[Ship].Tiles, 0.98, 1.02);

    }

    [Fact]
    public void BellyFirstTheShieldHoldsForAsLongAsItLikes() {

        var ship = Entering(Flow(0));

        for (var i = 0; i < 1500; i++) {

            Heating.Update(ship, 1);

        }

        var heat = ship.StageHeat[Ship];
        var limits = ship.Vehicle.Stages[Ship].Data.Thermal;

        Assert.InRange(heat.Tiles, 1300, limits.Tiles.Limit * 0.9);
        Assert.InRange(heat.Skin, 500, limits.Skin.Limit * 0.8);
        Assert.Equal(0, heat.Damage);
        Assert.Null(Heating.Failure(ship));

        foreach (var p in ship.Vehicle.Stages[Ship].Parts) {

            Assert.Equal(0, ship.PartHeat[p].Burn);
            Assert.InRange(ship.PartHeat[p].Hinge, 400, limits.For(ship.Vehicle.Parts[p].Data.Id)!.Hinge!.Limit * 0.9);

        }

    }

    // The wrong way up it goes by stages: hinges burn, their flaps lose their hold, and only then does the hull give.
    [Fact]
    public void BackFirstFlapsGoBeforeTheHull() {

        var ship = Entering(Flow(Math.PI));
        var flaps = ship.Vehicle.Stages[Ship].Parts;
        var seconds = 0;
        var firstBurn = 0;
        var halfway = false;

        while (Heating.Failure(ship) is null && seconds < 600) {

            Heating.Update(ship, 1);
            seconds++;

            var burn = flaps.Max(p => ship.PartHeat[p].Burn);

            firstBurn = firstBurn == 0 && burn > 0 ? seconds : firstBurn;
            halfway |= burn is > 0.3 and < 0.7;

        }

        Assert.InRange(firstBurn, 15, 120);
        Assert.True(halfway, "A hinge should burn through gradually.");
        Assert.InRange(seconds, firstBurn + 10, 300);
        Assert.Equal("burned through at a flap and broke up", Heating.Failure(ship));

        Assert.True(Push(ship) < Push(Entering(Flow(Math.PI))) * 0.95, "Burned flaps should catch less air.");

    }

    // Newtons on the ship with its flaps out.
    private static double Push(Vessel ship) {

        ship.GroupFraction[ship.Vehicle.GroupIndex("flaps")] = 1;

        return FlightDynamics.AirForce(ship, new double3(-5000, 2000, 0), 2.1e-4, 18).Length();

    }

    [Fact]
    public void MarksAndDamageGoWithACopyButAreItsOwn() {

        var ship = Entering(Flow(0));

        Heating.Update(ship, 100);

        var kept = ship.Copy();
        var peak = kept.StageHeat[Ship].SkinPeak;

        Heating.Update(ship, 500);

        Assert.True(peak > Heating.Ambient);
        Assert.Equal(peak, kept.StageHeat[Ship].SkinPeak);
        Assert.True(ship.StageHeat[Ship].SkinPeak > peak);
        Assert.True(ship.StageHeat[Ship].Load > kept.StageHeat[Ship].Load);

    }

    [Fact]
    public void LooseFlapsBurnUp() {

        var ship = Entering(Flow(0));

        ship.Stages[Ship] = false;
        Blow(ship, Flow(0), 7400, 6e-4);

        for (var i = 0; i < 300 && Heating.Failure(ship) is null; i++) {

            Heating.Update(ship, 1);

        }

        Assert.True(ship.IsDebris);
        Assert.Equal("burned up", Heating.Failure(ship));

    }

}
