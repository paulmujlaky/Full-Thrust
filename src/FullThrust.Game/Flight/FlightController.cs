using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Ecs;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Rendering;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight.Entry;
using FullThrust.Physics.Jolt;

namespace FullThrust.Game.Flight;

// What a vehicle is drawn with: catalog indices by stage, engine and part, -1 where there is nothing to draw.
public sealed class VehicleModels {

    public required int[] Stages { get; init; }

    public required int[] Engines { get; init; }

    public required int[] Parts { get; init; }

    // Each of them once, and the ships it lands on.
    public required IReadOnlyList<ModelDefinition> All { get; init; }

}

// Puts vehicles on the pad, flies them from the keyboard and keeps one entity per stage, engine and part where the simulation has it.
public sealed partial class FlightController : IDisposable {

    // Seconds the camera takes to settle on another part of the same stack, and how far off that may be.
    private const double FocusEase = 0.8;
    private const double FocusEaseRange = 200;

    private const string ShipModel = "site/drone-ship/drone-ship.glb";

    private static readonly HullPieceData ShipSpare = new() { Shape = "deck", Foot = 51, Head = 91, Length = 6, Finish = "steel" };

    // Thrust over throat area and chamber pressure, about the same for any engine; it sizes the nozzle drawn when there is no model of one.
    private const double ThrustCoefficient = 1.75;

    private readonly World _world;
    private readonly CelestialSystem _system;
    private readonly JoltRigidBodyWorld _bodies = new();

    private readonly ModelCatalog _catalog;

    private VehicleModels? _models;
    private VehicleDefinition? _vehicle;
    private int _spawn = -1;

    private Vessel? _focused;
    private double3 _focusPoint;
    private double3 _focusSlip;

    private int _lostBody;
    private double3 _lostPoint;

    // The countdown runs by itself but gives the controls back at liftoff.
    private bool _launching;

    private Entity[] _stages = [];
    private Entity[] _engines = [];
    private Entity[] _parts = [];
    private Entity[] _ships = [];

    public FlightController(World world, CelestialSystem system, ModelCatalog models) {

        _world = world;
        _system = system;
        _catalog = models;

        Simulation = new FlightSimulation(system, _bodies) { Autopilot = true };

        FocusEntity = world.Create();
        world.Add(FocusEntity, new Name("Vessel"));
        world.Add(FocusEntity, new Transform(double3.Zero, doubleQuat.Identity));

        FixedSystem = new Stepper(this, coast: false);
        UpdateSystem = new Stepper(this, coast: true);
        LateSystem = new Syncer(this);

    }

    public FlightSimulation Simulation { get; }

    public HeatSkins Heat { get; } = new();

    // Follows the focused vessel's centre of mass, for the camera.
    public Entity FocusEntity { get; }

    public ISystem FixedSystem { get; }

    public ISystem UpdateSystem { get; }

    public ISystem LateSystem { get; }

    public VehicleDefinition? Vehicle => _vehicle;

    public VehicleModels? Models => _models;

    // Metres along the vessel's axis from its centre of mass to where the camera looks.
    public double FocusLift { get; set; }

    // The pilot's vehicle, once it is in pieces and until they move on.
    public Vessel? Lost { get; private set; }

    // Catalog index for a stage's or part's visual mesh (-1 if none), used to extract accurate hull SDF profiles.
    public int StageModel(VehicleDefinition vehicle, int stage) => vehicle == _vehicle ? _models!.Stages[stage] : -1;

    public int PartModel(VehicleDefinition vehicle, int part) => vehicle == _vehicle ? _models!.Parts[part] : -1;

    // Lists the models a vehicle is drawn with, for the model library to load before it is spawned.
    public VehicleModels Register(VehicleDefinition vehicle) {

        var all = new Dictionary<int, ModelDefinition>();

        int Take(ModelDefinition? model) {

            if (model is null) {

                return -1;

            }

            all[model.Index] = model;

            return model.Index;

        }

        int Stage(StageData data) => Take(data.Hull.Count > 0 ? _catalog.Register(data.Hull) : string.IsNullOrEmpty(data.Model) ? null : _catalog.Register(data.Model));

        int Engine(EngineData data) {

            if (string.IsNullOrEmpty(data.Model)) {

                return -1;

            }

            var throat = Math.Sqrt(data.ThrustVacuum / (Math.Max(data.ChamberPressure, 1e6) * ThrustCoefficient) * 4 / Math.PI);
            var spare = new HullPieceData { Shape = "bell", Foot = data.ExitDiameter / data.Wide, Head = throat / data.Wide, Length = data.Length / data.Long };

            return Take(_catalog.Register(data.Model, scale: new double3(data.Wide, data.Long, data.Wide), spare: spare));

        }

        int Part(PartData data) {

            var spare = data.Body is { } body ? new HullPieceData { Shape = body.NoseLength > 0 ? "shell" : "barrel", Foot = body.Diameter / data.Scale, Length = body.Length / data.Scale } : null;

            if (string.IsNullOrEmpty(data.Model)) {

                return spare is null ? -1 : Take(_catalog.Register([spare]));

            }

            return Take(_catalog.Register(data.Model, scale: new double3(data.Scale, data.Scale, data.Scale), spare: spare));

        }

        if (vehicle.Data.Ships.Exists(s => !s.Empty)) {

            Take(_catalog.Register(ShipModel, spare: ShipSpare));

        }

        return new VehicleModels {

            Stages = [.. vehicle.Stages.Select(s => Stage(s.Data))],
            Engines = [.. vehicle.Engines.Select(e => Engine(e.Engine.Data))],
            Parts = [.. vehicle.Parts.Select(p => Part(p.Data))],
            All = [.. all.Values],

        };

    }

    // Replaces whatever is flying with a fresh vehicle on its launch site.
    public bool Spawn(VehicleDefinition vehicle, VehicleModels models, CelestialBody body, double time) {

        if (body.Terrain is not { Sites.Count: > 0 } terrain) {

            return false;

        }

        Clear();

        var site = terrain.Sites[Math.Max(terrain.Sites.ToList().FindIndex(s => s.Name == vehicle.Data.Site), 0)];
        var frame = SpaceMath.FromTo(double3.UnitY, site.Direction);
        var ground = site.Direction * (body.Radius + site.Height);
        var yaw = doubleQuat.CreateFromAxisAngle(double3.UnitY, vehicle.Data.Pad.YawDeg * Math.PI / 180);
        var rotation = doubleQuat.Normalize(frame * yaw);

        var vessel = Simulation.Spawn(vehicle, body.Index, Simulation.PadAt(body.Index, ground)?.Mount ?? ground, rotation, time);

        _vehicle = vehicle;
        _models = models;
        _spawn = vessel.Spawn;
        Simulation.Focus = vessel;

        Dress(vehicle);
        Sync(0);

        return true;

    }

    // Goes back to a checkpoint; the caller sets the clock to its time.
    public void Restore(Checkpoint checkpoint) {

        Simulation.Restore(checkpoint);
        Undress();
        Dress(_vehicle!);

        Lost = null;
        _launching = false;
        _focused = null;

        Sync(0);

    }

    // One entity for each stage, engine and part some vessel still carries.
    private void Dress(VehicleDefinition vehicle) {

        var models = _models!;

        Entity Carried(Func<Vessel, bool> carries, string name, int model) => Simulation.Vessels.Any(v => v.Spawn == _spawn && carries(v)) ? Create(name, model) : Entity.Null;

        _stages = [.. vehicle.Stages.Select((s, i) => Carried(v => v.Stages[i], $"{vehicle.Name} {s.Data.Name}", models.Stages[i]))];
        _engines = [.. vehicle.Engines.Select((e, i) => Carried(v => v.Stages[e.Stage], $"{e.Engine.Data.Name} {i}", models.Engines[i]))];
        _parts = [.. vehicle.Parts.Select((p, i) => Carried(v => v.Parts[i], p.Name, models.Parts[i]))];
        _ships = [.. Simulation.Spots.OfType<LandingDeck>().Where(d => d.Kind == DeckKind.Ship).Select(Afloat)];

    }

    private Entity Afloat(LandingDeck deck) {

        var entity = Create(deck.Name, _catalog.Register(ShipModel, spare: ShipSpare).Index);

        _world.Add(entity, new SurfaceAnchor { Body = deck.Body, Position = deck.Center, Rotation = deck.Frame });

        return entity;

    }

    private void Undress() {

        foreach (var list in (ReadOnlySpan<Entity[]>)[_stages, _engines, _parts, _ships]) {

            foreach (var entity in list) {

                _world.Destroy(entity);

            }

        }

        _stages = _engines = _parts = _ships = [];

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
        Simulation.Forget();
        Undress();

        Lost = null;
        _launching = false;
        _spawn = -1;
        _vehicle = null;

    }

    // Entities follow whichever vessel now carries their stage, engine or part; those of lost vessels are destroyed.
    private void Sync(double deltaTime) {

        foreach (var lost in Simulation.Removed) {

            if (lost.Spawn != _spawn) {

                continue;

            }

            // The view stays where the pilot's vehicle was lost.
            if (lost == _focused && lost.Fate == VesselFate.Lost) {

                Lost = lost;
                _lostBody = lost.Environment.Body;
                _lostPoint = _system.WorldToBodyFixed(_lostBody, _focusPoint, Simulation.Time);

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
        Heat.Begin();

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

                Place(transforms, _stages[s], vessel, vehicle.Stages[s].Origin, doubleQuat.Identity);

                if (!_stages[s].IsNull) {

                    models.Get(_stages[s]).Skin = StageSkin.Pack(vessel, s, Heat.AddStage(vessel, s));

                }

                var bells = new int3(0, 0, Heat.AddEngines(vessel, s));

                foreach (var e in vehicle.Stages[s].Engines) {

                    Place(transforms, _engines[e], vessel, vessel.EnginePoses[e].Position, vessel.EnginePoses[e].Rotation);

                    if (!_engines[e].IsNull) {

                        models.Get(_engines[e]).Skin = bells;

                    }

                }

            }

            for (var p = 0; p < vessel.Parts.Length; p++) {

                if (vessel.Parts[p]) {

                    Place(transforms, _parts[p], vessel, vessel.PartPoses[p].Position, vessel.PartPoses[p].Rotation);

                    if (!_parts[p].IsNull) {

                        models.Get(_parts[p]).Skin = new int3(0, 0, Heat.AddPart(vessel, p));

                    }

                }

            }

        }

        if (Lost is not null) {

            transforms.Get(FocusEntity).Position = _system.BodyFixedToWorld(_lostBody, _lostPoint, Simulation.Time).Position;

        } else if (Simulation.Focus is { } focus) {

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
