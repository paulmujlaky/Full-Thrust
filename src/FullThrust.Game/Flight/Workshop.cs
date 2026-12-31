using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Ecs;
using FullThrust.Core.Flight;
using FullThrust.Core.Rendering;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Controls;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight;

// Where rockets are put together, out on a landing pad at the Cape: the rocket itself, and the part in the player's hand.
public sealed class Workshop(World world, CelestialSystem system, SimulationClock clock, ModelCatalog catalog, ModelLibrary models, VulkanContext vulkan, FlightController flight, DesignLibrary library, PartPictures pictures) {

    private const string Site = "Landing Zone 40";

    // Metres of air under the lowest nozzle, between stages that are held apart, and under one that has no engine yet.
    private const double Clear = 8;
    private const double Gap = 4;
    private const double BareGap = 8;

    // Seconds stages take to come most of the way apart.
    private const double PartEase = 0.12;

    // Always the same morning, whatever the clock says: towards the sun, east, up and south.
    private static readonly double3 Morning = double3.Normalize(new double3(0.84, 0.55, 0.1));

    private readonly LandingSpot _spot = flight.Simulation.Spots.First(s => s.Name == Site);

    // Where the middle of the ground is now, and how it is turned.
    private double3 _place;
    private doubleQuat _turn = doubleQuat.Identity;

    // `slot` is what a click on it chooses, `core` which stage it moves with, and `round` the radius of a hull, whose box would have corners.
    private readonly record struct Piece(int Model, double3 Position, doubleQuat Rotation, Slot Slot = default, int Core = 0, double Round = 0);

    // The rocket as it was at a version, or a part for the hand, whose models are being read. Its gaps are metres each stage draws away from the one below.
    private sealed record Coming(List<Piece> Pieces, IReadOnlyList<ModelDefinition> Models, Task<ModelLibrary.Batch> Batch, int Version, double Rise, double[] Gaps, PartChoice? Part);

    private readonly List<Entity> _rocket = [];
    private readonly List<Entity> _hand = [];

    private IReadOnlyList<ModelDefinition> _rocketModels = [];
    private IReadOnlyList<ModelDefinition> _handModels = [];

    private List<Piece> _pieces = [];
    private List<Piece> _handPieces = [];
    private double3 _handMiddle;

    // One at a time, as nothing may be loaded or freed while models are read.
    private Coming? _coming;

    private PartChoice? _handled;
    private int _version;

    private double[] _gaps = [];
    private double _apart;

    // The middle of the ground.
    public Entity Focus { get; } = Anchor(world);

    public HallCamera View { get; } = new();

    public PartPictures Pictures => pictures;

    public RocketEditor? Editor { get; private set; }

    // The part in the player's hand, and where that is in the rocket's own metres; nowhere while it hovers in a place on the rocket.
    public PartChoice? Held { get; private set; }

    public double3? Hand { get; set; }

    // Metres its foot stands over the ground.
    public double Rise { get; private set; }

    public double Height => Editor?.Built is { } vehicle ? VehicleFigures.Top(vehicle) : 0;

    // Towards the sun.
    public double3 Sun => _turn * Morning;

    public double3 ToWorld(double3 point) => _place + _turn * new double3(point.X, point.Y + Rise, point.Z);

    public double3 ToRocket(double3 point) => Way(point - _place) - new double3(0, Rise, 0);

    // A direction in the rocket's own axes.
    public double3 Way(double3 direction) => doubleQuat.Conjugate(_turn) * direction;

    // Metres a stage is held up off its place, or what goes on top of the last.
    public double Lift(int stage) => _gaps.Take(stage + 1).Sum() * _apart;

    private static Entity Anchor(World world) {

        var entity = world.Create();

        world.Add(entity, new Name("Workshop"));
        world.Add(entity, new Transform(double3.Zero, doubleQuat.Identity));

        return entity;

    }

    // Keeps up with the ground as the planet turns.
    private void Follow() {

        _place = system.BodyFixedToWorld(_spot.Body, _spot.Center, clock.UniversalTime).Position;
        _turn = doubleQuat.Normalize(system[_spot.Body].RotationAt(clock.UniversalTime) * _spot.Frame);
        world.Get<Transform>(Focus) = new Transform(_place, _turn);

    }

    public void Open(VehicleDesign design, OrbitCameraRig rig) {

        Editor = new RocketEditor(library, design);
        Follow();

        if (!Pictures.Started) {

            Picture();

        }

        Dress();
        _coming!.Batch.Wait();
        View.Enter(Height + Clear, rig);
        Update(1);

    }

    // Another rocket on the bench.
    public void Bring(VehicleDesign design, OrbitCameraRig rig) {

        Let();
        Editor = new RocketEditor(library, design);
        _version = -1;
        View.Enter(Height + Clear, rig);

    }

    public void Close() {

        _coming?.Batch.Wait();

        foreach (var entity in _rocket.Concat(_hand)) {

            world.Destroy(entity);

        }

        IReadOnlyList<ModelDefinition> before = [.. _rocketModels, .. _handModels];

        (_rocketModels, _handModels, _coming, _handled) = ([], [], null, null);
        _rocket.Clear();
        _hand.Clear();
        (Editor, Held, Hand) = (null, null, null);

        vulkan.Device.WaitIdle();
        Free(before);

    }

    public void Take(PartChoice part) => (Held, Hand) = (part, null);

    public void Let() => (Held, Hand) = (null, null);

    // Once a frame while it is open.
    public void Update(double realSeconds) {

        Follow();

        if (_coming is { Batch.IsCompleted: true } ready) {

            _coming = null;
            Show(ready);

        }

        if (_coming is null && Held is not null && _handled != Held) {

            Prepare(Editor!.Sample(Held), Held, 0, []);

        } else if (_coming is null && _version != Editor!.Version) {

            Dress();

        }

        // Stages come apart for a tank or an engine to go between, and stay so while one of them has no engine to hide.
        var parts = Held?.Kind is PartKind.Tank or PartKind.Engine || Editor!.Design.Stages.Skip(1).Any(s => s.Engines.Count == 0);

        _apart += ((parts ? 1 : 0) - _apart) * (1 - Math.Exp(-realSeconds / PartEase));

        for (var i = 0; i < _rocket.Count; i++) {

            Move(_rocket[i], _pieces[i], new double3(0, Rise + Lift(_pieces[i].Core), 0), true);

        }

        for (var i = 0; i < _hand.Count; i++) {

            Move(_hand[i], _handPieces[i], (Hand ?? double3.Zero) + new double3(0, Rise, 0) - _handMiddle, Hand is not null && _handled == Held);

        }

    }

    // What a line of sight in the rocket's own axes meets first.
    public Slot? Pick(double3 from, double3 way) {

        var best = double.PositiveInfinity;
        var found = (Slot?)null;

        foreach (var piece in _pieces) {

            var back = doubleQuat.Inverse(piece.Rotation);
            var origin = back * (from - piece.Position - new double3(0, Lift(piece.Core), 0));

            if (models.TryGetBounds(piece.Model, out var min, out var max) && Meet(origin, back * way, SpaceMath.ToDouble(min), SpaceMath.ToDouble(max), piece.Round) is { } at && at < best) {

                (best, found) = (at, piece.Slot);

            }

        }

        return found;

    }

    // How far along a line meets a box, or the upright cylinder in it.
    private static double? Meet(double3 from, double3 way, double3 min, double3 max, double round) {

        var (enters, leaves) = (0.0, double.PositiveInfinity);

        void Between(double at, double along, double least, double most) {

            var (one, two) = ((least - at) / along, (most - at) / along);

            enters = Math.Max(enters, Math.Min(one, two));
            leaves = Math.Min(leaves, Math.Max(one, two));

        }

        Between(from.Y, Math.Abs(way.Y) < 1e-9 ? 1e-9 : way.Y, min.Y, max.Y);

        if (round <= 0) {

            Between(from.X, Math.Abs(way.X) < 1e-9 ? 1e-9 : way.X, min.X, max.X);
            Between(from.Z, Math.Abs(way.Z) < 1e-9 ? 1e-9 : way.Z, min.Z, max.Z);

            return enters < leaves ? enters : null;

        }

        var a = Math.Max(way.X * way.X + way.Z * way.Z, 1e-12);
        var b = from.X * way.X + from.Z * way.Z;
        var root = b * b - a * (from.X * from.X + from.Z * from.Z - round * round);

        if (root < 0) {

            return null;

        }

        Between(b / a, 1, -Math.Sqrt(root) / a, Math.Sqrt(root) / a);

        return enters < leaves ? enters : null;

    }

    private void Dress() {

        if (Editor!.Looks is { } vehicle) {

            var lowest = vehicle.Engines.Select(e => e.Position.Y - e.Engine.Data.Length).Append(0).Min();

            Prepare(vehicle, null, Clear - lowest, Gaps(vehicle));

            return;

        }

        _coming = new Coming([], [], Task.FromResult(new ModelLibrary.Batch()), Editor.Version, Clear, [], null);

    }

    // Enough to see all of the engines of the stage above.
    private static double[] Gaps(VehicleDefinition vehicle) => [.. vehicle.Stages.Where(s => !s.Side).Select((s, i) =>

        i == 0 ? 0 : s.Engines.Length == 0 ? BareGap : Gap + Math.Max(s.Base - s.Engines.Min(e => vehicle.Engines[e].Position.Y - vehicle.Engines[e].Engine.Data.Length), 0)

    )];

    private void Prepare(VehicleDefinition vehicle, PartChoice? part, double rise, double[] gaps) {

        var shown = flight.Register(vehicle);

        _coming = new Coming(Sort(vehicle, shown, part), shown.All, Task.Run(() => models.Prepare(shown.All)), Editor!.Version, rise, gaps, part);

    }

    // All of a vehicle, or only what one part is.
    private static List<Piece> Sort(VehicleDefinition vehicle, VehicleModels shown, PartChoice? part) {

        var pieces = new List<Piece>();
        var kind = part?.Kind;
        var whole = kind is null or PartKind.Tank or PartKind.Booster;
        var shut = kind is null && Array.Exists(vehicle.Parts, p => p.Data.Jettison == "fairing");
        var core = vehicle.Stages.Where(s => !s.Side).Select(s => s.Index).ToList();

        Slot Of(int stage, PartKind what, string gear = "") => vehicle.Stages[stage].Side ? new Slot(PartKind.Booster) : new Slot(what, core.IndexOf(stage), gear);

        int Core(int stage) => Math.Max(core.IndexOf(stage), 0);

        Slot Sorted(PartSlot p) => p.Data.Payload ? Of(p.Stage, PartKind.Payload)
            : p.Data.Jettison == "fairing" ? Of(p.Stage, PartKind.Fairing)
            : p.Data.Id == StageBuilder.Thrusters ? Of(p.Stage, PartKind.Gear, p.Data.Id)
            : p.Data.Option is { } option ? Of(p.Stage, PartKind.Gear, StageBuilder.Sort(option))
            : Of(p.Stage, PartKind.Tank);

        if (whole) {

            pieces.AddRange(vehicle.Stages.Select((s, i) => new Piece(shown.Stages[i], s.Origin, doubleQuat.Identity, Of(i, PartKind.Tank), Core(i), s.Radius)));

        }

        if (whole || kind == PartKind.Engine) {

            pieces.AddRange(vehicle.Engines.Select((e, i) => new Piece(shown.Engines[i], e.Position, VehicleDefinition.AboutAxis(e.Azimuth), Of(e.Stage, PartKind.Engine), Core(e.Stage))));

        }

        pieces.AddRange(vehicle.Parts.Where(p => kind switch {

            PartKind.Engine => false,
            PartKind.Gear => Sorted(p).Gear == StageBuilder.Sort(part!.Id),
            PartKind.Payload => p.Data.Payload,
            PartKind.Fairing => p.Data.Jettison == "fairing",
            _ => !shut || !p.Data.Payload && p.Data.Id != "payload-seat",

        }).Select(p => new Piece(shown.Parts[p.Index], p.Position, p.Rotation, Sorted(p), Core(p.Stage))));

        pieces.RemoveAll(p => p.Model < 0);

        return pieces;

    }

    // Has every part on the shelf painted; of legs, fins and thrusters only one, from outside.
    private void Picture() {

        var bench = new RocketEditor(library, new VehicleDesign());

        Pictures.Start([.. library.Parts.Select(part => {

            var vehicle = bench.Sample(part);
            var pieces = Sort(vehicle, flight.Register(vehicle), part);

            if (part.Kind != PartKind.Gear) {

                return new PartPictures.Subject(part.Id, [.. pieces.Select(p => (catalog[p.Model], p.Position, p.Rotation))], 0);

            }

            var one = pieces.DistinctBy(p => p.Model).ToList();

            return new PartPictures.Subject(part.Id, [.. one.Select(p => (catalog[p.Model], p.Position, p.Rotation))], Math.Atan2(-one[0].Position.Z, one[0].Position.X));

        })]);

    }

    private double3 Middle(Piece piece) => piece.Position + (models.TryGetBounds(piece.Model, out var min, out var max) ? piece.Rotation * SpaceMath.ToDouble((min + max) * 0.5f) : double3.Zero);

    private void Show(Coming ready) {

        var entities = ready.Part is null ? _rocket : _hand;
        var before = ready.Part is null ? _rocketModels : _handModels;

        vulkan.Device.WaitIdle();
        models.Load(ready.Batch.Result);

        foreach (var entity in entities) {

            world.Destroy(entity);

        }

        entities.Clear();
        entities.AddRange(ready.Pieces.Select(p => Stand(p)));

        if (ready.Part is null) {

            (_pieces, _rocketModels, _version, _gaps, Rise) = (ready.Pieces, ready.Models, ready.Version, ready.Gaps, ready.Rise);

        } else {

            (_handPieces, _handModels, _handled) = (ready.Pieces, ready.Models, ready.Part);
            _handMiddle = _handPieces.Count == 0 ? double3.Zero : _handPieces.Aggregate(double3.Zero, (sum, p) => sum + Middle(p)) / _handPieces.Count;

        }

        Free(before);

    }

    // Those that nothing here or on the pad needs any more.
    private void Free(IReadOnlyList<ModelDefinition> before) {

        var used = _rocketModels.Concat(_handModels).Concat(flight.Models?.All ?? []).ToHashSet();

        models.Unload([.. before.Distinct().Where(m => !used.Contains(m))]);

    }

    private Entity Stand(Piece piece) {

        var entity = world.Create();

        world.Add(entity, new Name("Workshop"));
        world.Add(entity, new Transform(_place + _turn * piece.Position, _turn * piece.Rotation));
        world.Add(entity, new ModelInstance { Model = piece.Model });

        return entity;

    }

    private void Move(Entity entity, Piece piece, double3 offset, bool seen) {

        world.Get<Transform>(entity) = new Transform(_place + _turn * (offset + piece.Position), doubleQuat.Normalize(_turn * piece.Rotation));

        // Out of sight from further away than nothing.
        world.Get<ModelInstance>(entity).DetailRange = seen ? 0 : 1e-3;

    }

}
