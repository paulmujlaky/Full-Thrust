using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Ecs;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Rendering;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Platform;
using FullThrust.Physics.Jolt;

namespace FullThrust.Game.Flight;

// Puts vehicles on the pad, flies them from the keyboard and keeps one entity per stage, engine and part where the simulation has it.
public sealed class FlightController : IDisposable {

    private const double ThrottleRate = 0.6;

    // Seconds the camera takes to settle on another part of the same stack, and how far off that may be.
    private const double FocusEase = 0.8;
    private const double FocusEaseRange = 200;

    private sealed class VehicleModels {

        public required int[] Stages;
        public required int[] Engines;
        public required int[] Parts;

    }

    private readonly World _world;
    private readonly CelestialSystem _system;
    private readonly JoltRigidBodyWorld _bodies = new();

    private readonly Dictionary<VehicleDefinition, VehicleModels> _models = [];

    private VehicleDefinition? _vehicle;
    private int _spawn = -1;

    private Vessel? _focused;
    private double3 _focusPoint;
    private double3 _focusSlip;
    private Entity[] _stages = [];
    private Entity[] _engines = [];
    private Entity[] _parts = [];

    // Models must be registered before the model library snapshots the catalog, so every vehicle's are registered here.
    public FlightController(World world, CelestialSystem system, ModelCatalog models, string vehiclesDirectory) {

        _world = world;
        _system = system;

        Catalog = VehicleCatalog.LoadDirectory(vehiclesDirectory);
        Simulation = new FlightSimulation(system, _bodies);

        int Register(string? file) => string.IsNullOrEmpty(file) ? -1 : models.Register(file).Index;

        foreach (var vehicle in Catalog.Vehicles) {

            _models[vehicle] = new VehicleModels {

                Stages = [.. vehicle.Stages.Select(s => Register(s.Data.Model))],
                Engines = [.. vehicle.Engines.Select(e => Register(e.Engine.Data.Model))],
                Parts = [.. vehicle.Parts.Select(p => Register(p.Data.Model))],

            };

        }

        FocusEntity = world.Create();
        world.Add(FocusEntity, new Name("Vessel"));
        world.Add(FocusEntity, new Transform(double3.Zero, doubleQuat.Identity));

        FixedSystem = new Stepper(this, coast: false);
        UpdateSystem = new Stepper(this, coast: true);
        LateSystem = new Syncer(this);

    }

    public VehicleCatalog Catalog { get; }

    public FlightSimulation Simulation { get; }

    // Follows the focused vessel's centre of mass, for the camera.
    public Entity FocusEntity { get; }

    public ISystem FixedSystem { get; }

    public ISystem UpdateSystem { get; }

    public ISystem LateSystem { get; }

    public VehicleDefinition? Vehicle => _vehicle;

    // Metres along the vessel's axis from its centre of mass to where the camera looks.
    public double FocusLift { get; set; }

    public bool HasVessel => Simulation.Focus is not null;

    // Catalog index for a stage's or part's visual mesh (-1 if none), used to extract accurate hull SDF profiles.
    public int StageModel(VehicleDefinition vehicle, int stage) => _models.TryGetValue(vehicle, out var models) && (uint)stage < (uint)models.Stages.Length ? models.Stages[stage] : -1;

    public int PartModel(VehicleDefinition vehicle, int part) => _models.TryGetValue(vehicle, out var models) && (uint)part < (uint)models.Parts.Length ? models.Parts[part] : -1;

    // Replaces whatever is flying with a fresh vehicle on the body's first launch site.
    public bool Spawn(VehicleDefinition vehicle, CelestialBody body, double time) {

        if (body.Terrain is not { Sites.Count: > 0 } terrain) {

            return false;

        }

        Clear();

        var site = terrain.Sites[0];
        var frame = SpaceMath.FromTo(double3.UnitY, site.Direction);
        var ground = site.Direction * (body.Radius + site.Height);
        var yaw = doubleQuat.CreateFromAxisAngle(double3.UnitY, vehicle.Data.Pad.YawDeg * Math.PI / 180);
        var rotation = doubleQuat.Normalize(frame * yaw);
        var models = _models[vehicle];

        var vessel = Simulation.Spawn(vehicle, body.Index, Simulation.PadAt(body.Index, ground)?.Mount ?? ground, rotation, time);

        _vehicle = vehicle;
        _spawn = vessel.Spawn;
        Simulation.Focus = vessel;

        _stages = [.. vehicle.Stages.Select((s, i) => Create($"{vehicle.Name} {s.Data.Name}", models.Stages[i]))];
        _engines = [.. vehicle.Engines.Select((e, i) => Create($"{e.Engine.Data.Name} {i}", models.Engines[i]))];
        _parts = [.. vehicle.Parts.Select((p, i) => Create(p.Name, models.Parts[i]))];

        Sync(0);

        return true;

    }

    private Entity Create(string name, int model) {

        if (model < 0) {

            return Entity.Null;

        }

        var entity = _world.Create();

        _world.Add(entity, new Name(name));
        _world.Add(entity, new Transform(double3.Zero, doubleQuat.Identity));
        _world.Add(entity, new ModelInstance { Model = model });

        return entity;

    }

    private void Clear() {

        if (_spawn >= 0) {

            Simulation.RemoveSpawn(_spawn);

        }

        Simulation.Removed.Clear();

        foreach (var list in (ReadOnlySpan<Entity[]>)[_stages, _engines, _parts]) {

            foreach (var entity in list) {

                _world.Destroy(entity);

            }

        }

        _stages = _engines = _parts = [];
        _spawn = -1;
        _vehicle = null;

    }

    // Entities follow whichever vessel now carries their stage, engine or part; those of lost vessels are destroyed.
    private void Sync(double deltaTime) {

        foreach (var lost in Simulation.Removed) {

            if (lost.Spawn != _spawn) {

                continue;

            }

            for (var s = 0; s < lost.Stages.Length; s++) {

                if (lost.Stages[s]) {

                    Destroy(ref _stages[s]);

                    foreach (var e in lost.Vehicle.Stages[s].Engines) {

                        Destroy(ref _engines[e]);

                    }

                }

            }

            for (var p = 0; p < lost.Parts.Length; p++) {

                if (lost.Parts[p]) {

                    Destroy(ref _parts[p]);

                }

            }

        }

        Simulation.Removed.Clear();

        var transforms = _world.Store<Transform>();
        var models = _world.Store<ModelInstance>();

        for (var v = 0; v < Simulation.Vessels.Count; v++) {

            var vessel = Simulation.Vessels[v];

            if (vessel.Spawn != _spawn) {

                continue;

            }

            var vehicle = vessel.Vehicle;

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (!vessel.Stages[s]) {

                    continue;

                }

                Place(transforms, _stages[s], vessel, new double3(0, vehicle.Stages[s].Base, 0), doubleQuat.Identity);

                if (!_stages[s].IsNull) {

                    models.Get(_stages[s]).Skin = StageSkin.Pack(vessel, s);

                }

                foreach (var e in vehicle.Stages[s].Engines) {

                    Place(transforms, _engines[e], vessel, vessel.EnginePoses[e].Position, vessel.EnginePoses[e].Rotation);

                }

            }

            for (var p = 0; p < vessel.Parts.Length; p++) {

                if (vessel.Parts[p]) {

                    Place(transforms, _parts[p], vessel, vessel.PartPoses[p].Position, vessel.PartPoses[p].Rotation);

                }

            }

        }

        if (Simulation.Focus is { } focus) {

            var point = focus.CenterOfMass + focus.Rotation * new double3(0, FocusLift, 0);

            if (focus != _focused) {

                var slip = _focusPoint + focus.Velocity * deltaTime - point;

                _focusSlip = _focused?.Spawn == focus.Spawn && slip.Length() < FocusEaseRange ? slip : double3.Zero;
                _focused = focus;

            }

            _focusSlip *= Math.Exp(-deltaTime / (FocusEase / 3));
            _focusPoint = point + _focusSlip;

            transforms.Get(FocusEntity) = new Transform(_focusPoint, focus.Rotation);

        }

    }

    private void Destroy(ref Entity entity) {

        _world.Destroy(entity);
        entity = Entity.Null;

    }

    private static void Place(ComponentStore<Transform> transforms, Entity entity, Vessel vessel, double3 position, doubleQuat rotation) {

        if (!entity.IsNull) {

            transforms.Get(entity) = new Transform(vessel.Position + vessel.Rotation * position, doubleQuat.Normalize(vessel.Rotation * rotation));

        }

    }

    // Keyboard flight: only while the camera follows the vessel, as the free camera uses the same keys.
    public void HandleInput(InputState input, double realSeconds) {

        if (Simulation.Focus is not { } vessel) {

            return;

        }

        ref var controls = ref vessel.Controls;

        controls.Throttle = Math.Clamp(controls.Throttle + ThrottleRate * realSeconds * input.Axis(GlfwKey.LeftControl, GlfwKey.LeftShift), 0, 1);

        if (input.WasPressed(GlfwKey.Z)) {

            controls.Throttle = 1;

        }

        if (input.WasPressed(GlfwKey.X)) {

            controls.Throttle = 0;

        }


        // The belly faces +X, so W tips the nose towards it about Z and D turns the nose to the right about X.
        controls.Input = new double3(input.Axis(GlfwKey.A, GlfwKey.D), input.Axis(GlfwKey.Q, GlfwKey.E), input.Axis(GlfwKey.W, GlfwKey.S));

        if (input.WasPressed(GlfwKey.T)) {

            controls.Sas = !controls.Sas;
            vessel.SasTarget = vessel.Rotation;

        }

        if (input.WasPressed(GlfwKey.R)) {

            controls.Rcs = !controls.Rcs;

        }

        if (input.WasPressed(GlfwKey.Space)) {

            Simulation.Stage(vessel);

        }

        if (input.WasPressed(GlfwKey.I) && vessel.ActiveStage is >= 0 and var stage) {

            Simulation.SetLit(vessel, stage, !vessel.StageLit[stage]);

        }

        if (input.WasPressed(GlfwKey.M)) {

            Simulation.CycleMode(vessel);

        }

        if (input.WasPressed(GlfwKey.V)) {

            Simulation.ToggleVent(vessel);

        }

        if (input.WasPressed(GlfwKey.G)) {

            Simulation.ToggleGroup(vessel, "legs");

        }

        if (input.WasPressed(GlfwKey.F)) {

            Simulation.ToggleGroup(vessel, "fins");
            Simulation.ToggleGroup(vessel, "flaps");

        }

        if (input.WasPressed(GlfwKey.LeftBracket)) {

            CycleFocus(-1);

        }

        if (input.WasPressed(GlfwKey.RightBracket)) {

            CycleFocus(1);

        }

    }

    // Steps through the vessels that are more than debris.
    public void CycleFocus(int direction) {

        var vessels = Simulation.Vessels;
        var current = 0;

        for (var i = 0; i < vessels.Count; i++) {

            if (vessels[i] == Simulation.Focus) {

                current = i;

            }

        }

        for (var i = 1; i <= vessels.Count; i++) {

            var candidate = vessels[((current + direction * i) % vessels.Count + vessels.Count) % vessels.Count];

            if (!candidate.IsDebris) {

                Simulation.Focus = candidate;

                return;

            }

        }

    }

    public void Dispose() => _bodies.Dispose();

    private sealed class Stepper(FlightController owner, bool coast) : ISystem {

        public void Update(World world, in SimTime time) {

            if (!coast) {

                owner.Simulation.Step(time.DeltaTime, time.UniversalTime);

            } else if (time.OnRails) {

                owner.Simulation.Coast(time.UniversalTime);

            }

        }

    }

    private sealed class Syncer(FlightController owner) : ISystem {

        public void Update(World world, in SimTime time) => owner.Sync(time.DeltaTime);

    }

}
