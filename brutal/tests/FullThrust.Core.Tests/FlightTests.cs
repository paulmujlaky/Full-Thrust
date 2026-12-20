using Brutal.Numerics;
using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Physics;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// Rigid bodies without contacts, integrated in doubles: enough to fly a vessel clear of the ground.
internal sealed class FreeRigidBodyWorld : IRigidBodyWorld {

    private sealed class Body {

        public MassDistribution Mass;
        public RigidBodyState State;
        public double3 Force;
        public double3 Torque;
        public bool Dynamic;

    }

    private readonly List<Body?> _bodies = [];

    public int BodyCount => _bodies.Count(b => b is not null);

    public int CreateDynamic(ReadOnlySpan<ShapeElement> shape, in MassDistribution mass, in RigidBodyState state) => Add(new Body { Mass = mass, State = state, Dynamic = true });

    public int CreateKinematic(ReadOnlySpan<ShapeElement> shape, double3 position, doubleQuat rotation) => Add(new Body());

    public int CreateKinematicHeightField(in HeightGrid shape, double3 position, doubleQuat rotation) => Add(new Body());

    private int Add(Body body) {

        _bodies.Add(body);

        return _bodies.Count - 1;

    }

    public void SetHeightField(int body, in HeightGrid shape) { }

    public void Destroy(int body) => _bodies[body] = null;

    public void SetShape(int body, ReadOnlySpan<ShapeElement> shape, double3 centerOfMass) { }

    public void SetMass(int body, in MassDistribution mass) => _bodies[body]!.Mass = mass;

    public RigidBodyState GetState(int body) {

        var b = _bodies[body]!;
        var state = b.State;

        state.CenterOfMass = state.Position + state.Rotation * b.Mass.CenterOfMass;

        return state;

    }

    public void SetState(int body, in RigidBodyState state) => _bodies[body]!.State = state;

    public void MoveKinematic(int body, double3 position, doubleQuat rotation, double deltaTime) { }

    public void AddForceAndTorque(int body, double3 force, double3 torque) {

        _bodies[body]!.Force += force;
        _bodies[body]!.Torque += torque;

    }

    public void ShiftFrame(double3 positionDelta, double3 velocityDelta) {

        foreach (var body in _bodies) {

            if (body is not null) {

                body.State.Position -= positionDelta;
                body.State.LinearVelocity -= velocityDelta;

            }

        }

    }

    public void Step(double deltaTime) {

        foreach (var body in _bodies) {

            if (body is null || !body.Dynamic) {

                continue;

            }

            ref var state = ref body.State;
            var center = state.Position + state.Rotation * body.Mass.CenterOfMass;
            var toLocal = doubleQuat.Conjugate(state.Rotation);
            var inertia = body.Mass.Inertia.Diagonal;
            var rate = toLocal * state.AngularVelocity;
            var torque = toLocal * body.Torque - double3.Cross(rate, rate * inertia);

            state.LinearVelocity += body.Force / body.Mass.Mass * deltaTime;
            state.AngularVelocity = state.Rotation * (rate + torque / inertia * deltaTime);
            state.Rotation = SpaceMath.Integrate(state.Rotation, state.AngularVelocity, deltaTime);
            state.Position = center + state.LinearVelocity * deltaTime - state.Rotation * body.Mass.CenterOfMass;

            body.Force = double3.Zero;
            body.Torque = double3.Zero;

        }

    }

    public void Dispose() { }

}

public class FlightTests {

    private const double Step = 0.02;

    // Every engine leaves its nozzle at a believable pressure: near an atmosphere for
    // sea-level bells, a few kilopascals for vacuum ones.
    [Theory]
    [MemberData(nameof(VehicleFiles))]
    public void EnginesHaveValidNozzleFlow(string file) {

        var vehicle = Load(file);
        var exhausts = ExhaustEffectCatalog.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "effects", "exhaust.json"));

        foreach (var slot in vehicle.Engines) {

            var engine = slot.Engine;

            Assert.NotNull(exhausts.Find(engine.Data.Exhaust));

            if (engine.Data.ThrustSeaLevel > 0) {

                Assert.InRange(engine.ExitPressure, 40e3, 130e3);

            } else {

                Assert.InRange(engine.ExitPressure, 1e3, 30e3);

            }

            Assert.InRange(engine.ExitMach, 2.5, 6.5);

        }

    }

    public static IEnumerable<object[]> VehicleFiles() => Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "vehicles"), "*.json").Select(f => new object[] { Path.GetFileName(f) });

    private static VehicleDefinition Load(string file) => VehicleCatalog.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "vehicles", file));

    private static (FlightSimulation Simulation, Vessel Vessel, Bodies.CelestialSystem System) OnPad(VehicleDefinition vehicle) {

        var system = TestData.EarthMoon();
        var earth = system.Find("Earth")!;
        var simulation = new FlightSimulation(system, new FreeRigidBodyWorld());
        var up = Bodies.CelestialSystem.BodyFixedPoint(earth, 28.6 * Math.PI / 180, -80.6 * Math.PI / 180, 0) / earth.Radius;
        var vessel = simulation.Spawn(vehicle, earth.Index, up * (earth.Radius + 20), SpaceMath.FromTo(double3.UnitY, up), 0);

        return (simulation, vessel, system);

    }

    [Theory]
    [MemberData(nameof(VehicleFiles))]
    public void VehicleLoadsAndLiftsItself(string file) {

        var vehicle = Load(file);

        Assert.NotEmpty(vehicle.Stages);
        Assert.NotEmpty(vehicle.Data.Sequence);

        var first = vehicle.Stages[0];
        var thrust = first.Engines.Sum(e => vehicle.Engines[e].Engine.ThrustAt(EngineDefinition.SeaLevelPressure));
        var ratio = thrust / (vehicle.LiftoffMass * EngineDefinition.StandardGravity);

        Assert.InRange(ratio, 1.1, 1.7);

        foreach (var stage in vehicle.Stages) {

            foreach (var tank in stage.Tanks) {

                // The propellant has to fit the tank it is said to be in.
                var definition = vehicle.Tanks[tank];
                var density = vehicle.Data.Propellants.First(p => p.Name == definition.Propellant).Density;
                var volume = Math.PI * stage.Radius * stage.Radius * (definition.Top - definition.Bottom);

                Assert.InRange(definition.Capacity / density / volume, 0.5, 1.02);

            }

        }

    }

    [Theory]
    [MemberData(nameof(VehicleFiles))]
    public void FliesItsSequenceToStaging(string file) {

        var (simulation, vessel, system) = OnPad(Load(file));
        var earth = system.Find("Earth")!;
        var time = 0.0;

        void Run(double seconds) {

            for (var end = time + seconds; time < end;) {

                time += Step;
                simulation.Step(Step, time);

            }

        }

        vessel.Controls.Throttle = 1;

        Assert.True(simulation.Stage(vessel));
        Run(4);

        Assert.Equal(VesselSituation.Held, vessel.Situation);
        Assert.True(vessel.Thrust > vessel.Mass.Mass * 9.81, "Engines should be at full thrust on the clamps.");

        Assert.True(simulation.Stage(vessel));
        Run(60);

        // Attitude hold keeps an aerodynamically unstable stack pointing up through the densest air.
        var up = double3.Normalize(vessel.CenterOfMass - system.StateAt(earth.Index, time).Position);

        Assert.True(double3.Dot(vessel.Rotation * double3.UnitY, up) > 0.98, "The vessel tumbled.");
        Assert.InRange(vessel.Environment.Altitude, 4_000, 20_000);
        Assert.InRange(vessel.Environment.AirSpeed, 200, 600);

        // Burn the first stage out, then stage.
        var first = vessel.LowestStage;

        while (vessel.Thrust > 0 && time < 400) {

            Run(1);

        }

        Assert.InRange(time, 120, 260);
        Assert.InRange(vessel.Environment.AirSpeed, 1_500, 4_500);
        Assert.True(vessel.Propellant(first) < 0.02 * vessel.Vehicle.Stages[first].Tanks.Sum(t => vessel.Vehicle.Tanks[t].Capacity));

        var count = simulation.Vessels.Count;

        Assert.True(simulation.Stage(vessel));
        Run(1);

        Assert.True(simulation.Vessels.Count > count);
        Assert.False(vessel.Stages[first]);

        var booster = simulation.Vessels.First(v => v.Stages[first]);

        Assert.True((booster.CenterOfMass - vessel.CenterOfMass).Length() > 1);

    }

    [Theory]
    [MemberData(nameof(VehicleFiles))]
    public void StagingWithoutThrottleArmsWithoutRunningEngines(string file) {

        var (simulation, vessel, _) = OnPad(Load(file));
        var time = 0.0;

        void Run(double seconds) {

            for (var end = time + seconds; time < end;) {

                time += Step;
                simulation.Step(Step, time);

            }

        }

        // Advancing the launch sequence with zero throttle arms the stage without spooling or firing engines.
        vessel.Controls.Throttle = 0;

        Assert.True(simulation.Stage(vessel));
        Run(2);

        Assert.Equal(0, vessel.Thrust);
        Assert.All(vessel.Engines, engine => Assert.Equal(0, engine.Level));

        // Raising throttle brings the armed engines up smoothly.
        vessel.Controls.Throttle = 1;
        Run(4);

        Assert.True(vessel.Thrust > 0);
        Assert.Contains(vessel.Engines, engine => engine.Level > 0.9);

        // Cutting throttle back to zero spools engines cleanly down to zero.
        vessel.Controls.Throttle = 0;
        Run(2);

        Assert.Equal(0, vessel.Thrust);
        Assert.All(vessel.Engines, engine => Assert.Equal(0, engine.Level));

    }

}
