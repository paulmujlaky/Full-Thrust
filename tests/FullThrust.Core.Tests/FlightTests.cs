using Brutal.Numerics;
using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Physics;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public class FlightTests {

    private const double Step = 0.02;

    // Every engine leaves its nozzle at a believable pressure: near an atmosphere for sea-level bells, or less where the lip holds the flow, and little for vacuum ones.
    [Theory]
    [MemberData(nameof(TestData.Vehicles), MemberType = typeof(TestData))]
    public void EnginesHaveValidNozzleFlow(string id) {

        var vehicle = TestData.Vehicle(id);
        var exhausts = ExhaustEffectCatalog.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "effects", "exhaust.json"));

        foreach (var slot in vehicle.Engines) {

            var engine = slot.Engine;

            Assert.NotNull(exhausts.Find(engine.Data.Exhaust));

            if (engine.Data.ThrustSeaLevel > 0) {

                Assert.InRange(engine.ExitPressure, engine.Data.Lip > 1 ? 15e3 : 40e3, 130e3);
                Assert.True(engine.SeparationPressure > EngineDefinition.SeaLevelPressure);

            } else {

                Assert.InRange(engine.ExitPressure, 500, 30e3);

            }

            Assert.InRange(engine.ExitMach, 2.5, 6.5);

        }

    }

    private static (FlightSimulation Simulation, Vessel Vessel, Bodies.CelestialSystem System) OnPad(VehicleDefinition vehicle) {

        var system = TestData.EarthMoon();
        var earth = system.Find("Earth")!;
        var simulation = new FlightSimulation(system, new FreeRigidBodyWorld());
        var up = Bodies.CelestialSystem.BodyFixedPoint(earth, 28.6 * Math.PI / 180, -80.6 * Math.PI / 180, 0) / earth.Radius;
        var vessel = simulation.Spawn(vehicle, earth.Index, up * (earth.Radius + 20), SpaceMath.FromTo(double3.UnitY, up), 0);

        return (simulation, vessel, system);

    }

    [Theory]
    [MemberData(nameof(TestData.Vehicles), MemberType = typeof(TestData))]
    public void VehicleLoadsAndLiftsItself(string id) {

        var vehicle = TestData.Vehicle(id);

        Assert.NotEmpty(vehicle.Stages);
        Assert.NotEmpty(vehicle.Data.Phases);

        var thrust = vehicle.Stages.Where(s => s.Base == 0).SelectMany(s => s.Engines).Sum(e => vehicle.Engines[e].Engine.ThrustAt(EngineDefinition.SeaLevelPressure));
        var ratio = thrust / (vehicle.LiftoffMass * EngineDefinition.StandardGravity);

        Assert.InRange(ratio, 1.1, 1.7);

        var design = TestData.Catalog.Vehicle(id)!;

        foreach (var stage in vehicle.Stages) {

            // Bottles spread over the bays of a craft count as one wide tank, with room between them.
            var craft = design.Stages.Find(s => s.Id == stage.Data.Id) is { } made && TestData.Library.Kit(made.Kit).Role == "craft";

            // The propellant has to fit the tank it is said to be in, along with any that shares it.
            foreach (var space in stage.Tanks.Select(t => vehicle.Tanks[t]).GroupBy(t => (t.Bottom, t.Top, t.Radius))) {

                var volume = Math.PI * space.Key.Radius * space.Key.Radius * (space.Key.Top - space.Key.Bottom);
                var filled = space.Sum(t => t.Capacity / vehicle.Data.Propellants.First(p => p.Name == t.Propellant).Density);

                Assert.InRange(filled / volume, craft ? 0.2 : 0.5, 1.02);

            }

        }

    }

    [Theory]
    [MemberData(nameof(TestData.Orbital), MemberType = typeof(TestData))]
    public void FliesItsSequenceToStaging(string id) {

        var (simulation, vessel, system) = OnPad(TestData.Vehicle(id));
        var earth = system.Find("Earth")!;
        var time = 0.0;

        void Run(double seconds) {

            for (var end = time + seconds; time < end;) {

                time += Step;
                simulation.Step(Step, time);

            }

        }

        vessel.Controls.Throttle = 1;

        // The first step only works the pad.
        Assert.True(simulation.Stage(vessel));
        Run(4);

        Assert.Equal(0, vessel.Thrust);

        Run(Light(simulation, vessel).Start);

        // Solid motors only light as it is let go.
        var solid = Array.Find(vessel.Vehicle.Engines, e => e.Engine.Solid);

        Assert.Equal(VesselSituation.Held, vessel.Situation);
        Assert.True(vessel.Thrust > (solid is not null ? 0 : vessel.Mass.Mass * 9.81), "Engines should be at full thrust on the clamps.");

        Assert.True(simulation.Stage(vessel));
        Run(60);

        // Attitude hold keeps an aerodynamically unstable stack pointing up through the densest air.
        var up = double3.Normalize(vessel.CenterOfMass - system.StateAt(earth.Index, time).Position);

        Assert.True(double3.Dot(vessel.Rotation * double3.UnitY, up) > 0.98, "The vessel tumbled.");
        Assert.InRange(vessel.Environment.Altitude, 4_000, 20_000);
        Assert.InRange(vessel.Environment.AirSpeed, 200, 600);

        // Burn the first stage out, then stage.
        var first = solid?.Stage ?? vessel.LowestStage;

        while (vessel.EnginesRunning(first) > 0 && time < 400) {

            Run(1);

        }

        Assert.InRange(time, 120, 260);
        Assert.InRange(vessel.Environment.AirSpeed, solid is null ? 1_500 : 1_000, 4_500);
        Assert.True(vessel.Propellant(first) < 0.02 * vessel.Vehicle.Stages[first].Tanks.Sum(t => vessel.Vehicle.Tanks[t].Capacity));

        var count = simulation.Vessels.Count;

        // Side boosters go first where there are any.
        for (var step = 0; step < 3 && vessel.Stages[first]; step++) {

            Assert.True(simulation.Stage(vessel));
            Run(6);

        }

        Assert.True(simulation.Vessels.Count > count);
        Assert.False(vessel.Stages[first]);

        var booster = simulation.Vessels.First(v => v.Stages[first]);

        Assert.True((booster.CenterOfMass - vessel.CenterOfMass).Length() > 1);

    }

    // Steps of fast time that each go far round still leave a whole orbit to draw, and stages that part both have it.
    [Fact]
    public void TheWayFlownIsKeptOnRails() {

        var (simulation, vessel, system) = OnPad(TestData.Vehicle("falcon-9"));
        var earth = system.Find("Earth")!;
        var up = double3.Normalize(vessel.Position);
        var radius = earth.Radius + 300_000;
        var period = Math.Tau * Math.Sqrt(radius * radius * radius / earth.GravitationalParameter);

        simulation.Release(vessel);
        simulation.Step(Step, Step);

        var frame = system.StateAt(earth.Index, Step);

        vessel.Position = frame.Position + up * radius;
        vessel.Velocity = frame.Velocity + double3.Normalize(double3.Cross(double3.UnitY, up)) * Math.Sqrt(earth.GravitationalParameter / radius);
        vessel.StateDirty = true;
        Fly(simulation, Step);

        for (var i = 0; i < 20; i++) {

            simulation.Coast(simulation.Time + 900);

        }

        var points = 0;

        for (var point = vessel.Trail!; point.Before is { } before && before.Time > simulation.Time - period; point = before) {

            Assert.InRange(point.Position.Length() - earth.Radius, 295_000, 305_000);
            Assert.InRange((point.Position - before.Position).Length(), 1, radius * 0.05);
            points++;

        }

        Assert.InRange(points, 200, 1000);
        Assert.InRange((vessel.Trail!.Position - system.WorldToBodyFixed(earth.Index, vessel.CenterOfMass, simulation.Time)).Length(), 0, 100_000);

        var lower = simulation.Separate(vessel, 0)!;

        Assert.Same(vessel.Trail, lower.Trail);

    }

    // Watched from a booster long gone, the vehicle it left has no rigid body of its own.
    [Fact]
    public void StagesPartFarFromTheOneInFocus() {

        var (simulation, vessel, _) = OnPad(TestData.Vehicle("falcon-heavy"));
        var core = vessel.Vehicle.StageIndex("booster");

        simulation.Release(vessel);
        simulation.Step(Step, Step);

        var side = simulation.Separate(vessel, vessel.Vehicle.StageIndex("side-1"))!;

        simulation.Focus = side;
        vessel.Position += double3.UnitY * 10_000;
        vessel.StateDirty = true;
        Fly(simulation, Step * 2);

        Assert.True(vessel.Body < 0);

        var place = vessel.CenterOfMass;
        var speed = vessel.Velocity;
        var lower = simulation.Separate(vessel, core)!;

        foreach (var half in (Vessel[])[vessel, lower]) {

            Assert.InRange((half.CenterOfMass - place).Length(), 0, 100);
            Assert.InRange((half.Velocity - speed).Length(), 0, 20);

        }

        Fly(simulation, 1);

        Assert.Equal(VesselFate.Flying, vessel.Fate);
        Assert.Equal(VesselFate.Flying, lower.Fate);

    }

    [Theory]
    [MemberData(nameof(TestData.Vehicles), MemberType = typeof(TestData))]
    public void StagingWithoutThrottleArmsWithoutRunningEngines(string id) {

        var (simulation, vessel, _) = OnPad(TestData.Vehicle(id));
        var time = 0.0;

        void Run(double seconds) {

            for (var end = time + seconds; time < end;) {

                time += Step;
                simulation.Step(Step, time);

            }

        }

        // Advancing the launch sequence with zero throttle arms the stage without spooling or firing engines.
        vessel.Controls.Throttle = 0;

        // The pad's own steps come first.
        var (start, stop) = Light(simulation, vessel);

        Run(2);

        Assert.Equal(0, vessel.Thrust);
        Assert.All(vessel.Engines, engine => Assert.Equal(0, engine.Level));

        // Raising throttle brings the armed engines up smoothly.
        vessel.Controls.Throttle = 1;
        Run(start);

        Assert.True(vessel.Thrust > 0);
        Assert.Contains(vessel.Engines, engine => engine.Level > 0.9);

        // Cutting throttle back to zero spools engines cleanly down to zero.
        vessel.Controls.Throttle = 0;
        Run(stop);

        Assert.Equal(0, vessel.Thrust);
        Assert.All(vessel.Engines, engine => Assert.Equal(0, engine.Level));

    }

    // Presses every step up to the one that lights the engines. Gives the seconds they take to full thrust, and to nothing.
    private static (double Start, double Stop) Light(FlightSimulation simulation, Vessel vessel) {

        for (var lit = false; !lit;) {

            lit = vessel.Phase!.Steps[vessel.Guide.Step].Actions.Exists(a => a.Do == "ignite");

            Assert.True(simulation.Stage(vessel));

        }

        var cycles = vessel.Vehicle.Engines.Where(e => vessel.StageLit[e.Stage]).Select(e => e.Engine.Data.Cycle).ToList();

        return (Math.Max(4, cycles.Max(c => c.FullAt + c.Scatter)), Math.Max(2, cycles.Max(c => c.TailOff + c.Scatter)));

    }

    // The ship alone, tanks down to its landing reserve, falling belly first at `angle` between nose and flight path.
    private static (FlightSimulation Simulation, Vessel Ship, double3 Up) Falling(double angle) {

        var vehicle = TestData.Vehicle("starship-v3");
        var (simulation, vessel, system) = OnPad(vehicle);

        simulation.Release(vessel);
        simulation.Step(Step, Step);
        simulation.Separate(vessel, 0);

        for (var t = 0; t < vessel.Tanks.Length; t++) {

            vessel.Tanks[t] = vehicle.Tanks[t].Reserve ? vehicle.Tanks[t].Capacity : 0;

        }

        var earth = system.StateAt(system.Find("Earth")!.Index, 0);
        var up = double3.Normalize(vessel.Position - earth.Position);

        vessel.Rotation = doubleQuat.Normalize(SpaceMath.FromTo(double3.UnitX, -up) * doubleQuat.CreateFromAxisAngle(double3.UnitZ, angle - Math.PI / 2));
        vessel.Position += up * 15_000;
        vessel.Velocity -= up * 150;
        vessel.AngularVelocity = double3.Zero;
        vessel.SasTarget = vessel.Rotation;
        vessel.StateDirty = true;
        simulation.Focus = vessel;

        return (simulation, vessel, up);

    }

    private static double FlowAngle(Vessel vessel) => Math.Acos(Math.Clamp(double3.Dot(vessel.Rotation * double3.UnitY, vessel.Heading), -1, 1)) * 180 / Math.PI;

    private static void Fly(FlightSimulation simulation, double seconds) {

        for (var end = simulation.Time + seconds; simulation.Time < end;) {

            simulation.Step(Step, simulation.Time + Step);

        }

    }

    [Fact]
    public void ShipFallsBellyFirstUnaided() {

        var (simulation, ship, _) = Falling(80 * Math.PI / 180);

        ship.Controls.Sas = false;
        ship.Controls.Rcs = false;

        for (var i = 0; i < 60; i++) {

            Fly(simulation, 1);
            Assert.InRange(FlowAngle(ship), 45, 125);

        }

        Assert.InRange(ship.Environment.AirSpeed, 60, 130);

    }

    // Propellant left in the main tanks pulls the tail down into the flow; venting it leaves only the reserves in the nose.
    [Fact]
    public void VentingKeepsTheEntryBellyFirst() {

        var (simulation, ship, up) = Falling(65 * Math.PI / 180);
        var tanks = ship.Vehicle.Tanks;

        for (var t = 0; t < tanks.Length; t++) {

            ship.Tanks[t] = tanks[t].Stage == ship.LowestStage ? tanks[t].Capacity * (tanks[t].Reserve ? 1 : 0.2) : 0;

        }

        ship.Position += up * 105_000;
        ship.StateDirty = true;
        simulation.ToggleVent(ship);

        while (ship.Environment.DynamicPressure < 5000) {

            Fly(simulation, 1);

        }

        Assert.False(ship.Venting);
        Assert.InRange(FlowAngle(ship), 45, 90);

        for (var t = 0; t < tanks.Length; t++) {

            Assert.Equal(tanks[t].Reserve ? tanks[t].Capacity : 0, ship.Tanks[t], 3);

        }

    }

    // Nothing scripted: a plume off to one side of a drifting stage shoves it away and turns it.
    [Fact]
    public void ExhaustPushesAndTurnsWhateverStandsInIt() {

        var (simulation, ship, _) = Falling(90 * Math.PI / 180);
        var (_, target, _) = Falling(90 * Math.PI / 180);

        ship.Tanks[Array.FindIndex(ship.Vehicle.Tanks, t => t.Stage == 1 && t.Propellant == "LOX")] = 100_000;
        ship.Tanks[Array.FindIndex(ship.Vehicle.Tanks, t => t.Stage == 1 && t.Propellant == "CH4")] = 30_000;
        ship.Controls.Throttle = 1;
        simulation.SetLit(ship, 1, true);
        Fly(simulation, Thrusters.SettleSeconds + 4);

        Assert.True(ExhaustColumn.TryFrom(ship, 1, out var column));

        target.Rotation = ship.Rotation;
        target.Position = column.Exit + column.Axis * 60 - target.Rotation * (target.Mass.CenterOfMass + new double3(0, 15, 0)) + ship.Rotation * new double3(0, 0, 2);

        column.Wash(target, target.Stages.Length, [], out var force, out var torque);

        Assert.True(double3.Dot(force, column.Axis) > 0, "The exhaust should push the stage away.");
        Assert.True(force.Length() < column.Thrust, "A stage cannot catch more than all of the exhaust.");
        Assert.True(torque.Length() > 1, "Off-centre gas should turn the stage.");

        // An equal exhaust blowing straight back holds nearly all of it off.
        var shield = new ExhaustColumn(column.Exit + column.Axis * 60, -column.Axis, column.Radius, column.Spread, column.Thrust);

        column.Wash(target, target.Stages.Length, [shield], out var held, out _);

        Assert.True(held.Length() < force.Length() * 0.1, $"Shielded push: {held.Length() / force.Length():P0} of the open one.");

    }

    [Fact]
    public void OpposedExhaustsMeetNearerTheWeakerOne() {

        var strong = new ExhaustColumn(double3.Zero, double3.UnitY, 4, 0.34, 3.2e7);
        var weak = new ExhaustColumn(new double3(0, 300, 0), -double3.UnitY, 4, 0.34, 0.8e7);
        var pressure = strong.Meet(weak, out var point);

        // Balanced where width, which grows with depth, is twice as great from the stronger one.
        var apexes = 300 + 2 * 4 / 0.34;

        Assert.InRange(point.Y, apexes * 2 / 3 - 4 / 0.34 - 8, apexes * 2 / 3 - 4 / 0.34 + 8);
        Assert.InRange(Math.Abs(point.X) + Math.Abs(point.Z), 0, 12);
        Assert.InRange(pressure, 500, 5000);
        Assert.InRange(strong.Share(new double3(0, 100, 0), weak), 0.99, 1);
        Assert.InRange(strong.Share(new double3(0, 285, 0), weak), 0, 0.01);

        // The gas that lost the contest does not turn up again behind the winner.
        Assert.InRange(strong.Share(new double3(0, 400, 0), weak), 0, 0.01);

    }

    [Fact]
    public void ExhaustsBlowingTheSameWayPassEachOther() {

        var first = new ExhaustColumn(double3.Zero, double3.UnitY, 4, 0.34, 3.2e7);
        var second = new ExhaustColumn(new double3(20, 60, 0), double3.UnitY, 4, 0.34, 3.2e7);

        Assert.Equal(0, first.Meet(second, out _));
        Assert.Equal(1, first.Share(new double3(10, 200, 0), second), 6);

    }

    [Fact]
    public void ExhaustsFaceEachOtherOnlyOnceAStageHasTurnedRound() {

        var ship = new ExhaustColumn(new double3(0, 400, 0), -double3.UnitY, 4, 0.34, 1.6e7);

        double Facing(double degrees) => ship.Facing(new ExhaustColumn(double3.Zero, double3.UnitY * Math.Cos(degrees * Math.PI / 180) + double3.UnitX * Math.Sin(degrees * Math.PI / 180), 4, 0.34, 2.6e7));

        Assert.Equal(0, Facing(180));
        Assert.Equal(0, Facing(50));
        Assert.InRange(Facing(30), 0.1, 0.9);
        Assert.Equal(1, Facing(5));

    }

    [Fact]
    public void FrostSinksDownEachStageAndOutlastsTheBoostersFall() {

        var (simulation, stack, _) = OnPad(TestData.Vehicle("starship-v3"));
        var boosterTank = Array.FindIndex(stack.Vehicle.Tanks, t => t.Stage == 0);
        var shipTank = Array.FindIndex(stack.Vehicle.Tanks, t => t.Stage == 1);

        Assert.Equal(1, stack.Frost[shipTank].Amount, 6);

        stack.Controls.Throttle = 1;
        simulation.Stage(stack);
        simulation.Stage(stack);
        Fly(simulation, 4);
        simulation.Stage(stack);
        Fly(simulation, 130);

        Assert.InRange(stack.Frost[boosterTank].Amount, 0.6, 0.9);
        Assert.True(stack.Frost[shipTank].Amount > stack.Frost[boosterTank].Amount, "The full ship should keep more ice than the drained booster.");

        simulation.Stage(stack);
        Fly(simulation, 4);

        var booster = simulation.Focus!;

        for (var i = 0; i < 500 && booster.Environment.GroundAltitude > 3000; i++) {

            Fly(simulation, 1);

        }

        var tanks = stack.Vehicle.Tanks;
        var edge = booster.FrostEdge(boosterTank);

        Assert.True(edge - Vessel.FrostFade > tanks[boosterTank].Bottom, "No whole ice is left at the booster's foot.");
        Assert.True(edge < tanks[boosterTank + 1].Bottom, "The booster's upper tank should be bare.");
        Assert.True(stack.Frost[shipTank].Amount > 0.6, $"Ship ice left: {stack.Frost[shipTank].Amount:F2}.");

        stack.Controls.Throttle = 0;
        Fly(simulation, 1);
        simulation.Coast(simulation.Time + 10_800);

        Assert.True(stack.Frost[shipTank].Amount < 0.05, $"Frost left in space: {stack.Frost[shipTank].Amount:F2}.");

    }

    [Fact]
    public void FlapsHoldAndSteerTheBellyflop() {

        var (simulation, ship, _) = Falling(75 * Math.PI / 180);

        ship.Controls.Rcs = false;
        Fly(simulation, 20);

        Assert.True(ship.Gliding);
        Assert.InRange(FlowAngle(ship), 70, 80);
        Assert.True(double3.Dot(ship.Rotation * double3.UnitX, ship.Heading) > 0.9, "The belly should face the flow.");

        // Stick forward lowers the nose, back raises it, and neither rolls the ship off its belly.
        ship.Controls.Input = new double3(0, 0, -1);
        Fly(simulation, 2);
        ship.Controls.Input = double3.Zero;
        Fly(simulation, 3);

        var lowered = FlowAngle(ship);

        ship.Controls.Input = new double3(0, 0, 1);
        Fly(simulation, 3);
        ship.Controls.Input = double3.Zero;
        Fly(simulation, 3);

        Assert.True(lowered < 70, $"Nose down reached {lowered:F0} degrees.");
        Assert.True(FlowAngle(ship) > lowered + 8, $"Nose up reached {FlowAngle(ship):F0} degrees from {lowered:F0}.");
        Assert.True(Math.Abs(double3.Dot(ship.Rotation * double3.UnitZ, ship.Heading)) < 0.1, "The ship rolled off its belly.");

        // Roll turns the belly out of the flow.
        ship.Controls.Input = new double3(0, 1, 0);
        Fly(simulation, 4);

        Assert.True(Math.Abs(double3.Dot(ship.Rotation * double3.UnitZ, ship.Heading)) > 0.1, "The flaps did not roll the ship.");

    }

    [Fact]
    public void HotStagingTipsTheBoosterAwayAndKeepsThePilotOnIt() {

        var (simulation, stack, _) = OnPad(TestData.Vehicle("starship-v3"));

        stack.Controls.Throttle = 1;
        Assert.True(simulation.Stage(stack));
        Assert.True(simulation.Stage(stack));
        Fly(simulation, 4);
        Assert.True(simulation.Stage(stack));
        Fly(simulation, 130);

        var heading = stack.Rotation * double3.UnitY;

        Assert.True(simulation.Stage(stack));
        Fly(simulation, 1);

        Assert.Equal(5, stack.Vehicle.Stages[0].Engines.Count(e => stack.Engines[e].Level > 0.5));

        Fly(simulation, 1.5);

        var booster = simulation.Focus!;

        Assert.True(booster.Stages[0] && !booster.Stages[1]);
        Assert.Equal(5, stack.Vehicle.Stages[0].Engines.Count(e => booster.Engines[e].Thrust > 0));

        Fly(simulation, 5);

        var turn = booster.AngularVelocity.Length() * 180 / Math.PI;
        var gap = double3.Dot(stack.CenterOfMass - booster.CenterOfMass, heading);

        Assert.InRange(turn, 1, 7);
        Assert.True(double3.Dot(booster.Rotation * -double3.UnitX, heading) > 0.05, "The finless side should turn towards the ship.");
        Assert.True(gap > 75, $"The stages are only {gap:F0} m apart.");
        Assert.True(double3.Dot(stack.Rotation * double3.UnitY, heading) > 0.995, "The ship left its path.");

    }

}
