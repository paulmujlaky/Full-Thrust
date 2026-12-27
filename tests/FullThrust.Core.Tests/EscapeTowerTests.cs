using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Physics;
using FullThrust.Core.Vehicles;
using Xunit;

namespace FullThrust.Core.Tests;

public class EscapeTowerTests {

    // Neither tower is thrown off: its own motor pulls it away over a second or more, clear of the crew before it turns aside.
    [Theory]
    [InlineData("sls", "artemis-2", 1.5, 30, 7)]
    [InlineData("saturn-v", "apollo-parking", 1.0, 34, 9)]
    public void LeavesOnItsOwnMotor(string id, string mission, double seconds, double ahead, double aside) {

        var system = TestData.EarthMoon();
        var earth = system.Root;
        var simulation = new FlightSimulation(system, new FreeRigidBodyWorld());
        var vehicle = VehicleDefinition.Build(VehicleCompiler.Compile(TestData.Catalog.Vehicle(id)!, TestData.Catalog.Mission(mission)!, TestData.Library).Data);
        var pad = simulation.Pads[0];
        var stack = simulation.Spawn(vehicle, pad.Body, pad.Mount, pad.Frame, 0);

        stack.Flown = true;
        stack.Situation = VesselSituation.Flying;
        stack.Position = system.StateAt(earth.Index, 0).Position + new double3(earth.Radius + 400_000, 0, 0);
        stack.Velocity = system.StateAt(earth.Index, 0).Velocity;
        stack.AngularVelocity = double3.Zero;

        simulation.Jettison(stack, "escape");

        var tower = simulation.Vessels.Single(v => v != stack);
        var began = tower.Velocity - stack.Velocity;
        var start = tower.CenterOfMass - stack.CenterOfMass;

        Assert.InRange(began.Length(), 0, 0.01);

        for (var t = 0.0; t < tower.Motor!.Ends + 0.1; t += 0.02) {

            simulation.Step(0.02, simulation.Time + 0.02);

            var way = doubleQuat.Conjugate(stack.Rotation) * (tower.CenterOfMass - stack.CenterOfMass - start);

            if (way.Y is > 0 and < 5) {

                Assert.InRange(Math.Abs(way.X), 0, 0.6);

            }

        }

        var speed = doubleQuat.Conjugate(stack.Rotation) * (tower.Velocity - stack.Velocity);

        Assert.Equal(seconds, tower.Motor.Seconds);
        Assert.InRange(speed.Y, ahead * 0.95, ahead * 1.05);
        Assert.InRange(speed.X, aside * 0.9, aside * 1.1);
        Assert.Equal(0, tower.Motor.Level(tower.MotorClock));

    }

}
