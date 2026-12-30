using System.Text.Json;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Makes a stage of any size out of its kit: wide things grow with the hull, tanks with what they hold, and engines keep the size they were designed at.
public sealed class StageBuilder {

    // Share of the bare structure that goes with the tanks' volume, at one pressure; the rest, its rings and domes, goes with the hull's section.
    private const double TankShare = 0.75;

    // Metres that deployed feet reach below the nozzles.
    private const double FootRoom = 1;

    // Share of the room over a plain tank that can go where nothing hangs into it.
    private const double RingGive = 0.75;

    // Name of a stage's thrusters among its places and its parts.
    public const string Thrusters = "thrusters";

    // Of thrusters where the kit has none: metres across a throat by the stage's width, below and above the first staging, and the gas for them by its dry mass.
    private const double LowerThroat = 0.022;
    private const double UpperThroat = 0.0095;
    private const double GasShare = 0.025;

    // Times the gas of a kit whose thrusters the player has moved, as they waste more of it out of line with its belly.
    private const double MovedGas = 1.4;

    // Ways the four nozzles of a pod point: out, to both sides and down past the hull.
    private static readonly double[][] PodWays = [[1, 0, 0], [0, 0, 1], [0, 0, -1], [0.3, -0.95, 0]];

    private readonly StageDesign _design;
    private readonly KitData _kit;
    private readonly DesignLibrary _library;
    private readonly IReadOnlyDictionary<string, EngineData> _engines;
    private readonly List<string> _problems;
    private readonly StageData _stage;

    // The kit's kinds of engine, each with the one that takes its place.
    private readonly List<(EngineData Before, EngineData After, int Count)> _kinds = [];

    // Diameters over the kit's.
    private readonly double _wide;

    // Heights over the base in the kit, and where they end up.
    private readonly List<(double From, double To)> _heights = [];

    private StageBuilder(StageDesign design, KitData kit, DesignLibrary library, IReadOnlyDictionary<string, EngineData> engines, List<string> problems) {

        _design = design;
        _kit = kit;
        _library = library;
        _engines = engines;
        _problems = problems;
        _stage = Copy(kit.Stage);
        _wide = design.Diameter / kit.Stage.Diameter;

    }

    // `hang` is how far the nozzle of the stage above reaches down into this one, with what it needs to keep clear.
    public static StageData Build(StageDesign design, KitData kit, DesignLibrary library, IReadOnlyDictionary<string, EngineData> engines, double hang, List<string> problems) {

        var builder = new StageBuilder(design, kit, library, engines, problems);

        builder.Run(hang);
        builder.DrawThrusters();

        return builder._stage;

    }

    public static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, DesignLibrary.Options), DesignLibrary.Options)!;

    // What the kit's stage is at its own size, as a design.
    public static StageDesign Standard(KitData kit) => new() {

        Id = kit.Stage.Id,
        Name = kit.Stage.Name,
        Kit = kit.Id,
        Diameter = kit.Stage.Diameter,
        Propellant = kit.Propellant,
        Engines = [.. kit.Stage.Engines.GroupBy(e => e.Engine).Select(g => new EngineChoice { Engine = g.Key, Count = g.Sum(e => e.Count) })],
        Options = [.. kit.Options.Select(o => o.Id)],

    };

    private void Run(double hang) {

        _stage.Id = _design.Id;
        _stage.Name = _design.Name;
        _stage.Outline = _kit.Id + ".json";

        var room = _kit.Depth * _wide;
        var standard = Standard(_kit);
        var same = !_kit.Plain && _design.Places.Count == 0 && Math.Abs(_wide - 1) < 1e-9 && Math.Abs(_design.Propellant - standard.Propellant) < 1 && standard.Options.TrueForAll(_design.Options.Contains) && hang <= room
            && _design.Engines.Select(e => (e.Engine, e.Count)).SequenceEqual(standard.Engines.Select(e => (e.Engine, e.Count)));

        // What hangs at the side of its neighbours fits them at one size only.
        if (same || _kit.Stage.Perch is not null) {

            return;

        }

        for (var i = 0; i < standard.Engines.Count; i++) {

            var before = _library.Engine(standard.Engines[i].Engine).Data;
            var choice = i < _design.Engines.Count ? _design.Engines[i] : new EngineChoice { Engine = before.Id, Count = 0 };

            _kinds.Add((before, _engines.GetValueOrDefault(choice.Engine) ?? before, choice.Count));

        }

        Fill();

        // The ring over a plain tank is only as long as the nozzle in it needs.
        MapHeights(Math.Max(hang - room, _kit.Plain ? -room * RingGive : 0));
        PlaceEngines();
        Weigh(standard);

        _stage.Length = Height(_kit.Stage.Length);
        _stage.Sink = Height(_kit.Stage.Sink);
        _stage.Diameter = _design.Diameter;
        _stage.NoseLength *= _wide;
        _stage.BlastOffset *= _wide;

        FitHull();
        FitParts();
        FitSystems();

    }

    // Loads the tanks with what the new engines burn, in the proportion they burn it.
    private void Fill() {

        var burning = _kinds.FindAll(k => k.Count > 0);

        if (burning.Count == 0) {

            _problems.Add($"{_design.Name} has no engines.");
            _stage.Tanks.FindAll(t => !t.Reserve && !t.Bottle).ForEach(t => t.Mass *= _design.Propellant / _kit.Propellant);

            return;

        }

        if (burning.Exists(k => k.After.Fuel != burning[0].After.Fuel)) {

            _problems.Add($"{_design.Name} has engines that use different fuels.");

        }

        var main = _stage.Tanks.FindAll(t => !t.Reserve && !t.Bottle);
        var old = _kinds[0].Before;
        var next = burning[0].After;

        double Load(string propellant) => main.Where(t => t.Propellant == propellant).Sum(t => t.Mass);

        var oxidizer = Load(old.Oxidizer);
        var fuel = Load(old.Fuel);
        var ratio = oxidizer / fuel * Mixture(_kinds.Select(k => (k.After, k.Count))) / Mixture(_kinds.Select(k => (k.Before, k.Count)));

        foreach (var tank in main) {

            var share = tank.Propellant == old.Oxidizer ? ratio / (1 + ratio) / oxidizer : 1 / (1 + ratio) / fuel;

            tank.Mass *= share * _design.Propellant;

        }

        string Now(string propellant) => propellant == old.Oxidizer ? next.Oxidizer : propellant == old.Fuel ? next.Fuel : propellant;

        foreach (var tank in _stage.Tanks) {

            tank.Propellant = Now(tank.Propellant);

        }

        foreach (var port in _stage.Rcs?.Ports ?? []) {

            port.Propellant = Now(port.Propellant);

        }

    }

    // Of all engines together, by what each burns.
    private static double Mixture(IEnumerable<(EngineData Engine, int Count)> engines) {

        var oxidizer = 0.0;
        var fuel = 0.0;

        foreach (var (engine, count) in engines) {

            var flow = count * engine.ThrustVacuum / engine.IspVacuum;

            oxidizer += flow * engine.MixtureRatio / (1 + engine.MixtureRatio);
            fuel += flow / (1 + engine.MixtureRatio);

        }

        return fuel > 0 ? oxidizer / fuel : 1;

    }

    // Whether an engine stands on its nozzle at the foot of the stage rather than hanging under it.
    private bool Stands(EngineData before) => _kit.Stage.Engines.Exists(m => m.Engine == before.Id && m.Y > before.Length * 0.8);

    private void MapHeights(double extra) {

        var tanks = _kit.Stage.Tanks.Zip(_stage.Tanks).Where(t => !t.First.Reserve && !t.First.Bottle).OrderBy(t => t.First.Bottom).ToList();
        var standing = _kinds.FindAll(k => Stands(k.Before) && k.Count > 0);
        var from = 0.0;
        var to = 0.0;

        void Step(double height, double scale) {

            to += (height - from) * scale;
            from = height;
            _heights.Add((from, to));

        }

        _heights.Add((0, 0));

        if (standing.Count > 0) {

            var before = standing.Max(k => k.Before.Length);

            Step(before, standing.Max(k => k.After.Length) / before);

        }

        foreach (var (before, after) in tanks) {

            // Beside one that is placed already.
            if (before.Top < from + 1e-6) {

                (after.Bottom, after.Top) = (Height(before.Bottom), Height(before.Top));

                continue;

            }

            if (before.Bottom > from + 1e-6) {

                Step(before.Bottom, _wide);

            }

            // Its foot may hang lower than where it can grow from, as a dome does into the stage under it.
            var tall = (before.Top - before.Bottom) * Volume(after) / Volume(before) / (_wide * _wide);

            Step(before.Top, Math.Max(tall + Height(before.Bottom) - to, 0.05) / (before.Top - from));
            after.Bottom = Height(before.Bottom);
            after.Top = Height(before.Top);

        }

        Step(_kit.Stage.Length, _wide + extra / (_kit.Stage.Length - from));

    }

    private double Volume(TankData tank) => tank.Mass / _library.Propellant(tank.Propellant).Density;

    // Where a height in the kit ends up.
    private double Height(double from) {

        if (from <= 0) {

            return from * _wide;

        }

        for (var i = 1; i < _heights.Count; i++) {

            if (from <= _heights[i].From) {

                return double.Lerp(_heights[i - 1].To, _heights[i].To, (from - _heights[i - 1].From) / (_heights[i].From - _heights[i - 1].From));

            }

        }

        return _heights[^1].To + (from - _heights[^1].From) * _wide;

    }

    private void PlaceEngines() {

        var mounts = new List<EngineMountData>();
        var changed = false;
        var reach = 0.0;

        foreach (var (before, after, count) in _kinds) {

            var old = _kit.Stage.Engines.FindAll(m => m.Engine == before.Id);
            var rise = Stands(before) ? after.Length - before.Length : 0;

            if (count == old.Sum(m => m.Count)) {

                var spread = Math.Max(_wide, after.ExitDiameter / before.ExitDiameter);

                foreach (var mount in old) {

                    mounts.Add(new EngineMountData { Engine = after.Id, Group = mount.Group, Count = mount.Count, RingRadius = mount.RingRadius * spread, PhaseDeg = mount.PhaseDeg, Y = mount.Y + rise, Push = mount.Push, Gimbal = mount.Gimbal });
                    reach = Math.Max(reach, mount.RingRadius * spread + after.ExitDiameter / 2);

                }

                continue;

            }

            changed = true;

            if (count == 0) {

                continue;

            }

            var rings = EngineLayout.Arrange(count, after.ExitDiameter, reach);
            var (placed, _) = EngineLayout.Mount(after.Id, rings, old.Max(m => m.Y) + rise, count < 20);

            // Groups are the stage's, so a second kind of engine gets names of its own.
            foreach (var mount in placed) {

                mount.Group = mounts.Count > 0 && mounts[0].Engine != after.Id ? $"{after.Id} {mount.Group}" : mount.Group;

            }

            mounts.AddRange(placed);
            reach = EngineLayout.Reach(rings, after.ExitDiameter);

        }

        // A kit whose own engines stand out past its hull may keep them there.
        var own = _kinds.Max(k => _kit.Stage.Engines.Where(m => m.Engine == k.Before.Id).Max(m => m.RingRadius) + k.Before.ExitDiameter / 2) / (_kit.Stage.Diameter / 2);

        if (reach > _design.Diameter / 2 * Math.Max(EngineLayout.Overhang, own) + 1e-6) {

            _problems.Add($"{_design.Name}'s engines are wider than its hull.");

        }

        _stage.Engines = mounts;
        _stage.EngineModes = changed ? EngineLayout.Modes(mounts) : _stage.EngineModes;
        _stage.Trouble = [];

        foreach (var mount in mounts) {

            if (Odds(mount) is { } odds) {

                _stage.Trouble[mount.Group] = odds;

            }

        }

    }

    // An engine is as likely to fail here as on the rocket it comes off.
    private TroubleData? Odds(EngineMountData mount) => _kit.Stage.Engines.Exists(m => m.Engine == mount.Engine)
        ? _kit.Stage.Trouble.GetValueOrDefault(mount.Group) ?? _kit.Stage.Trouble.Values.LastOrDefault()
        : _library.Engines.Find(e => e.Data.Id == mount.Engine)?.Trouble ?? _kit.Stage.Trouble.Values.LastOrDefault();

    private void Weigh(StageDesign standard) {

        double Volumes(StageData stage) => stage.Tanks.Where(t => !t.Reserve && !t.Bottle).Sum(Volume);

        var before = _kinds.Zip(standard.Engines).Sum(k => k.First.Before.Mass * k.Second.Count);
        var after = _kinds.Sum(k => k.After.Mass * k.Count);
        var structure = _kit.Stage.DryMass - before - _kit.Options.Sum(o => o.Mass);
        var bare = structure * double.Lerp(_wide * _wide, Volumes(_stage) / Volumes(_kit.Stage), TankShare);

        // Legs and fins carry the stage, so they weigh with it.
        var carried = _kit.Options.Where(o => _design.Options.Contains(o.Id)).Sum(o => o.Mass * Times(o.Id)) * (bare + after) / (structure + before);

        _stage.DryMass = bare + after + carried;
        _stage.DryCenter = _stage.DryCenter is { } center ? Height(center) : null;

        foreach (var tank in _stage.Tanks) {

            if (!tank.Reserve && !tank.Bottle) {

                tank.Diameter *= _wide;

                continue;

            }

            // As much for each kilogram it turns or lands, in a tank as wide as that takes.
            var more = _stage.DryMass / _kit.Stage.DryMass;
            var (bottom, top) = (Height(tank.Bottom), Height(tank.Top));

            tank.Mass *= more;
            tank.Diameter *= Math.Sqrt(more * (tank.Top - tank.Bottom) / (top - bottom));
            (tank.Bottom, tank.Top) = (bottom, top);

        }

    }

    private void FitHull() {

        if (_stage.Model is { } model) {

            _stage.Hull = [new HullPieceData { Model = model }];
            _stage.Model = null;

        }

        foreach (var piece in _stage.Hull) {

            var y = piece.Y;

            piece.Y = Height(y);

            if (piece.Shape is not null) {

                piece.Length = Height(y + piece.Length) - piece.Y;
                piece.Foot *= _wide;
                piece.Head *= _wide;
                piece.Finish = _design.Finish.Length > 0 ? _design.Finish : piece.Finish;

                continue;

            }

            piece.Wide = _wide;
            piece.From = [.. _heights.Select(h => h.From - y)];
            piece.To = [.. _heights.Select(h => h.To - piece.Y)];

        }

    }

    private void FitParts() {

        _stage.Parts.RemoveAll(p => p.Option is { } option && !_design.Options.Contains(option));

        foreach (var set in _stage.Parts.GroupBy(p => p.Option ?? p.Id).ToList()) {

            var placed = PlaceOf(set.First().Option);

            // Whatever belongs together keeps its shape about the place where it is fixed to the hull.
            var anchor = set.Min(p => p.Y);
            var y = placed is null ? Height(anchor) : placed.Height * _stage.Length;
            var hull = _kit.Stage.Diameter / 2;
            var size = _wide;

            if (set.FirstOrDefault(p => p.Foot is not null) is { } leg) {

                size = Math.Max(size, ((placed is null ? Height(leg.Y) : y + (leg.Y - anchor) * _wide) + FootRoom) / Drop(leg));

            }

            foreach (var part in placed is null ? [.. set] : Spread(set, placed)) {

                part.RingRadius = hull * _wide + (part.RingRadius - hull) * size;
                part.Y = y + (part.Y - anchor) * size;
                Resize(part, size);

            }

        }

    }

    // legs or fins, whichever kit they are of.
    public static string Sort(string option) => option.Split('/')[^1];

    private PlaceDesign? PlaceOf(string? option) => option is null ? null : _design.Places.GetValueOrDefault(Sort(option));

    // As many as the player asks for, from where the first was put; a kit may have written two halves of one ring.
    private List<PartData> Spread(IEnumerable<PartData> set, PlaceDesign placed) {

        var first = set.First().PhaseDeg;
        var kept = set.DistinctBy(p => p.Model).ToList();

        _stage.Parts.RemoveAll(p => set.Contains(p) && !kept.Contains(p));

        foreach (var part in kept) {

            (part.PhaseDeg, part.Count) = (part.PhaseDeg - first + placed.TurnDeg, placed.Count);

        }

        return kept;

    }

    // Legs or fins there are, over those the kit has.
    private double Times(string option) => PlaceOf(option) is { } placed ? placed.Count / (double)Ring(_kit.Stage.Parts.Where(p => p.Option == option)) : 1;

    // How many of a set there are round the stage.
    public static int Ring(IEnumerable<PartData> set) => set.GroupBy(p => p.Model).Max(g => g.Sum(p => p.Count));

    // Metres a leg's foot goes below its hinge.
    private static double Drop(PartData leg) {

        var turn = leg.Motions[0].AngleDeg * Math.PI / 180;

        return leg.Foot!.Point[0] * Math.Sin(turn) - leg.Foot.Point[1] * Math.Cos(turn);

    }

    // A part made another size, with everything measured on it.
    public static void Resize(PartData part, double size) {

        part.Scale *= size;
        part.Mass *= size * size;
        part.CenterOfMass = Times(part.CenterOfMass, size);

        foreach (var motion in part.Motions) {

            motion.Pivot = Times(motion.Pivot, size);
            motion.Slide = Times(motion.Slide, size);
            motion.TargetPoint = Times(motion.TargetPoint, size);
            motion.Reach *= size;

        }

        if (part.Surface is { } surface) {

            surface.Area *= size * size;
            surface.Center = Times(surface.Center, size);
            surface.Tips = [.. surface.Tips.Select(t => Times(t, size))];

        }

        if (part.Parachute is { } parachute) {

            parachute.Area *= size * size;
            parachute.Lines *= size;
            parachute.RiserLength *= size;
            parachute.Anchor = Times(parachute.Anchor, size);

        }

        if (part.Foot is { } foot) {

            foot.Point = Times(foot.Point, size);
            foot.Radius *= size;

        }

        if (part.Body is { } body) {

            body.Length *= size;
            body.Diameter *= size;
            body.NoseLength *= size;

        }

    }

    private static double[] Times(double[] values, double by) => [.. values.Select(v => v * by)];

    private void FitSystems() {

        double[] Place(double[] at) => [at[0] * _wide, Height(at[1]), at[2] * _wide];

        foreach (var port in _stage.Rcs?.Ports ?? []) {

            port.Position = Place(port.Position);
            port.Diameter *= _wide;

        }

        if (_design.Places.GetValueOrDefault(Thrusters) is { } placed) {

            PlaceThrusters(placed);

        }

        if (_stage.Catch is { } caught) {

            caught.Height = Height(caught.Height);
            caught.CloseBelow = Height(caught.CloseBelow);

        }

        if (_stage.Camera is { } camera) {

            camera.Position = Place(camera.Position);
            camera.Target = Place(camera.Target);

        }

        foreach (var wall in (ReadOnlySpan<WallData>)[_stage.Thermal.Tiles, _stage.Thermal.Skin, _stage.Thermal.Nose]) {

            wall.Radius *= _wide;

        }

    }

    // Pods where the player has them, in place of the kit's; a stage without any gas gets a bottle of it.
    private void PlaceThrusters(PlaceDesign placed) {

        var rcs = _stage.Rcs ??= new RcsData();
        var like = rcs.Ports.Find(p => p.Kind == "steer");
        var height = placed.Height * _stage.Length;

        if (like is null && placed.Count > 0) {

            like = new PortData { Propellant = "N2", Reserve = true, Diameter = (_kit.Role == "upper" ? UpperThroat : LowerThroat) * _design.Diameter };

            var mass = _stage.DryMass * GasShare;

            _stage.Tanks.Add(new TankData { Propellant = like.Propellant, Mass = mass, Bottom = height, Top = height + 1, Diameter = Math.Sqrt(mass / _library.Propellant(like.Propellant).Density * 4 / Math.PI), Bottle = true });

        } else if (placed.Count > 0 && _stage.Tanks.Find(t => t.Bottle && t.Propellant == like!.Propellant) is { } bottle) {

            bottle.Mass *= MovedGas;

        }

        rcs.Drawn = true;
        rcs.Ports.RemoveAll(p => p.Kind == "steer");

        for (var i = 0; i < placed.Count; i++) {

            var turn = (placed.TurnDeg + 360.0 * i / placed.Count) * Math.PI / 180;
            var at = VehicleDefinition.OnRing(_design.Diameter / 2 + like!.Diameter, turn, height);

            foreach (var way in PodWays) {

                var out_ = VehicleDefinition.AboutAxis(turn) * VehicleDefinition.Vector(way, "Pod");

                rcs.Ports.Add(new PortData { Propellant = like.Propellant, Reserve = like.Reserve, Diameter = like.Diameter, Position = [at.X, at.Y, at.Z], Direction = [out_.X, out_.Y, out_.Z], Mirror = false });

            }

        }

    }

    // A pod for all the thrusters at one place.
    private void DrawThrusters() {

        if (_stage.Rcs is not { Drawn: true } rcs) {

            return;

        }

        foreach (var pod in rcs.Ports.Where(p => p.Kind == "steer").GroupBy(p => (p.Position[0], p.Position[1], p.Position[2])).ToList()) {

            var (x, y, z) = pod.Key;
            var turn = Math.Atan2(-z, x);
            var back = VehicleDefinition.AboutAxis(-turn);

            // Rounded, so that pods alike share one model.
            double[] Own(double[] way) {

                var own = back * VehicleDefinition.Vector(way, "Pod");

                return [Math.Round(own.X, 3) + 0.0, Math.Round(own.Y, 3) + 0.0, Math.Round(own.Z, 3) + 0.0];

            }

            _stage.Parts.Add(new PartData {

                Id = Thrusters,
                RingRadius = Math.Sqrt(x * x + z * z),
                PhaseDeg = turn * 180 / Math.PI,
                Y = y,

                Shape = new HullPieceData {

                    Shape = Thrusters,
                    Finish = _design.Finish.Length > 0 ? _design.Finish : _kit.Finish,
                    Ports = [.. pod.Select(p => new PortData { Diameter = Math.Round(p.Diameter, 4), Direction = Own(p.Direction) })],

                },

            });

        }

    }

}
