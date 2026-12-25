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

    private const int MostEngines = 45;
    private const int MostStages = 5;

    private static readonly string[] Fairings = ["None", "Standard", "Long"];
    private static readonly string[] FairingIds = ["", "standard", "long"];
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

                (_unit, _row, _inRows) = (i, 0, false);

            }

        }

        var stage = count - _unit;

        BeginRows(PageX, 170);

        if (stage == count) {

            DrawCargoRows(design);

        } else if (stage < 0) {

            DrawSideRows(design);

        } else {

            DrawStageRows(design.Stages[stage], stage);

        }

        DrawFigures();
        DrawProblems();

        var leave = Walk(ref _unit, _units.Count);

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
            Prompt("Del", "Remove stage");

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

        } else if (Answered(rename, GlfwKey.R, PromptLine)) {

            _typing = design.Name;

        } else if (Answered(rename + 1, GlfwKey.M, PromptLine)) {

            Turn(HangarPage.Mission);

        } else if (leave || Hit(rename + 2, PromptLine)) {

            Turn(HangarPage.Choice);

        }

    }

    private void PromptName() {

        Prompt("Enter", "Done");
        Prompt("Esc", "Keep the old name");
        PlacePrompts(PromptLine);

    }

    // The whole stack to scale, the chosen part of it bright, and the places to choose from beside it.
    private void DrawStack(VehicleDefinition vehicle, VehicleDesign design) {

        var count = design.Stages.Count;
        var art = _art.For(vehicle);
        var crown = vehicle.CrownOn(vehicle.Stages.Length - 1);
        var tall = crown?.Top ?? vehicle.Stages[^1].Top;
        var wide = vehicle.Stages.Max(s => Math.Abs(Beside(vehicle, s.Index)) + s.Radius) * 2;
        var scale = Math.Min(Math.Min(StackHeight / tall, StackWidth / wide), StackWidest);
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

    private void DrawStageRows(StageDesign design, int stage) {

        var library = Shed.Library;
        var kit = library.Kit(design.Kit);
        var kits = library.Kits.FindAll(k => stage < 0 ? k.Role != "upper" && k.Beside is null : k.Role == (stage == 0 ? "booster" : "upper"));

        if (Choose("Type", [.. kits.Select(k => k.Name)], kits.IndexOf(kit)) is { } type) {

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

        if (Slide("Diameter", design.Diameter, 1, 12, 0.1, "m", "0.00") is { } diameter) {

            Remake(v => StageOf(v, stage).Diameter = diameter);

        }

        if (Slide("Propellant", design.Propellant / 1000, 1, 6000, 1, "t", design.Propellant < 100_000 ? "N1" : "N0", ratio: true) is { } propellant) {

            Remake(v => StageOf(v, stage).Propellant = propellant * 1000);

        }

        for (var k = 0; k < design.Engines.Count; k++) {

            DrawEngineRows(design, stage, k);

        }

        foreach (var option in kit.Options) {

            if (Switch(option.Name, design.Options.Contains(option.Id)) is { } wanted) {

                Remake(v => {

                    var options = StageOf(v, stage).Options;

                    options.Remove(option.Id);

                    if (wanted) {

                        options.Add(option.Id);

                    }

                });

            }

        }

        DrawStageFigures(stage < 0 ? 0 : stage + (Shed.Vehicle.Side?.Count ?? 0));

    }

    // Some stages carry engines of two kinds, those round the edge after those in the middle.
    private void DrawEngineRows(StageDesign design, int stage, int kind) {

        var choice = design.Engines[kind];
        var names = new List<(string Id, string Name)>([.. Shed.Vehicle.Engines.Select(e => (e.Id, e.Name)), .. Shed.Library.Engines.Select(e => (e.Data.Id, e.Data.Name))]);

        if (Slide(kind == 0 ? "Engines" : "Outer engines", choice.Count, kind == 0 ? 1 : 0, MostEngines, 1, "") is { } count) {

            Remake(v => StageOf(v, stage).Engines[kind].Count = (int)count);

        }

        if (choice.Count == 0) {

            return;

        }

        if (Choose("Kind", [.. names.Select(n => n.Name)], names.FindIndex(n => n.Id == choice.Engine)) is { } engine) {

            Remake(v => StageOf(v, stage).Engines[kind].Engine = names[engine].Id);

        }

        if (Open("Change this engine")) {

            (_engineStage, _engineKind) = (stage, kind);
            Turn(HangarPage.Engine);

        }

    }

    private void DrawCargoRows(VehicleDesign design) {

        var library = Shed.Library;
        var cargo = design.Cargo ?? new CargoDesign();
        var payloads = library.Payloads;

        if (Choose("Payload", ["None", .. payloads.Select(p => p.Name)], payloads.FindIndex(p => p.Id == cargo.Payload) + 1) is { } payload) {

            Remake(v => {

                v.Cargo ??= new CargoDesign();
                v.Cargo.Payload = payload == 0 ? "" : payloads[payload - 1].Id;
                v.Cargo.Mass = payload == 0 ? 0 : v.Cargo.Mass > 0 ? v.Cargo.Mass : payloads[payload - 1].Mass;

            });

        }

        if (cargo.Payload.Length > 0 && Slide("Weight", cargo.Mass / 1000, 0.1, 250, 0.1, "t", "N1", ratio: true) is { } mass) {

            Remake(v => v.Cargo!.Mass = mass * 1000);

        }

        // A stage with a nose of its own carries everything behind it.
        if (library.Kit(design.Stages[^1].Kit).Capped) {

            return;

        }

        if (Choose("Fairing", Fairings, Array.IndexOf(FairingIds, cargo.Fairing)) is { } fairing) {

            Remake(v => (v.Cargo ??= new CargoDesign()).Fairing = FairingIds[fairing]);

        }

        if (cargo.Fairing.Length > 0 && Slide("Fairing width", cargo.FairingDiameter, 2, 12, 0.1, "m", "0.00") is { } width) {

            Remake(v => v.Cargo!.FairingDiameter = width);

        }

    }

    private void DrawSideRows(VehicleDesign design) {

        if (Slide("Boosters", design.Side?.Count ?? 0, 0, 8, 1, "", zero: "None") is { } count) {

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

                v.Side.Count = (int)count;

            });

        } else if (design.Side is { } side) {

            DrawStageRows(side.Stage, -1);

        }

    }

    // What the chosen stage does for the whole.
    private void DrawStageFigures(int index) {

        if (Shed.Figures is not { } figures || index >= figures.Stages.Count) {

            return;

        }

        var stage = figures.Stages[index];

        Span<char> text = stackalloc char[64];

        text.TryWrite(CultureInfo.InvariantCulture, $"{stage.Dry / 1000:N1} t empty    burns {stage.Burn:N0} s    adds {stage.Speed / 1000:N1} km/s", out var length);
        _ui.Text(_rowsX, _rowsY + _rows * RowHeight + 8, 15, text[..length], UiColor.White.Fade(0.6));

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
        (_unit, _row, _inRows) = (Shed.Vehicle.Stages.Count - place, 0, true);

    }

}
