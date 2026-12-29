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

    // Of the parachutes, by the part they are packed into.
    public required int[] Canopies { get; init; }
    public required int[] Risers { get; init; }

    // Each of them once, and the ships it lands on.
    public required IReadOnlyList<ModelDefinition> All { get; init; }

}

// Puts vehicles on the pad, flies them from the keyboard and keeps one entity per stage, engine and part where the simulation has it.
public sealed partial class FlightController : IDisposable {

    private readonly World _world;
    private readonly CelestialSystem _system;
    private readonly JoltRigidBodyWorld _bodies = new();

    private readonly ModelCatalog _catalog;

    private VehicleModels? _models;
    private VehicleDefinition? _vehicle;
    private int _spawn = -1;

    private Vessel? _focused;
    private double3 _focusPoint;

    // Seconds the view stays with a stage that was opened after its splashdown.
    private const double LingerTime = 16;

    private double _lingering;

    private int _lostBody;
    private double3 _lostPoint;

    // Seconds in which the view closes in on the piece it follows.
    private const double TrailTime = 1.5;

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

        Simulation = new FlightSimulation(system, _bodies) { Autopilot = true, Background = true, Scenic = true };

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

    // Where that is now.
    public double3 FocusPoint => _world.Get<Transform>(FocusEntity).Position;

    // Metres along the vessel's axis from its centre of mass to where the camera looks.
    public double FocusLift { get; set; }

    // The pilot's vehicle, once it is in pieces and until they move on.
    public Vessel? Lost { get; private set; }

    // Whether the view stays with the pieces of a vehicle, also of one that was opened on purpose once it was down.
    public bool Watching => Lost is not null || _lingering > 0;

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

        int Engine(EngineData data) => Take(string.IsNullOrEmpty(data.Model) ? null : _catalog.Register(data.Model, scale: new double3(data.Wide, data.Long, data.Wide)));

        int Part(PartData data) => Take(!string.IsNullOrEmpty(data.Model) ? _catalog.Register(data.Model, scale: new double3(data.Scale, data.Scale, data.Scale)) : data.Shape is { } shape ? _catalog.Register([shape]) : null);

        int Cloth(string? model) => Take(string.IsNullOrEmpty(model) ? null : _catalog.Register(model));

        foreach (var ship in vehicle.Data.Ships.Where(s => !s.Empty)) {

            Take(_catalog.Register(ship.Deck.Model));

        }

        return new VehicleModels {

            Stages = [.. vehicle.Stages.Select(s => Stage(s.Data))],
            Engines = [.. vehicle.Engines.Select(e => Engine(e.Engine.Data))],
            Parts = [.. vehicle.Parts.Select(p => Part(p.Data))],

            Canopies = [.. vehicle.Parts.Select(p => Cloth(p.Data.Parachute?.Canopy))],
            Risers = [.. vehicle.Parts.Select(p => Cloth(p.Data.Parachute?.Riser))],
            All = [.. all.Values],

        };

    }

    // Whether a vehicle would look just like the one that is there: what is shut away in the nose is not seen.
    public bool Shows(VehicleDefinition vehicle, VehicleModels models) {

        if (_vehicle is not { } now || now.Data.Site != vehicle.Data.Site || now.Data.Pad.YawDeg != vehicle.Data.Pad.YawDeg) {

            return false;

        }

        return Seen(now, _models!).SequenceEqual(Seen(vehicle, models));

    }

    private static IEnumerable<(int Model, double3 Position, doubleQuat Rotation)> Seen(VehicleDefinition vehicle, VehicleModels models) {

        var shut = vehicle.Stages[^1].Data.NoseLength > 0 || Array.Exists(vehicle.Parts, p => p.Data.Jettison == "fairing");

        return [

            .. vehicle.Stages.Select((s, i) => (models.Stages[i], s.Origin, doubleQuat.Identity)),
            .. vehicle.Engines.Select((e, i) => (models.Engines[i], e.Position, VehicleDefinition.AboutAxis(e.Azimuth))),
            .. vehicle.Parts.Where(p => !shut || !p.Data.Payload && p.Data.Id != "payload-seat").Select(p => (models.Parts[p.Index], p.Position, p.Rotation)),

        ];

    }

    private static TerrainSite SiteOf(VehicleDefinition vehicle, ITerrain terrain) => terrain.Sites[Math.Max(terrain.Sites.ToList().FindIndex(s => s.Name == vehicle.Data.Site), 0)];

    // Whether another vehicle's pad has to be put up where this one's stands.
    public bool Rebuilds(VehicleDefinition vehicle) => _vehicle is { } now && Simulation.Pads.Any(p => p.InsteadOf.Length > 0 && p.Standing != (p.Name == vehicle.Data.Site)) && now.Data.Site != vehicle.Data.Site;

    // Metres from the pad of the vehicle that is there to another's.
    public double WayTo(VehicleDefinition vehicle, CelestialBody body) => _vehicle is { } now && body.Terrain is { Sites.Count: > 0 } terrain ? (SiteOf(now, terrain).Direction - SiteOf(vehicle, terrain).Direction).Length() * body.Radius : 0;

    // Replaces whatever is flying with a fresh vehicle on its launch site.
    public bool Spawn(VehicleDefinition vehicle, VehicleModels models, CelestialBody body, double time) {

        if (body.Terrain is not { Sites.Count: > 0 } terrain) {

            return false;

        }

        Clear();
        Simulation.Raise(vehicle.Data.Site);

        var site = SiteOf(vehicle, terrain);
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
        _lingering = 0;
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
        DressCanopies(vehicle);

        _ships = [.. Simulation.Spots.OfType<LandingDeck>().Where(d => d.Kind == DeckKind.Ship).Select(Afloat)];

    }

    private Entity Afloat(LandingDeck deck) {

        var entity = Create(deck.Name, _catalog.Register(deck.ShipDeck.Model).Index);

        _world.Add(entity, new SurfaceAnchor { Body = deck.Body, Position = deck.Center, Rotation = deck.Frame });

        return entity;

    }

    private void Undress() {

        DropWrecks();

        foreach (var list in (ReadOnlySpan<Entity[]>)[_stages, _engines, _parts, _ships, _canopies, _risers]) {

            foreach (var entity in list) {

                _world.Destroy(entity);

            }

        }

        _stages = _engines = _parts = _ships = _canopies = _risers = [];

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
        _lingering = 0;
        _launching = false;
        _spawn = -1;
        _vehicle = null;

    }

    // After the heaviest piece while it falls, drawn in to it over a moment.
    private void Trail(double deltaTime) {

        Wreck? heaviest = null;

        foreach (var wreck in Simulation.Wrecks) {

            heaviest = wreck.Body == _lostBody && wreck.Vehicle == _vehicle && wreck.Mass > (heaviest?.Mass ?? 0) ? wreck : heaviest;

        }

        if (heaviest is null || heaviest.Resting || heaviest.Afloat) {

            return;

        }

        _lostPoint += heaviest.Velocity * deltaTime;
        _lostPoint += (heaviest.Position - _lostPoint) * (1 - Math.Exp(-deltaTime / TrailTime));

    }

    // Entities follow whichever vessel now carries their stage, engine or part; those of lost vessels are destroyed.
    private void Sync(double deltaTime) {

        foreach (var lost in Simulation.Removed) {

            if (lost.Spawn != _spawn) {

                continue;

            }

            // The view goes along with what is left of the pilot's vehicle.
            if (lost == _focused && (lost.Fate == VesselFate.Lost || lost.Fate == VesselFate.Splashed && Simulation.Blasts.Count > 0)) {

                Lost = lost.Fate == VesselFate.Lost ? lost : null;
                _lingering = Lost is null ? LingerTime : 0;
                _lostBody = lost.Environment.Body;
                _lostPoint = _system.WorldToBodyFixed(_lostBody, _focusPoint, Simulation.Time);

            }

            for (var s = 0; s < lost.Stages.Length; s++) {

                if (lost.Stages[s]) {

                    Destroy(ref _stages[s]);
                    DropCells(s);

                    foreach (var e in lost.Vehicle.Stages[s].Engines) {

                        Destroy(ref _engines[e]);

                    }

                }

            }

            for (var p = 0; p < lost.Parts.Length; p++) {

                if (lost.Parts[p]) {

                    Destroy(ref _parts[p]);
                    Destroy(ref _canopies[p]);
                    Destroy(ref _risers[p]);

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

                var skin = vessel.Torn[s] != 0 ? StageSkin.Pack(vessel, s, Heat.AddStage(vessel, s)) : int3.Zero;

                if (vessel.Torn[s] == 0 && !_stages[s].IsNull) {

                    skin = StageSkin.Pack(vessel, s, Heat.AddStage(vessel, s));
                    models.Get(_stages[s]).Skin = skin;

                }

                SyncTorn(vessel, s, skin);

                var bells = new int3(0, 0, Heat.AddEngines(vessel, s));

                foreach (var e in vehicle.Stages[s].Engines) {

                    Place(transforms, _engines[e], vessel, vessel.EnginePoses[e].Position, vessel.EnginePoses[e].Rotation);

                    if (!_engines[e].IsNull) {

                        models.Get(_engines[e]).Skin = bells;

                        // Nothing is left of one that came apart.
                        if (vessel.Engines[e] is { Failed: true, Bursts: true }) {

                            Destroy(ref _engines[e]);

                        }

                    }

                }

            }

            for (var p = 0; p < vessel.Parts.Length; p++) {

                if (vessel.Parts[p]) {

                    // Pressed up into its well by what stands on it.
                    var sunk = vessel.Wheels[p].Give > 0 ? doubleQuat.Conjugate(vessel.Rotation) * double3.NormalizeOrZero(vessel.Environment.Gravity) * -vessel.Wheels[p].Give : double3.Zero;

                    Place(transforms, _parts[p], vessel, vessel.PartPoses[p].Position + sunk, vessel.PartPoses[p].Rotation);

                    if (!_parts[p].IsNull) {

                        ref var model = ref models.Get(_parts[p]);
                        var (axis, missing) = vessel.Flat(p);

                        model.Skin = new int3(0, 0, Heat.AddPart(vessel, p));
                        model.Squeeze = new float4(SpaceMath.ToFloat(vessel.Rotation * axis), (float)Math.Min(missing, Flattest));

                    }

                    SyncCanopy(vessel, p);

                }

            }

        }

        SyncWrecks();

        _lingering -= deltaTime;

        if (Watching) {

            Trail(deltaTime);
            transforms.Get(FocusEntity).Position = _system.BodyFixedToWorld(_lostBody, _lostPoint, Simulation.Time).Position;

        } else if (Simulation.Focus is { } focus) {

            var point = focus.CenterOfMass + focus.Rotation * new double3(0, FocusLift, 0);

            _focused = focus;
            _focusPoint = point;

            transforms.Get(FocusEntity) = new Transform(_focusPoint, focus.Rotation);

        }

    }

    private void Destroy(ref Entity entity) {

        _world.Destroy(entity);
        entity = Entity.Null;

    }

    // Share off its size that what has not unrolled yet is drawn at.
    private const double Flattest = 0.995;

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
