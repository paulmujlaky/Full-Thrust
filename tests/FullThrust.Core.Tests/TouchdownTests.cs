using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Physics.Jolt;

namespace FullThrust.Core.Tests;

public class TouchdownTests {

    private const double Step = 0.02;

    // Legs keep a booster off nothing: what it comes down on ends its flight, with no pad or ship under it.
    [Theory]
    [InlineData(-70, VesselFate.Splashed)]
    [InlineData(-81.5, VesselFate.Landed)]
    public void SetDownOnItsLegsItsFlightIsOver(double longitude, VesselFate fate) {

        using var bodies = new JoltRigidBodyWorld();

        var system = TestData.EarthMoon();
        var earth = system.Find("Earth")!;
        var simulation = new FlightSimulation(system, bodies);
        var up = double3.Normalize(CelestialSystem.BodyFixedPoint(earth, 28.6 * Math.PI / 180, longitude * Math.PI / 180, 0));
        var vessel = simulation.Spawn(TestData.Vehicle("falcon-9"), earth.Index, up * (earth.Radius + 100), SpaceMath.FromTo(double3.UnitY, up), 0);

        for (var s = 1; s < vessel.Stages.Length; s++) {

            vessel.Stages[s] = false;

        }

        for (var p = 0; p < vessel.Parts.Length; p++) {

            vessel.Parts[p] = vessel.Vehicle.Parts[p].Stage == 0;

        }

        var legs = vessel.Vehicle.GroupIndex("legs");

        (vessel.GroupTarget[legs], vessel.GroupFraction[legs]) = (1, 1);
        vessel.UpdatePoses(0);
        vessel.AnchorPosition = up * (earth.Radius + earth.GroundHeight(up) + 0.5 - vessel.Sole);

        // Held for a step, which moves it to its new place.
        simulation.Step(Step, Step);
        vessel.Flown = true;
        simulation.Release(vessel);

        for (var time = 2 * Step; time < 5 && vessel.Fate == VesselFate.Flying; time += Step) {

            simulation.Step(Step, time);

        }

        Assert.Equal(4, vessel.FeetDown);
        Assert.Equal(fate, vessel.Fate);

    }

}
