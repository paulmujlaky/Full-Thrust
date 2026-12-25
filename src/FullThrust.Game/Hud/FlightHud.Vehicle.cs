using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The hangar's page for building a vehicle, stage by stage.
public sealed partial class FlightHud {

    // The stack as drawn: its middle, its foot, and the most it may take up.
    private const double StackX = 180;
    private const double StackFoot = 750;
    private const double StackHeight = 570;
    private const double StackWidth = 200;
    private const double StackWidest = 14;

    private const double UnitX = 320;

    // A stage's tank, and its foot from below: pixels to the edge of a hull of the usual width, and the most there is room for.
    private const double TankHeight = 236;
    private const double TankAcross = 58;
    private const double FootX = PageX + 285;
    private const double FootRadius = 86;
    private const double FootWidest = 112;

    // The fairing with what is in it, and the most it may take up.
    private const double CargoX = PageX + 95;
    private const double CargoFoot = 480;
    private const double CargoHeight = 250;
    private const double CargoWidth = 170;

    private const int MostEngines = 45;
    private const int MostStages = 5;

    private static readonly string[] Fairings = ["None", "Standard", "Long"];
    private static readonly string[] FairingIds = ["", "standard", "long"];
    private static readonly string[] SideCounts = ["None", "1", "2", "3", "4", "5", "6", "7", "8"];
    private static readonly string[] Ordinals = ["First stage", "Second stage", "Third stage", "Fourth stage", "Fifth stage"];

    // What can be chosen, from the top of the stack down: its name, where that is written, and where on the drawing it is. The load comes first and the boosters at the side last.
    private readonly List<(string Name, double Y, double Tip)> _units = [];

    private void DrawVehiclePage() {

        var design = Shed.Vehicle;
        var count = design.Stages.Count;

        if (Heading(Margin, 96, design.Name) is { } name) {

            Remake(v => v.Name = name);
            design = Shed.Vehicle;

        }

        if (Shed.Drawn is { } drawn) {

            DrawStack(drawn, design);

        }

        _unit = Math.Clamp(_unit, 0, Math.Max(_units.Count - 1, 0));

        for (var i = 0; i < _units.Count; i++) {

            var (unit, y, tip) = _units[i];

            // Nothing is there yet to be drawn.
            var none = i == 0 && design.Cargo is not { Payload.Length: > 0 } and not { Fairing.Length: > 0 } || i > count && design.Side is null;

            if (!none) {

                _ui.Line(StackX + StackWidth / 2 + 8, tip, UnitX - 12, y - 6, 1, UiColor.White.Fade(i == _unit ? 0.6 : 0.2));

            }

            if (Place(UnitX, y, 140, unit, "", i == _unit, add: none)) {

                (_unit, _item, _inside, _engineKind) = (i, 0, false, 0);

            }

        }

        var stage = count - _unit;

        BeginItems();

        if (stage == count) {

            EditCargo(design);

        } else if (stage < 0) {

            EditSides(design);

        } else {

            EditStage(design.Stages[stage], stage, 170);

        }

        DrawFigures();
        DrawProblems();

        var leave = Walk(ref _unit, _units.Count);

        _engineKind = stage == count - _unit ? _engineKind : 0;

        if (_typing is not null) {

            PromptName();

            return;

        }

        var add = -1;
        var remove = -1;

        if (count < MostStages) {

            add = _prompts;
            Prompt("A", "Add stage");

        }

        if (stage >= 0 && stage < count && count > 1) {

            remove = _prompts;
            Prompt("Del", "Remove");

        }

        var engine = -1;

        if (stage < count && (stage >= 0 || design.Side is not null)) {

            engine = _prompts;
            Prompt("E", "Engine");

        }

        var rename = _prompts;

        Prompt("R", "Rename");
        Prompt("M", "Mission");
        Prompt("Esc", "Back");
        PlacePrompts(PromptLine);

        if (add >= 0 && Answered(add, GlfwKey.A, PromptLine)) {

            AddStage(stage >= 0 && stage < count ? stage + 1 : count);

        } else if (remove >= 0 && Answered(remove, GlfwKey.Delete, PromptLine)) {

            Remake(v => {

                v.Stages.RemoveAt(stage);
                Rename(v);

            });

            Shed.Suit();

        } else if (engine >= 0 && Answered(engine, GlfwKey.E, PromptLine)) {

            _engineStage = stage;
            Turn(HangarPage.Engine);

        } else if (Answered(rename, GlfwKey.R, PromptLine)) {

            _typing = design.Name;

        } else if (Answered(rename + 1, GlfwKey.M, PromptLine)) {

            Turn(HangarPage.Mission);

        } else if (leave || Hit(rename + 2, PromptLine)) {

            Turn(HangarPage.Choice);

        }

    }

    private void PromptName() {

        Prompt("Enter", "Save name");
        Prompt("Esc", "Cancel");
        PlacePrompts(PromptLine);

    }

    // The whole stack to scale, the chosen part of it bright, and the places to choose from beside it.
    private void DrawStack(VehicleDefinition vehicle, VehicleDesign design) {

        var count = design.Stages.Count;
        var art = _art.For(vehicle);
        var crown = vehicle.CrownOn(vehicle.Stages.Length - 1);
        var tall = Tall(vehicle);
        var scale = Math.Min(Math.Min(StackHeight / tall, StackWidth / Wide(vehicle)), StackWidest);
        var sides = vehicle.Stages.Length - count;
        var look = (0.0, 0.0);

        _units.Clear();

        var chosen = count - _unit;

        _units.Add(("Payload", 0, StackFoot - (crown is { } top ? (top.Foot + top.Top) / 2 : tall) * scale));

        if (crown is { } load) {

            DrawCrown(load, StackX, StackFoot, scale, 1.3, UiColor.White.Fade(chosen == count ? 1 : 0.5));

        }

        look = chosen == count ? (crown?.Foot - 1 ?? tall - 6, tall) : look;

        for (var s = vehicle.Stages.Length - 1; s >= 0; s--) {

            var stage = vehicle.Stages[s];
            var place = stage.Side ? -1 : s - sides;
            var bright = place == chosen;
            var x = StackX + Beside(vehicle, s) * scale;
            var color = UiColor.White.Fade(bright ? 1 : 0.5);

            DrawStage(art[s], x, StackFoot - stage.Base * scale, scale, 1.3, color);

            foreach (var t in stage.Tanks) {

                var tank = vehicle.Tanks[t];

                if (tank.Bottle) {

                    continue;

                }

                var half = tank.Radius * TankWidth * scale;

                _ui.Rect(x - half, StackFoot - (tank.Top - Seam) * scale, half * 2, (tank.Top - tank.Bottom - Seam * 2) * scale, color.Fade(bright ? 1 : 0.5));

            }

            // The drawing itself can be chosen from as well.
            if (Clicked(x - stage.Radius * scale - 6, StackFoot - stage.Top * scale, stage.Radius * 2 * scale + 12, stage.Data.Length * scale)) {

                (_unit, _item, _inside, _engineKind) = (count - place, 0, false, 0);

            }

            // Beside the first stage, so that their names do not meet.
            if (place >= 0) {

                _units.Add((design.Stages[place].Name, 0, StackFoot - (stage.Base + stage.Data.Length * (place == 0 && sides > 0 ? 0.65 : 0.5)) * scale));

            }

            look = bright ? (stage.Base, stage.Top) : look;

        }

        if (Shed.Library.Kit(design.Stages[0].Kit).Role == "booster") {

            _units.Add(("Side boosters", 0, StackFoot - (sides > 0 ? vehicle.Stages[0].Data.Length * 0.25 : 0) * scale));

        }

        // Names keep clear of each other, from the foot of the stack up.
        var last = StackFoot + 30;

        for (var i = _units.Count - 1; i >= 0; i--) {

            var y = Math.Min(_units[i].Tip + 6, last - LineStep);

            _units[i] = _units[i] with { Y = y };
            last = y;

        }

        _session.Look = look;

    }

    // Stages chosen by their place in the design, with -1 for the boosters at the side.
    private static StageDesign StageOf(VehicleDesign vehicle, int stage) => stage < 0 ? vehicle.Side!.Stage : vehicle.Stages[stage];

    // One stage: its tank, its foot with the engines, and what it carries besides.
    private void EditStage(StageDesign design, int stage, double y) {

        var library = Shed.Library;
        var kit = library.Kit(design.Kit);
        var kits = library.Kits.FindAll(k => stage < 0 ? k.Role != "upper" && k.Beside is null : k.Role == (stage == 0 ? "booster" : "upper"));

        if (Tabs(PageX, y, [.. kits.Select(k => k.Name)], kits.IndexOf(kit)) is { } type) {

            Remake(v => {

                var old = StageOf(v, stage);
                var fresh = StageBuilder.Standard(kits[type]);

                (fresh.Id, fresh.Name) = (old.Id, old.Name);

                if (stage < 0) {

                    v.Side!.Stage = fresh;

                } else {

                    v.Stages[stage] = fresh;

                }

            });

            Shed.Suit();

            return;

        }

        y += 42;

        if (Level(PageX, y, TankAcross, TankHeight, design.Propellant / 1000, new Limits(1, 6000, 1, Ratio: true), "t", design.Propellant < 100_000 ? "N1" : "N0") is { } propellant) {

            Remake(v => StageOf(v, stage).Propellant = propellant * 1000);

        }

        var usual = kit.Stage.Diameter;
        var radius = Math.Min(FootRadius * design.Diameter / usual, FootWidest);
        var middle = y + FootWidest;
        var index = stage < 0 ? 0 : stage + (Shed.Vehicle.Side?.Count ?? 0);

        DrawFoot(design, index, middle, radius);

        if (Width(FootX, y + TankHeight + 8, radius, design.Diameter, new Limits(1, 12, 0.1), Metres(design.Diameter)) is { } diameter) {

            Remake(v => StageOf(v, stage).Diameter = diameter);

        }

        y += TankHeight + 76;

        for (var k = 0; k < design.Engines.Count; k++) {

            EditEngines(design, stage, k, y + k * LineStep);

        }

        y += design.Engines.Count * LineStep + 14;

        var pen = PageX;

        foreach (var option in kit.Options) {

            if (Chip(ref pen, y, option.Name, design.Options.Contains(option.Id)) is { } wanted) {

                Remake(v => {

                    var options = StageOf(v, stage).Options;

                    options.Remove(option.Id);

                    if (wanted) {

                        options.Add(option.Id);

                    }

                });

            }

        }

        DrawStageFigures(index, y + (kit.Options.Count > 0 ? 56 : 10));

    }

    private static string Metres(double value) => Measured(value, "m", "N2", 5);

    private static string Measured(double value, string unit, string format, int room) => new(Written(stackalloc char[24], value, unit, format, null, room));

    // The hull from below with its engines in place, those of the outer kind fainter.
    private void DrawFoot(StageDesign design, int stage, double y, double radius) {

        _ui.Ring(FootX, y, radius, 1.4, UiColor.White.Fade(0.7));

        if (Shed.Drawn is not { } vehicle || stage >= vehicle.Stages.Length) {

            return;

        }

        var engines = vehicle.Stages[stage].Engines;
        var axis = vehicle.Stages[stage].Axis;
        var scale = radius / vehicle.Stages[stage].Radius;
        var inner = design.Engines.Count > 1 ? design.Engines[0].Count : engines.Length;

        for (var i = 0; i < engines.Length; i++) {

            var slot = vehicle.Engines[engines[i]];
            var nozzle = Math.Min(slot.Engine.Data.ExitDiameter / 2, Spacing(vehicle, engines, engines[i]) * 0.47) * scale;
            var (x, down) = (FootX + (slot.Position.Z - axis.Z) * scale, y - (slot.Position.X - axis.X) * scale);

            _ui.Circle(x, down, nozzle, UiColor.Black);
            _ui.Circle(x, down, nozzle, UiColor.White.Fade(0.16));
            _ui.Ring(x, down, nozzle, 1.4, UiColor.White.Fade(i < inner ? 1 : 0.6));

        }

    }

    // How many engines of one kind and which; some stages carry two kinds, those round the edge after those in the middle.
    private void EditEngines(StageDesign design, int stage, int kind, double y) {

        var choice = design.Engines[kind];
        var names = new List<(string Id, string Name)>([.. Shed.Vehicle.Engines.Select(e => (e.Id, e.Name)), .. Shed.Library.Engines.Select(e => (e.Data.Id, e.Data.Name))]);
        var x = PageX - ArrowGap;
        var first = _items;

        if (Word(ref x, y, choice.Count, new Limits(kind == 0 ? 1 : 0, MostEngines, 1), zero: "No") is { } count) {

            Remake(v => StageOf(v, stage).Engines[kind].Count = (int)count);

        }

        if (choice.Count == 0) {

            Say(ref x, y, "outer engines");

        } else {

            Say(ref x, y, "×");

            if (Word(ref x, y, [.. names.Select(n => n.Name)], names.FindIndex(n => n.Id == choice.Engine)) is { } engine) {

                Remake(v => StageOf(v, stage).Engines[kind].Engine = names[engine].Id);

            }

        }

        // The one that is worked on is the one to open.
        _engineKind = _inside && _item >= first && _item < _items ? kind : _engineKind;

    }

    // The load in its fairing.
    private void EditCargo(VehicleDesign design) {

        var library = Shed.Library;
        var cargo = design.Cargo ?? new CargoDesign();
        var payloads = library.Payloads;

        if (Tabs(PageX, 170, ["No payload", .. payloads.Select(p => p.Name)], payloads.FindIndex(p => p.Id == cargo.Payload) + 1) is { } payload) {

            Remake(v => {

                v.Cargo ??= new CargoDesign();
                v.Cargo.Payload = payload == 0 ? "" : payloads[payload - 1].Id;
                v.Cargo.Mass = payload == 0 ? 0 : v.Cargo.Mass > 0 ? v.Cargo.Mass : payloads[payload - 1].Mass;

            });

        }

        // A stage with a nose of its own carries everything behind it.
        var bare = !library.Kit(design.Stages[^1].Kit).Capped;

        if (cargo.Payload.Length > 0 && Dial(bare ? PageX + 285 : PageX + DialRadius, bare ? 350 : 250, "Payload mass", cargo.Mass / 1000, new Limits(0.1, 250, 0.1, Ratio: true), "t", cargo.Mass < 100_000 ? "0.0" : "N0") is { } mass) {

            Remake(v => v.Cargo!.Mass = mass * 1000);

        }

        if (!bare) {

            return;

        }

        if (Shed.Drawn is { } vehicle && vehicle.CrownOn(vehicle.Stages.Length - 1) is { NoseLength: > 0 } crown) {

            var scale = Math.Min(CargoHeight / (crown.Top - crown.Foot), CargoWidth / (crown.Radius * 2));

            DrawCrown(crown, CargoX, CargoFoot + crown.Foot * scale, scale, 1.4, UiColor.White.Fade(0.8));

            if (Array.Find(vehicle.Parts, p => p.Data is { Payload: true, Body: not null }) is { } load) {

                var (wide, tall) = (load.Data.Body!.Diameter * scale, load.Data.Body.Length * scale);

                _ui.Rect(CargoX - wide / 2, CargoFoot - (load.Position.Y - crown.Foot) * scale - tall, wide, tall, UiColor.White.Fade(0.5), 4);

            }

            if (Width(CargoX, CargoFoot + 22, crown.Radius * scale, cargo.FairingDiameter, new Limits(2, 12, 0.1), Metres(cargo.FairingDiameter)) is { } width) {

                Remake(v => v.Cargo!.FairingDiameter = width);

            }

        }

        Caption(PageX, 568, "Fairing");

        if (Tabs(PageX, 594, Fairings, Array.IndexOf(FairingIds, cargo.Fairing)) is { } fairing) {

            Remake(v => (v.Cargo ??= new CargoDesign()).Fairing = FairingIds[fairing]);

        }

    }

    private void EditSides(VehicleDesign design) {

        if (Tabs(PageX, 170, SideCounts, design.Side?.Count ?? 0) is { } count) {

            Remake(v => {

                if (count < 1) {

                    v.Side = null;

                    return;

                }

                if (v.Side is null) {

                    var kit = Shed.Library.Kit(v.Stages[0].Kit);
                    var stage = StageBuilder.Standard(Shed.Library.Kit(kit.Beside ?? kit.Id));

                    (stage.Id, stage.Name) = ("side", "Side booster");
                    v.Side = new SideDesign { Stage = stage };

                }

                v.Side.Count = count;

            });

        } else if (design.Side is { } side) {

            EditStage(side.Stage, -1, 214);

        }

    }

    // What the chosen stage does for the whole.
    private void DrawStageFigures(int index, double y) {

        if (Shed.Figures is not { } figures || index >= figures.Stages.Count) {

            return;

        }

        var stage = figures.Stages[index];

        Reading(PageX, y, "Dry mass", stage.Dry / 1000, "t", 5, "N1");
        Reading(PageX + 130, y, "Burn time", stage.Burn, "s", 3);
        Reading(PageX + 260, y, "Delta-v", stage.Speed / 1000, "km/s", 4, "N1");

    }

    // Stages are named by their place, unless they have a name of their own.
    private static void Rename(VehicleDesign vehicle) {

        for (var i = 0; i < vehicle.Stages.Count; i++) {

            if (Ordinals.Contains(vehicle.Stages[i].Name)) {

                vehicle.Stages[i].Name = Ordinals[i];

            }

        }

    }

    // A new one on top of another and as wide, or under it if that ends in a nose.
    private void AddStage(int place) {

        place -= place > 1 && Shed.Library.Kit(Shed.Vehicle.Stages[place - 1].Kit).Capped ? 1 : 0;

        Remake(v => {

            var stage = StageBuilder.Standard(Shed.Library.Kits.Find(k => k.Role == "upper" && !k.Capped)!);
            var n = v.Stages.Count + 1;

            while (v.Stages.Exists(s => s.Id == $"stage-{n}")) {

                n++;

            }

            (stage.Id, stage.Name, stage.Diameter) = ($"stage-{n}", Ordinals[0], v.Stages[Math.Max(place - 1, 0)].Diameter);
            v.Stages.Insert(place, stage);
            Rename(v);

        });

        // The new stage is the one to go on with.
        (_unit, _item, _inside, _engineKind) = (Shed.Vehicle.Stages.Count - place, 0, true, 0);

    }

}
