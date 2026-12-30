using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// A part of the rocket by what it is and the stage it belongs to; legs, fins and thrusters by that name too.
public readonly record struct Slot(PartKind Kind, int Stage = 0, string Gear = "");

// The upright cylinder something fills, in metres from the middle of the rocket's foot.
public readonly record struct Room(double3 Axis, double Foot, double Top, double Radius) {

    public double3 Middle => Axis + new double3(0, (Foot + Top) / 2, 0);

}

// A rocket on the player's bench: puts parts on it and takes them off, and knows at every step what it amounts to.
public sealed class RocketEditor {

    public const int MostStages = 4;

    // Thrust over weight that a new engine is given company for, on the pad and above it.
    private const double GoodLift = 1.3;
    private const double GoodClimb = 0.7;

    // Kilograms in a plain tank of the usual width as it comes off the shelf.
    private const double UsualWidth = 3.66;
    private const double LowerLoad = 400_000;
    private const double UpperLoad = 100_000;

    // m/s in vacuum that low orbit takes, more so with boosters, as their core burns low for long.
    private const double OrbitSpeed = 9_100;
    private const double BoosterLoss = 900;

    // Metres beside the hull, and from where a part usually stands, that still count as there; degrees between the places round a stage.
    private const double BesideReach = 5;
    private const double UsualReach = 1.2;
    private const double TurnStep = 15;

    // Share of a stage's length up to which legs can stand, as they have to reach past its foot.
    private const double LegsHighest = 0.35;

    // Thrusters on a stage that comes without: two pods near its top.
    private static readonly PlaceDesign Pods = new() { Height = 0.9, Count = 2 };

    private static readonly string[] Ordinals = ["First stage", "Second stage", "Third stage", "Fourth stage"];

    private readonly DesignLibrary _library;
    private readonly List<VehicleDesign> _before = [];
    private readonly List<VehicleDesign> _after = [];

    private VehicleDesign? _trial;

    // Where free parts stand by themselves on the rocket as it is.
    private readonly Dictionary<(string Part, Slot Slot), PlaceDesign> _usual = [];

    // The design as it was before a slider or handle was taken hold of.
    private VehicleDesign? _held;

    public RocketEditor(DesignLibrary library, VehicleDesign design) {

        _library = library;
        Settle(design);
        Design = design;
        Built = Looks = Assemble(design, out var problems);
        Problems = problems;

    }

    public VehicleDesign Design { get; private set; }

    // The design with the part that hovers over it in place, if one does.
    public VehicleDesign Shown => _trial ?? Design;

    // How what is shown looks; null for an empty bench or one that cannot be put together.
    public VehicleDefinition? Looks { get; private set; }

    // The design itself, without what hovers over it.
    public VehicleDefinition? Built { get; private set; }

    public IReadOnlyList<string> Problems { get; private set; }

    public VehicleFigures? Figures => Built is null ? null : VehicleFigures.Of(Built);

    public Slot? Selected { get; set; }

    // Goes up whenever what is shown changes.
    public int Version { get; private set; }

    public bool CanUndo => _before.Count > 0;

    public bool CanRedo => _after.Count > 0;

    public StageDesign? Stage(Slot slot) => slot.Kind == PartKind.Booster ? Design.Side?.Stage : slot.Stage < Design.Stages.Count ? Design.Stages[slot.Stage] : null;

    public TankChoice? Tank(StageDesign stage) => _library.Tanks.Find(t => t.BoosterKit == stage.Kit || t.UpperKit == stage.Kit);

    // Where a part can go.
    public List<Slot> Places(PartChoice part) {

        var stages = Design.Stages.Count;

        return part.Kind switch {

            PartKind.Tank when stages >= MostStages => [],
            PartKind.Tank => [.. Enumerable.Range(_library.Tank(part.Id).BoosterKit.Length > 0 ? 0 : 1, stages + 1).Where(i => i <= stages && Fits(part, i)).Select(i => new Slot(PartKind.Tank, i))],
            PartKind.Engine => [.. Enumerable.Range(0, stages).Select(i => new Slot(PartKind.Engine, i))],
            _ when stages == 0 => [],
            PartKind.Booster => [new Slot(part.Kind)],
            PartKind.Gear when part.Id == StageBuilder.Thrusters => [.. Enumerable.Range(0, stages).Select(i => new Slot(part.Kind, i, part.Id))],
            PartKind.Gear => [new Slot(part.Kind, 0, StageBuilder.Sort(part.Id))],
            _ => [new Slot(part.Kind, stages - 1)],

        };

    }

    // Whether the player says how high and how far round it goes, and how many there are.
    public static bool Free(PartKind kind) => kind is PartKind.Booster or PartKind.Gear;

    // Numbers that stay even round a stage; fewer legs than three do not stand.
    public static int[] Counts(Slot slot) => slot.Gear == "legs" ? [3, 4, 5, 6, 8] : [2, 3, 4, 6, 8];

    // Where a part on the rocket stands.
    public PlaceDesign? Standing(Slot slot) => slot.Kind == PartKind.Booster
        ? Design.Side is { } side ? new PlaceDesign { Height = side.Height, TurnDeg = side.TurnDeg, Count = side.Count } : null
        : Built is { } vehicle ? Standing(vehicle, slot) : null;

    private static PlaceDesign? Standing(VehicleDefinition vehicle, Slot slot) {

        var stage = vehicle.Stages.Where(s => !s.Side).ElementAt(slot.Stage).Data;
        var set = stage.Parts.FindAll(p => p.Id == slot.Gear || p.Option is { } option && StageBuilder.Sort(option) == slot.Gear);

        return set.Count == 0 ? null : new PlaceDesign { Height = set.Min(p => p.Y) / VehicleCompiler.Trunk(stage), TurnDeg = set[0].PhaseDeg, Count = StageBuilder.Ring(set) };

    }

    // Where a free part stands if nobody says otherwise.
    public PlaceDesign Usual(PartChoice part, Slot slot) {

        if (_usual.TryGetValue((part.Id, slot), out var known)) {

            return known;

        }

        var usual = part.Kind == PartKind.Booster ? new PlaceDesign { Count = 2 }
            : part.Id == StageBuilder.Thrusters ? Kit(slot) is { Stage.Rcs.Drawn: true } && Assemble(With(part, slot, null), out _) is { } drawn ? Standing(drawn, slot)! : Pods
            : Assemble(With(part, slot, null), out _) is { } vehicle ? Standing(vehicle, slot)! : Pods;

        return _usual[(part.Id, slot)] = usual;

    }

    private KitData Kit(Slot slot) => _library.Kit(Design.Stages[slot.Stage]);

    // Where a free part would stand on the hull under a line of sight, close to its usual place if that is near; null away from the rocket.
    public (Slot Slot, PlaceDesign Place)? Spot(PartChoice part, double3 from, double3 way, int count) {

        var flat = way.X * way.X + way.Z * way.Z;
        var middle = -(from.X * way.X + from.Z * way.Z) / Math.Max(flat, 1e-9);

        foreach (var slot in Places(part)) {

            var room = Space(new Slot(PartKind.Tank, slot.Stage));
            var beside = from + way * middle;
            var off = Math.Sqrt(beside.X * beside.X + beside.Z * beside.Z);

            // Past the hull it stands at the edge.
            var at = off < room.Radius ? from + way * (middle - Math.Sqrt((room.Radius * room.Radius - off * off) / flat)) : beside;

            if (middle <= 0 || off > room.Radius + BesideReach || at.Y < room.Foot || at.Y > room.Top) {

                continue;

            }

            var usual = Usual(part, slot);
            var length = VehicleCompiler.Trunk(Built!.Stages.Where(s => !s.Side).ElementAt(slot.Stage).Data);
            var height = at.Y - room.Foot;
            var turn = Math.Atan2(-at.Z, at.X) * 180 / Math.PI;

            // A booster is held by its middle, and turned from where the first of them usually is.
            if (part.Kind == PartKind.Booster) {

                var kit = _library.Kit(part.Id);

                height -= kit.Stage.Length / 2;
                turn -= VehicleCompiler.Turns(kit, count)[0];

            }

            var (least, most) = part.Kind == PartKind.Booster ? (0, length) : (Math.Min(0.3, length), slot.Gear == "legs" ? length * LegsHighest : Math.Max(length - 0.3, 0.3));

            height = Math.Abs(height - usual.Height * length) < UsualReach ? usual.Height * length : Math.Clamp(Math.Round(height, 1), least, most);
            turn = Math.Round(turn / TurnStep) * TurnStep;

            var ring = 360.0 / count;

            return (slot, new PlaceDesign { Height = height / length, TurnDeg = turn - Math.Floor(turn / ring + 1e-9) * ring, Count = count });

        }

        return null;

    }

    // A tank under all others makes the one that stood there an upper stage, and nothing goes on top of one with a nose.
    private bool Fits(PartChoice part, int index) {

        var tank = _library.Tank(part.Id);
        var next = index == 0 && Design.Stages.Count > 0 ? Tank(Design.Stages[0]) : null;

        if (next is { UpperKit.Length: 0 }) {

            return false;

        }

        var top = index == Design.Stages.Count;

        return top ? index == 0 || !_library.Kit(Design.Stages[^1]).Capped : !_library.Kit(index == 0 ? tank.BoosterKit : tank.UpperKit).Capped;

    }

    // Where that would be, on the rocket as it is.
    public Room Space(Slot slot) {

        if (Built is not { } vehicle) {

            return new Room(double3.Zero, 0, 6, UsualWidth / 2);

        }

        var core = vehicle.Stages.Where(s => !s.Side).ToList();
        var stage = core[Math.Min(slot.Stage, core.Count - 1)];

        switch (slot.Kind) {

            case PartKind.Tank when slot.Stage >= core.Count:
                return new Room(double3.Zero, stage.Top, stage.Top + 6, stage.Radius);

            case PartKind.Tank:
                return new Room(double3.Zero, stage.Base, stage.Top, stage.Radius);

            case PartKind.Engine:
                var engines = stage.Engines.Select(e => vehicle.Engines[e]).ToList();
                var foot = engines.Count == 0 ? stage.Base - 2.5 : engines.Min(e => e.Position.Y - e.Engine.Data.Length);
                var top = engines.Count == 0 ? stage.Base : engines.Max(e => e.Position.Y);

                return new Room(double3.Zero, foot, Math.Max(top, foot + 0.5), engines.Count == 0 ? stage.Radius * 0.7 : engines.Max(e => Math.Sqrt(e.Position.X * e.Position.X + e.Position.Z * e.Position.Z) + e.Engine.Data.ExitDiameter / 2));

            default:
                var crown = vehicle.Parts.Where(p => p.Data.Jettison == (slot.Kind == PartKind.Fairing ? "fairing" : "payload") && p.Data.Body is not null).ToList();
                var wide = crown.Count == 0 ? stage.Radius : crown.Max(p => p.Data.Body!.Diameter / 2);

                return new Room(double3.Zero, stage.Top, stage.Top + (crown.Count == 0 ? 6 : crown.Max(p => p.Data.Body!.Length)), wide);

        }

    }

    // Shows a part in a place without putting it there yet, or takes it away again; `at` is where on the hull a free one goes.
    public void Try(PartChoice? part, Slot place, PlaceDesign? at = null) {

        var trial = part is null ? null : With(part, place, at);

        if (trial is null && _trial is null) {

            return;

        }

        _trial = trial;
        Looks = trial is null ? Built : Assemble(trial, out _);
        Version++;

    }

    public void Place(PartChoice part, Slot place, PlaceDesign? at = null) {

        _trial = null;
        Keep(With(part, place, at));
        Selected = place;

    }

    // Another number of a free part, from where the first of them stands.
    public void Spread(Slot slot, int count) {

        if (Standing(slot) is not { } now) {

            return;

        }

        Change(d => {

            if (slot.Kind == PartKind.Booster) {

                d.Side!.Count = count;

            } else {

                d.Stages[slot.Stage].Places[slot.Gear] = now with { Count = count };

            }

        });

    }

    // The part a slot holds, to be picked up again.
    public PartChoice? Holds(Slot slot) => slot.Kind switch {

        PartKind.Tank when Stage(slot) is { } stage && Tank(stage) is { } tank => _library.Parts.Find(p => p.Kind == slot.Kind && p.Id == tank.Id),
        PartKind.Engine when Stage(slot) is { Engines.Count: > 0 } stage => _library.Parts.Find(p => p.Kind == slot.Kind && p.Id == stage.Engines[0].Engine),
        PartKind.Booster => _library.Parts.Find(p => p.Kind == slot.Kind && p.Id == Design.Side?.Stage.Kit),
        PartKind.Payload => _library.Parts.Find(p => p.Kind == slot.Kind && p.Id == Design.Cargo?.Payload),
        PartKind.Fairing => _library.Parts.Find(p => p.Kind == slot.Kind && p.Id == Design.Cargo?.Fairing),
        PartKind.Gear when slot.Gear == StageBuilder.Thrusters => _library.Parts.Find(p => p.Id == slot.Gear),
        PartKind.Gear when Stage(slot) is { } stage && stage.Options.Find(o => StageBuilder.Sort(o) == slot.Gear) is { } option => _library.Parts.Find(p => p.Id == (option.Contains('/') ? option : $"{stage.Kit}/{option}")),
        _ => null,

    };

    public void Remove(Slot slot) {

        var next = StageBuilder.Copy(Design);

        switch (slot.Kind) {

            case PartKind.Tank:
                next.Stages.RemoveAt(slot.Stage);
                break;

            case PartKind.Engine:
                next.Stages[slot.Stage].Engines = [];
                break;

            case PartKind.Booster:
                next.Side = null;
                break;

            case PartKind.Payload:
                next.Cargo!.Payload = "";
                next.Cargo.Mass = 0;
                break;

            case PartKind.Fairing:
                next.Cargo!.Fairing = "";
                break;

            // None at all, rather than those its kit comes with.
            case PartKind.Gear when slot.Gear == StageBuilder.Thrusters:
                next.Stages[slot.Stage].Places[slot.Gear] = new PlaceDesign();
                break;

            case PartKind.Gear:
                next.Stages[slot.Stage].Options.RemoveAll(o => StageBuilder.Sort(o) == slot.Gear);
                next.Stages[slot.Stage].Places.Remove(slot.Gear);
                break;

        }

        Selected = null;
        Keep(next);

    }

    public void Rename(string name) => Design.Name = name;

    // Changes something by hand; `held` for as long as the mouse is down, which makes one step to undo of it all.
    public void Change(Action<VehicleDesign> change, bool held = false) {

        var next = StageBuilder.Copy(Design);

        change(next);

        if (!held) {

            Keep(next);
            return;

        }

        _held ??= Design;
        Put(next);

    }

    public void LetGo() {

        if (_held is not { } before) {

            return;

        }

        _held = null;
        _before.Add(before);
        _after.Clear();

    }

    public void Undo() => Step(_before, _after);

    public void Redo() => Step(_after, _before);

    private void Step(List<VehicleDesign> from, List<VehicleDesign> to) {

        if (from.Count == 0) {

            return;

        }

        var name = Design.Name;

        to.Add(Design);
        Selected = null;
        Put(from[^1]);
        Design.Name = name;
        from.RemoveAt(from.Count - 1);

    }

    private void Keep(VehicleDesign next) {

        _before.Add(Design);
        _after.Clear();
        Put(next);

    }

    private void Put(VehicleDesign next) {

        Settle(next);
        Design = next;
        Built = Looks = Assemble(next, out var problems);
        Problems = problems;
        Version++;
        _usual.Clear();

    }

    // Names stages by their place, and gives each the kit for it.
    private void Settle(VehicleDesign design) {

        for (var i = 0; i < design.Stages.Count; i++) {

            var stage = design.Stages[i];
            var tank = Tank(stage);
            var kit = i == 0 ? tank?.BoosterKit : tank?.UpperKit;

            (stage.Id, stage.Name) = ($"stage-{i + 1}", Ordinals[i]);
            stage.Kit = kit is { Length: > 0 } ? kit : stage.Kit;

            if (i > 0) {

                stage.Options.Clear();
                stage.Places.Remove("legs");
                stage.Places.Remove("fins");

            }

        }

        if (design.Stages.Count == 0) {

            (design.Side, design.Cargo) = (null, null);

            return;

        }

        if (design.Cargo is { } cargo) {

            cargo.FairingDiameter = Math.Max(cargo.FairingDiameter, design.Stages[^1].Diameter);

        }

    }

    // Whether everything on it is something the bench has.
    public static bool Knows(VehicleDesign design, DesignLibrary library) => design.Stages.TrueForAll(s => library.Tanks.Exists(t => t.BoosterKit == s.Kit || t.UpperKit == s.Kit)) && (design.Side is null || library.Parts.Exists(p => p.Id == design.Side.Stage.Kit)) && design.Engines.Count == 0;

    // A design of the player's own to start from, after another or from nothing.
    public static VehicleDesign Copy(VehicleDesign? like, string id, string name, DesignLibrary library) {

        var design = like is null ? new VehicleDesign() : StageBuilder.Copy(like);

        (design.Id, design.Name, design.Own, design.Variant, design.Mission) = (id, name, true, "", "");
        (design.Manufacturer, design.Description, design.Sources) = ("Yours", "", []);

        if (design.Cargo is { Fairing: { Length: > 0 } fairing } && !fairing.Contains('/')) {

            design.Cargo.Fairing = $"{(library.Kit(design.Stages[^1]).Fairings.Exists(f => f.Id == fairing) ? design.Stages[^1].Kit : "falcon-upper")}/{fairing}";

        }

        return design;

    }

    private VehicleDefinition? Assemble(VehicleDesign design, out IReadOnlyList<string> problems) {

        problems = [];

        if (design.Stages.Count == 0) {

            return null;

        }

        try {

            var made = VehicleCompiler.Assemble(design, _library);

            problems = made.Problems;

            return VehicleDefinition.Build(made.Data);

        } catch (InvalidDataException error) {

            problems = [error.Message];

            return null;

        }

    }

    // Something small that has the part on it, to draw it from.
    public VehicleDefinition Sample(PartChoice part) {

        var sample = new VehicleDesign { Id = "sample", Name = part.Name, Own = true };

        StageDesign Bare(string kit) => StageBuilder.Standard(_library.Kit(kit));

        switch (part.Kind) {

            case PartKind.Tank:
                sample.Stages.Add(NewStage(_library.Tank(part.Id), _library.Tank(part.Id).BoosterKit.Length > 0 ? 0 : 1));
                break;

            case PartKind.Engine:
                sample.Stages.Add(NewStage(_library.Tanks[0], 0));
                sample.Stages[0].Diameter = 20;
                sample.Stages[0].Engines = [new EngineChoice { Engine = part.Id, Count = 1 }];
                break;

            case PartKind.Booster:
                sample.Stages.Add(Bare(part.Id));
                break;

            case PartKind.Gear when part.Id == StageBuilder.Thrusters:
                sample.Stages.Add(NewStage(_library.Tanks[0], 0));
                sample.Stages[0].Places[part.Id] = Pods;
                break;

            case PartKind.Gear:
                sample.Stages.Add(Bare(part.Id.Split('/')[0]));
                sample.Stages[0].Options = [part.Id.Split('/')[1]];
                break;

            default:
                sample.Stages.Add(Bare(part.Kind == PartKind.Fairing ? part.Id.Split('/')[0] : _library.Tanks[0].UpperKit));
                sample.Cargo = part.Kind == PartKind.Fairing ? new CargoDesign { Fairing = part.Id, FairingDiameter = Fairing(part.Id).Diameter } : new CargoDesign { Payload = part.Id, Mass = 5_000 };
                break;

        }

        return VehicleDefinition.Build(VehicleCompiler.Assemble(sample, _library).Data);

    }

    private FairingData Fairing(string id) => _library.Kit(id.Split('/')[0]).Fairings.Find(f => f.Id == id.Split('/')[1])!;

    // The design with one more part.
    private VehicleDesign With(PartChoice part, Slot place, PlaceDesign? at) {

        var next = StageBuilder.Copy(Design);

        switch (part.Kind) {

            case PartKind.Tank:
                next.Stages.Insert(place.Stage, NewStage(_library.Tank(part.Id), place.Stage));
                break;

            case PartKind.Engine:
                var stage = next.Stages[place.Stage];
                var more = stage.Engines.Count > 0 && stage.Engines[0].Engine == part.Id;

                stage.Engines = [new EngineChoice { Engine = part.Id, Count = more ? Math.Min(stage.Engines[0].Count + 1, MostEngines(stage, part.Id)) : Enough(place.Stage, part.Id) }];
                break;

            case PartKind.Booster:
                var side = StageBuilder.Standard(_library.Kit(part.Id));

                (side.Id, side.Name) = ("side", "Side booster");
                next.Side = new SideDesign { Count = at?.Count ?? 2, Height = at?.Height ?? 0, TurnDeg = at?.TurnDeg ?? 0, Stage = side };
                break;

            case PartKind.Gear:
                var bearer = next.Stages[place.Stage];

                bearer.Places.Remove(place.Gear);

                if (at is not null) {

                    bearer.Places[place.Gear] = at;

                }

                if (part.Id == StageBuilder.Thrusters) {

                    break;

                }

                bearer.Options.RemoveAll(o => StageBuilder.Sort(o) == place.Gear);
                bearer.Options.Add(bearer.Kit == part.Id.Split('/')[0] ? place.Gear : part.Id);
                break;

            case PartKind.Payload:
                next.Cargo ??= new CargoDesign { FairingDiameter = next.Stages[^1].Diameter };
                (next.Cargo.Payload, next.Cargo.Mass) = (part.Id, Math.Max(next.Cargo.Mass, 5_000));
                break;

            case PartKind.Fairing:
                next.Cargo ??= new CargoDesign();
                next.Cargo.Fairing = part.Id;
                next.Cargo.FairingDiameter = Fairing(part.Id).Diameter;
                break;

        }

        Settle(next);

        return next;

    }

    private StageDesign NewStage(TankChoice tank, int index) {

        var stage = StageBuilder.Standard(_library.Kit(index == 0 ? tank.BoosterKit : tank.UpperKit));

        stage.Engines = [];
        stage.Options = [];

        if (tank.Plain) {

            // As wide as what it goes on.
            stage.Diameter = Design.Stages.Count == 0 ? UsualWidth : Design.Stages[Math.Clamp(index - 1, 0, Design.Stages.Count - 1)].Diameter;
            stage.Propellant = (index == 0 ? LowerLoad : UpperLoad) * Math.Pow(stage.Diameter / UsualWidth, 2);
            stage.Finish = tank.Finishes[0];

        }

        return stage;

    }

    public int MostEngines(StageDesign stage, string engine) {

        var exit = _library.Engine(engine).Data.ExitDiameter;
        var kit = _library.Kit(stage).Stage;
        var closest = kit.Engines.Count > 0 && exit <= kit.Engines.Min(m => _library.Engine(m.Engine).Data.ExitDiameter) * stage.Diameter / kit.Diameter * 1.001;

        // Its own rocket may pack them closer.
        return Math.Max(EngineLayout.Most(exit, stage.Diameter), closest ? kit.Engines.Sum(m => m.Count) : 0);

    }

    // As many as lift it well, if there is room.
    private int Enough(int index, string engine) {

        var data = _library.Engine(engine).Data;
        var most = MostEngines(Design.Stages[index], engine);

        if (Built is not { } vehicle) {

            return 1;

        }

        var kept = Design.Stages.Take(index).Select(s => s.Id).ToHashSet();
        var mass = vehicle.Stages.Where(s => !kept.Contains(s.Data.Id) && (!s.Side || index == 0)).Sum(s => s.Data.DryMass + s.Tanks.Sum(t => vehicle.Tanks[t].Capacity)) + vehicle.Parts.Sum(p => p.Data.Mass);
        var push = index == 0 ? vehicle.Stages.Where(s => s.Side).SelectMany(s => s.Engines).Sum(e => vehicle.Engines[e].Engine.ThrustAt(EngineDefinition.SeaLevelPressure)) : 0;
        var each = index == 0 ? new EngineDefinition(data).ThrustAt(EngineDefinition.SeaLevelPressure) : data.ThrustVacuum;
        var wanted = (index == 0 ? GoodLift : GoodClimb) * mass * EngineDefinition.StandardGravity - push;

        return Math.Clamp((int)Math.Ceiling(wanted / Math.Max(each, 1)), 1, most);

    }

    // Metres of main tank, and kilograms in each of them.
    public (double Length, double Dense) Barrel(StageDesign stage) {

        if (Built?.Stages.FirstOrDefault(s => s.Data.Id == stage.Id) is not { } made) {

            return (0, 0);

        }

        var main = made.Tanks.Select(t => Built.Tanks[t]).Where(t => !t.Reserve && !t.Bottle).ToList();
        var length = main.Max(t => t.Top) - main.Min(t => t.Bottom);

        return (length, stage.Propellant / length);

    }

    // The one thing most in the way of flying, and what to do about it; empty when nothing is.
    public (string What, string How) Trouble() {

        if (Design.Stages.Count == 0) {

            return ("The bench is empty", "Drag a tank into the hall.");

        }

        foreach (var stage in Design.Stages) {

            if (!stage.Engines.Exists(e => e.Count > 0)) {

                return ($"The {stage.Name.ToLowerInvariant()} needs engines", "Drop some under its tank.");

            }

        }

        if (Problems.Count > 0) {

            return ("It cannot fly like this", Problems[0]);

        }

        if (Figures!.Lift < 1.05) {

            return ("It is too heavy to lift off", "Add engines or boosters, or shorten a tank.");

        }

        return _library.Sites.Exists(s => s.Takes(Design, _library)) ? ("", "") : ("No launch pad is wide enough", "Make the first stage narrower.");

    }

    // Kilograms its last stage has left in low orbit; under zero for a rocket that falls short.
    public double Spare() => Built is { } vehicle ? Spare(vehicle) : 0;

    private static double Spare(VehicleDefinition vehicle) {

        var figures = VehicleFigures.Of(vehicle);
        var stage = figures.Stages[^1];
        var full = stage.Wet + vehicle.Parts.Sum(p => p.Data.Mass);
        var empty = full - (stage.Wet - stage.Dry);
        var exhaust = stage.Speed / Math.Log(full / empty);
        var wanted = OrbitSpeed + (vehicle.Stages[0].Side ? BoosterLoss : 0) - (figures.Speed - stage.Speed);

        return full * Math.Exp(-Math.Max(wanted, 0) / exhaust) - empty;

    }

    // Kilograms it takes to low orbit, by its figures alone.
    public double Capacity() {

        var least = 0.0;
        var most = 300_000.0;

        for (var i = 0; i < 18; i++) {

            var middle = (least + most) / 2;
            var loaded = StageBuilder.Copy(Design);

            (loaded.Cargo ??= new CargoDesign { FairingDiameter = loaded.Stages[^1].Diameter }).Mass = middle;
            loaded.Cargo.Payload = _library.Payloads[0].Id;

            (least, most) = Assemble(loaded, out _) is { } vehicle && Spare(vehicle) > 0 ? (middle, most) : (least, middle);

        }

        return Math.Floor(least / 100) * 100;

    }

}
