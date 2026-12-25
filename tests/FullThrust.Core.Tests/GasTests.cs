using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public sealed class GasTests {

    private const double Step = 0.02;

    // The stack, or the ship alone with its main tanks empty, drifting well clear of the air with its tanks at full pressure.
    private static (FlightSimulation Simulation, Vessel Vessel) Drifting(bool alone) {

        var system = TestData.EarthMoon();
        var earth = system.Find("Earth")!;
        var simulation = new FlightSimulation(system, new FreeRigidBodyWorld());
        var vehicle = MissionTests.Vehicle();
        var vessel = simulation.Spawn(vehicle, earth.Index, double3.UnitX * (earth.Radius + 20), SpaceMath.FromTo(double3.UnitY, double3.UnitX), 0);

        simulation.Release(vessel);
        simulation.Step(Step, Step);

        if (alone) {

            simulation.Separate(vessel, 0);

            for (var t = 0; t < vessel.Tanks.Length; t++) {

                vessel.Tanks[t] = vehicle.Tanks[t].Reserve ? vehicle.Tanks[t].Capacity : 0;

            }

        }

        vessel.Position += double3.Normalize(vessel.Position - system.StateAt(earth.Index, 0).Position) * 400_000;
        vessel.AngularVelocity = double3.Zero;
        vessel.SasTarget = vessel.Rotation;
        vessel.Adrift = false;
        vessel.Controls.Sas = true;
        vessel.Controls.Rcs = true;
        vessel.StateDirty = true;
        simulation.Focus = vessel;
        GasSystem.Fill(vessel);
        simulation.Step(Step, simulation.Time + Step);

        return (simulation, vessel);

    }

    private static void Fly(FlightSimulation simulation, double seconds, Action? each = null) {

        for (var end = simulation.Time + seconds; simulation.Time < end;) {

            simulation.Step(Step, simulation.Time + Step);
            each?.Invoke();

        }

    }

    private static double Off(Vessel vessel) => 2 * Math.Acos(Math.Min(Math.Abs(doubleQuat.Dot(vessel.Rotation, vessel.SasTarget)), 1)) * 180 / Math.PI;

    private static bool Fires(Vessel vessel, int port) => vessel.Vehicle.Ports[port].Kind == PortKind.Steer && vessel.Valves[port].Level > 0;

    [Fact]
    public void ThrustersTurnAShipAndThenRest() {

        var (simulation, ship) = Drifting(true);
        var before = ship.Gas.Sum(g => g.Mass);

        ship.SasTarget = doubleQuat.Normalize(ship.Rotation * doubleQuat.CreateFromAxisAngle(double3.Normalize(new double3(1, 0.3, 0.5)), 0.7));
        Fly(simulation, 40);

        Assert.InRange(Off(ship), 0, 2);

        var open = 0;

        Fly(simulation, 30, () => open += Enumerable.Range(0, ship.Valves.Length).Any(p => Fires(ship, p)) ? 1 : 0);

        Assert.InRange(open * Step, 0, 3);
        Assert.InRange(Off(ship), 0, 2);
        Assert.InRange(ship.Gas.Sum(g => g.Mass), before * 0.8, before - 1);

    }

    [Fact]
    public void WastefulFlyingRunsTheThrustersDown() {

        var (simulation, ship) = Drifting(true);
        var fresh = Thrusters.Authority(ship);
        var seconds = 0.0;

        Fly(simulation, 900, () => ship.Controls.Input = new double3((seconds += Step) % 8 < 4 ? 1 : -1, seconds % 14 < 7 ? 1 : -1, 0));

        var spent = Thrusters.Authority(ship);

        Assert.True(spent.X < fresh.X * 0.3 && spent.Y < fresh.Y * 0.3, $"{spent} left of {fresh}");

    }

    [Fact]
    public void OnlyTheLowestStageSteersAndNeverOnThePad() {

        var (simulation, stack) = Drifting(false);
        var fired = new HashSet<int>();

        stack.SasTarget = doubleQuat.Normalize(stack.Rotation * doubleQuat.CreateFromAxisAngle(double3.UnitX, 0.4));
        Fly(simulation, 20, () => fired.UnionWith(Enumerable.Range(0, stack.Valves.Length).Where(p => Fires(stack, p)).Select(p => stack.Vehicle.Ports[p].Stage)));

        Assert.Equal([0], fired);

        var ground = new FlightSimulation(TestData.EarthMoon(), new FreeRigidBodyWorld());
        var pad = ground.Pads[0];
        var held = ground.Spawn(MissionTests.Vehicle(), pad.Body, pad.Mount, pad.Frame, 0);

        held.Controls.Rcs = true;
        held.Controls.Sas = true;
        held.Controls.Input = double3.UnitX;
        Fly(ground, 5, () => Assert.DoesNotContain(true, Enumerable.Range(0, held.Valves.Length).Select(p => Fires(held, p))));

    }

    [Fact]
    public void AFewSecondsOfThrustSettleThePropellant() {

        var (simulation, ship) = Drifting(true);
        var pushed = 0.0;
        var strongest = 0.0;

        simulation.SetLit(ship, 1, true);
        Assert.Equal(Thrusters.SettleSeconds, ship.Settle);

        Fly(simulation, 12, () => {

            pushed += ship.RcsForce.Y > 5_000 ? Step : 0;
            strongest = Math.Max(strongest, ship.RcsForce.Y / ship.Mass.Mass);

        });

        Assert.InRange(pushed, 3, 5);
        Assert.InRange(strongest, 0.05, 0.5);
        Assert.InRange(Off(ship), 0, 3);

    }

    [Fact]
    public void ARelightInFreeFallWaitsOnceForThePropellant() {

        var (simulation, ship) = Drifting(true);
        var lit = double.NaN;
        var asked = simulation.Time;

        ship.AskEngines(1, 1);
        ship.Controls.Throttle = 0.4;
        simulation.SetLit(ship, 1, true);

        Fly(simulation, 8, () => lit = double.IsNaN(lit) && ship.EnginesRunning(1) > 0 ? simulation.Time - asked : lit);

        Assert.InRange(lit, Thrusters.SettleSeconds, Thrusters.SettleSeconds + 2);

        ship.Controls.Throttle = 0;
        Fly(simulation, 3);
        simulation.SetLit(ship, 1, true);

        Assert.Equal(0, ship.Settle);

        // A stage shut down is relit like the first time.
        simulation.SetLit(ship, 1, false);
        simulation.SetLit(ship, 1, true);

        Assert.Equal(Thrusters.SettleSeconds, ship.Settle);

        ship.Controls.Rcs = false;
        Fly(simulation, Thrusters.SettleSeconds + 1);

        Assert.Equal(0, ship.Settle);

    }

    [Fact]
    public void VentsPushAndTurnNothing() {

        var vehicle = MissionTests.Vehicle();

        foreach (var group in vehicle.Ports.Where(p => p.Kind != PortKind.Steer && !vehicle.Tanks[p.Tank].Reserve).GroupBy(p => (p.Kind, p.Tank))) {

            var force = double3.Zero;
            var torque = double3.Zero;

            foreach (var port in group) {

                force += port.Direction * port.Area;
                torque += double3.Cross(port.Position - new double3(0, port.Position.Y, 0), port.Direction) * port.Area;

            }

            Assert.InRange(force.Length() / group.Sum(p => p.Area), 0, 0.03);
            Assert.InRange(torque.Length() / group.Sum(p => p.Area), 0, 0.15);

        }

        var (simulation, ship) = Drifting(true);

        ship.Tanks[ship.Vehicle.Stages[1].Tanks[0]] = 40_000;
        ship.Controls.Rcs = false;
        simulation.ToggleVent(ship);
        Fly(simulation, 30);

        Assert.InRange(ship.AngularVelocity.Length(), 0, 1e-6);

    }

    [Fact]
    public void GasStaysWithItsStageThroughSeparationCopiesAndWarp() {

        var (simulation, stack) = Drifting(false);
        var vehicle = stack.Vehicle;
        var before = stack.Gas.Select(g => g.Mass).ToArray();
        var booster = simulation.Separate(stack, 0)!;

        for (var t = 0; t < vehicle.Tanks.Length; t++) {

            var (owner, other) = vehicle.Tanks[t].Stage == 0 ? (booster, stack) : (stack, booster);

            Assert.Equal(before[t], owner.Gas[t].Mass, before[t] * 0.02);
            Assert.Equal(0, other.Gas[t].Mass, 3);

        }

        var copy = stack.Copy();

        copy.Gas[2].Mass = 0;
        Assert.True(stack.Gas[2].Mass > 0);

        for (var i = 0; i < 400; i++) {

            GasSystem.Update(stack, 30);

        }

        foreach (var t in vehicle.Stages[1].Tanks) {

            Assert.InRange(stack.Gas[t].Pressure / GasSystem.SetPressure(stack, 1), 0.8, 1.05);

        }

    }

}
