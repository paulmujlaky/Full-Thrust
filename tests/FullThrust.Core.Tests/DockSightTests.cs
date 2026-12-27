using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Physics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public class DockSightTests {

    // Two halves of one vehicle with a collar each, and `apart` metres between those.
    private static (Vessel Own, Vessel Mate) Pair(double apart) {

        var vehicle = VehicleDefinition.Build(TestData.Vehicle("falcon-9").Data);

        vehicle.Stages[0].Data.Dock = new DockData { Height = 5, YawDeg = 60 };
        vehicle.Stages[1].Data.Dock = new DockData { Height = 3, YawDeg = 60 };

        var own = Vessel(1);
        var mate = Vessel(0);
        var seat = FlightSimulation.Seat(own, mate);

        mate.Position = new double3(7.0e6, 200, -90);
        mate.Rotation = doubleQuat.Normalize(doubleQuat.CreateFromAxisAngle(double3.Normalize(new double3(1, 2, 3)), 0.8));
        mate.Velocity = new double3(10, 7_600, -30);
        own.Rotation = doubleQuat.Normalize(mate.Rotation * seat.Rotation);
        own.Position = mate.Position + mate.Rotation * (seat.Position + new double3(0, apart, 0));
        own.Velocity = mate.Velocity;

        own.AngularVelocity = mate.AngularVelocity = double3.Zero;

        return (own, mate);

        Vessel Vessel(int stage) {

            var simulation = new FlightSimulation(TestData.EarthMoon(), new FreeRigidBodyWorld());
            var vessel = simulation.Spawn(vehicle, 0, new double3(6.4e6, 0, 0), doubleQuat.Identity, 0);

            vessel.Stages[1 - stage] = false;
            vessel.UpdateMass();

            return vessel;

        }

    }

    [Fact]
    public void InLineItReadsNothingButTheWayLeft() {

        var (own, mate) = Pair(10);

        own.Velocity -= mate.Rotation * double3.UnitY * 0.3;

        var sight = DockSight.Between(own, mate);

        Assert.Equal(10, sight.Range, 6);
        Assert.Equal(10, sight.Along, 6);
        Assert.Equal(0.3, sight.Closing, 6);
        Assert.Equal(0.3, sight.Coming, 6);
        Assert.Equal(0, sight.Miss, 6);
        Assert.Equal(0, sight.Slip, 6);
        Assert.Equal(0, sight.Pointing, 5);
        Assert.Equal(0, sight.Roll, 6);
        Assert.True(sight is { Centred: true, Aligned: true, Slow: true, Steady: true });

    }

    [Fact]
    public void AsideTheOtherIsWhereThePilotSeesIt() {

        var (own, mate) = Pair(1);

        // Two to its own left, so the other is to the right, and on the way there.
        own.Position -= own.Rotation * double3.UnitZ * 2;
        own.Velocity += own.Rotation * double3.UnitZ * 0.5;

        var sight = DockSight.Between(own, mate);

        Assert.Equal(2, sight.Offset.X, 6);
        Assert.Equal(0, sight.Offset.Y, 6);
        Assert.Equal(-0.5, sight.Drift.X, 6);
        Assert.Equal(2, sight.Miss, 6);
        Assert.False(sight.Centred);
        Assert.False(sight.Steady);

        own.Position += own.Rotation * (double3.UnitZ * 2 + double3.UnitX * 1.5);

        // The belly is down, so gone that way the other is up.
        Assert.Equal(1.5, DockSight.Between(own, mate).Offset.Y, 6);

    }

    [Fact]
    public void TurnedAwayItLeansAndRollsTheOtherWay() {

        var (own, mate) = Pair(5);
        var square = own.Rotation;

        // The nose to the right, about X.
        own.Rotation = doubleQuat.Normalize(square * doubleQuat.CreateFromAxisAngle(double3.UnitX, 0.2));

        var sight = DockSight.Between(own, mate);

        Assert.Equal(-0.2, sight.Lean.X, 6);
        Assert.Equal(0, sight.Lean.Y, 6);
        Assert.Equal(0.2, sight.Pointing, 6);
        Assert.False(sight.Aligned);

        own.Rotation = doubleQuat.Normalize(square * doubleQuat.CreateFromAxisAngle(double3.UnitY, 0.05));
        sight = DockSight.Between(own, mate);

        Assert.Equal(0.05, Math.Abs(sight.Roll), 6);
        Assert.Equal(0, sight.Pointing, 5);
        Assert.True(sight.Aligned);

        // From belly down, a turn about the nose from X to -Z swings the belly to the left: clockwise, and the other against it.
        Assert.True(sight.Roll < 0);

    }

    // From where the plan has turned round and is on its way in, with the pilot's hand on the thrusters.
    [Theory]
    [InlineData(1, true)]
    [InlineData(20, false)]
    public void FlownByHandItDocksUnlessItComesTooFast(double rush, bool docks) {

        using var bodies = new FreeRigidBodyWorld();
        var simulation = new FlightSimulation(TestData.EarthMoon(), bodies) { Autopilot = true };
        var vessel = InOrbit(simulation);

        for (var i = 0; i < 60_000 && (vessel.Phase?.Program != "dock" || vessel.Guide.Part < 2 || Sight().Along > 6); i++) {

            simulation.Step(0.04, simulation.Time + 0.04);

        }

        var before = Sight();

        Assert.InRange(before.Along, 3, 6);

        simulation.Engage(vessel, false);

        // One tap closer after the other, or a push that is far too much.
        vessel.Velocity += vessel.Rotation * double3.UnitY * ((rush - 1) * 0.1);
        vessel.StateDirty = true;

        for (var i = 0; i < 1_500 && simulation.Guest(vessel) is null && Sight().Along > -1; i++) {

            var sight = Sight();

            vessel.Controls.Translate = new double3(-Math.Clamp(sight.Offset.Y * 4 + sight.Drift.Y * 12, -1, 1), rush > 1 ? 0 : Math.Clamp((0.3 - sight.Coming) * 10, -1, 1), Math.Clamp(sight.Offset.X * 4 + sight.Drift.X * 12, -1, 1));
            simulation.Step(0.04, simulation.Time + 0.04);

        }

        Assert.Equal(docks, simulation.Guest(vessel) is not null);
        Assert.Equal(docks, vessel.Phase!.Id == "service-module-extraction");

        DockSight Sight() => DockSight.Of(vessel, simulation.Vessels) ?? default;

    }

    // Apollo on its last stage, which is about to let go of it.
    private static Vessel InOrbit(FlightSimulation simulation) {

        var vehicle = TestData.Vehicle("saturn-v", "apollo-11");
        var system = TestData.EarthMoon();
        var radius = system.Root.Radius + 400_000;
        var vessel = simulation.Spawn(vehicle, 0, new double3(system.Root.Radius, 0, 0), doubleQuat.Identity, 0);

        simulation.Focus = vessel;
        simulation.Release(vessel);
        vessel.Flown = true;
        (vessel.Stages[0], vessel.Stages[1]) = (false, false);

        for (var p = 0; p < vessel.Parts.Length; p++) {

            vessel.Parts[p] &= vehicle.Parts[p].Stage >= 2 && vehicle.Parts[p].Data.Jettison != "escape";

        }

        vessel.UpdateMass();
        vessel.Rotation = GuideMath.Attitude(double3.UnitY, double3.UnitX);
        vessel.Position = new double3(radius, 0, 0) - vessel.Rotation * vessel.Mass.CenterOfMass;
        vessel.Velocity = double3.UnitY * Math.Sqrt(system.Root.GravitationalParameter / radius);
        vessel.AngularVelocity = double3.Zero;
        vessel.SasTarget = vessel.Rotation;
        vessel.Guide = new GuideState { Phase = vehicle.PhaseIndex("s-ivb-release"), Engaged = true };

        return vessel;

    }

}
