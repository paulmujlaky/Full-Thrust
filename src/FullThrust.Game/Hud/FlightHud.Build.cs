using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Where rockets are built: the shelf of parts at the left, the rocket in the open, and at the right what is chosen on it.
public sealed partial class FlightHud {

    // How far the shelf puts the rocket off the middle of the screen, as a share of half of it.
    public const double BuildAside = 0.07;

    private const double ShelfWidth = 296;
    private const double ShelfEnd = Edge + ShelfWidth + 24;
    private const double ShelfTop = 176;
    private const double PartGap = 12;
    private const double PartHeight = 116;
    private const double PictureShare = (double)PartPictures.Height / PartPictures.Width;
    // Of the list of rockets: a row, and a heading with the room over it.
    private const double OpenHeight = 42;
    private const double OpenHead = 66;

    private const double SideWidth = 230;
    private const double FactHeight = 28;

    // Pixels from a place that draws a part in, and how much further one has to go to leave it again.
    private const double SnapReach = 130;
    private const double SnapHold = 0.6;

    // Pixels the mouse moves before it carries a part off rather than choosing it.
    private const double CarryReach = 8;

    private const int LongestName = 24;

    private static readonly (string Name, PartKind[] Kinds)[] Shelves = [("Engines", [PartKind.Engine]), ("Tanks", [PartKind.Tank]), ("Boosters", [PartKind.Booster]), ("Gear", [PartKind.Gear]), ("Cargo", [PartKind.Payload, PartKind.Fairing])];

    private const int EngineShelf = 0;
    private const int TankShelf = 1;

    private static readonly Limits TankLength = new(3, 70, 0.5);
    private static readonly Limits TankSpan = new(1.2, 10, 0.1);
    private static readonly Limits CargoMass = new(0.1, 150, 0.1, Ratio: true);

    private int _shelf;
    private int _shelfRow;

    // The list of rockets is in the shelf's place, and which of them a second click deletes.
    private bool _opening;
    private string _doomed = "";

    private bool _naming;

    // The mouse has been down since a part was taken, and whether that came off the rocket; where it would go, and how many of it.
    private bool _carrying;
    private bool _lifted;
    private (Slot Slot, PlaceDesign? At)? _aimed;
    private int _number;

    // The part on the rocket that is pressed.
    private (Slot Slot, double X, double Y)? _pressed;

    // The handle that is pulled, 0 for the length and 1 for the width, from where, and what it was then.
    private (int Which, double3 From, double Value)? _pull;

    private double _fact;
    private double _factsEnd;

    // What was last saved, and the figures of the rocket as it is.
    private (int Version, string Name) _kept;
    private int _summed;
    private VehicleFigures? _sums;
    private (string What, string How) _trouble;
    private double _spare;

    private void DrawBuild() {

        if (_session.Shop.Hall is not { Editor: { } } hall) {

            return;

        }

        if (_age <= _step) {

            Begin(hall.Editor);

        }

        var editor = hall.Editor;
        var writes = _naming;
        var works = hall.Held is not null || editor.Selected is not null || _opening;

        if (hall.Held is not null) {

            Carry(hall, editor);

        } else if (!writes) {

            Handle(hall, editor);

        }

        if (_summed != editor.Version) {

            (_summed, _sums, _trouble) = (editor.Version, editor.Figures, editor.Trouble());
            _spare = _trouble.What.Length == 0 ? editor.Spare() : 0;

        }

        if (hall.Held is null) {

            DrawMissing(hall, editor);

        }

        DrawName(editor);

        if (hall.Held is null && editor.Selected is { } slot) {

            DrawChosen(editor, slot);

        } else {

            _eased.Remove(("chosen", 0));
            _factsEnd = 0;
            DrawSums(editor);

        }

        DrawVerdict(editor);

        if (!writes) {

            StepBack(editor);

        }

        if (!_input.IsDown(GlfwMouseButton.Left)) {

            editor.LetGo();

            if (_kept != (editor.Version, editor.Design.Name) && editor.Design.Stages.Count > 0 && hall.Held is null) {

                _kept = (editor.Version, editor.Design.Name);
                Shed.Save(editor.Design);

            }

        }

        var back = writes || works ? Link(Edge, Bottom - ButtonHeight / 2 + 6, 18, "Back") : GoBack();

        if (back && _opening) {

            // To the parts.
            (_opening, _shelfRow, _sound) = (false, 0, "back");

        } else if (back) {

            Leave(() => _session.LeaveShop(false));

        } else if (Primary("Select Launchsite",_trouble.What.Length == 0 && !writes, small: true)) {

            Leave(() => _session.LeaveShop(true));

        } else if (works && !writes && Pressed(GlfwKey.Escape)) {

            Drop(hall, editor);
            (editor.Selected, _opening) = (null, false);

        }

        // Last, as it may bring another rocket to the bench.
        if (_opening) {

            DrawRocketList(hall, editor);

        } else {

            DrawShelf(hall, editor);

        }

    }

    private void Begin(RocketEditor editor) {

        (_kept, _summed) = ((editor.Version, editor.Design.Name), -1);
        (_shelf, _shelfRow) = (editor.Design.Stages.Count == 0 ? TankShelf : EngineShelf, 0);
        (_naming, _opening, _carrying, _lifted) = (false, false, false, false);
        (_aimed, _pressed, _pull) = (null, null, null);

    }

    private bool InHall => Cursor.X > ShelfEnd;

    // From the eye through the mouse, in the rocket's own axes.
    private (double3 From, double3 Way) Sight(Workshop hall) {

        var tall = Math.Tan(_camera.VerticalFov / 2);
        var x = (Cursor.X / _ui.Width * 2 - 1) * tall * _ui.Width / _ui.Height;
        var y = (1 - (Cursor.Y + _ui.Down) / _ui.Height * 2) * tall;

        return (hall.ToRocket(_camera.Position), hall.Way(double3.Normalize(_camera.Rotation * new double3(x, y, -1))));

    }

    // Where the mouse is on an upright plane through the rocket that faces the eye.
    private double3 Reached(Workshop hall) {

        var (eye, way) = Sight(hall);
        var facing = double3.Normalize(hall.Way(_camera.Forward) with { Y = 0 });

        return eye - way * (double3.Dot(eye, facing) / double3.Dot(way, facing));

    }

    // A new tank goes into the middle of the gap under the stage that is there now.
    private static double3 Anchor(Workshop hall, RocketEditor editor, Slot place) {

        var room = editor.Space(place);
        var lift = place.Kind == PartKind.Tank ? (hall.Lift(place.Stage) + hall.Lift(place.Stage - 1)) / 2 : hall.Lift(place.Stage);

        return (place.Kind == PartKind.Tank && place.Stage < editor.Design.Stages.Count ? room.Axis + new double3(0, room.Foot, 0) : room.Middle) + new double3(0, lift, 0);

    }

    // The part in the hand follows the mouse, and jumps into the place that is near it.
    private void Carry(Workshop hall, RocketEditor editor) {

        var part = hall.Held!;
        var aimed = !InHall ? null : RocketEditor.Free(part.Kind) ? OnHull(hall, editor, part) : Near(hall, editor, part);

        if (aimed != _aimed) {

            _aimed = aimed;
            editor.Try(aimed is null ? null : part, aimed?.Slot ?? default, aimed?.At);

        }

        hall.Hand = aimed is null && InHall ? Reached(hall) : null;

        var released = _carrying && !_input.IsDown(GlfwMouseButton.Left);

        _carrying &= !released;

        if (!InHall) {

            // Back on the shelf with what came off the rocket.
            if (released && _lifted) {

                Drop(hall, editor);

            }

            return;

        }

        if (!released && !Clicked(ShelfEnd, 0, _ui.Width - ShelfEnd, Bottom - ButtonHeight)) {

            return;

        }

        if (aimed is { } spot) {

            editor.Place(part, spot.Slot, spot.At);
            _sound = "confirm";

            if (part.Kind == PartKind.Tank && editor.Design.Stages[spot.Slot.Stage].Engines.Count == 0) {

                (_shelf, _shelfRow, editor.Selected) = (EngineShelf, 0, null);

            }

        }

        // One that was only clicked on the shelf stays in the hand until a click finds a place for it.
        if (aimed is not null || released) {

            Drop(hall, editor);

        }

    }

    // Anywhere on the hull, for what can go anywhere.
    private (Slot Slot, PlaceDesign? At)? OnHull(Workshop hall, RocketEditor editor, PartChoice part) {

        if (editor.Places(part) is not [var first, ..]) {

            return null;

        }

        var counts = RocketEditor.Counts(first);

        if (_number == 0) {

            _number = editor.Usual(part, first).Count;

        }

        if (Pressed(GlfwKey.X)) {

            _number = counts[(Array.IndexOf(counts, _number) + 1) % counts.Length];

        }

        var (from, way) = Sight(hall);

        return editor.Spot(part, from, way, _number) is { } spot ? (spot.Slot, spot.Place) : null;

    }

    // The nearest of the places marked.
    private (Slot Slot, PlaceDesign? At)? Near(Workshop hall, RocketEditor editor, PartChoice part) {

        // The first part stands wherever it is let go.
        var least = editor.Design.Stages.Count == 0 ? double.PositiveInfinity : SnapReach;
        (Slot, PlaceDesign?)? near = null;

        foreach (var place in editor.Places(part)) {

            if (!Project(hall.ToWorld(Anchor(hall, editor, place)), out var at)) {

                continue;

            }

            var away = Math.Sqrt(Math.Pow(at.X - Cursor.X, 2) + Math.Pow(at.Y - Cursor.Y, 2)) * (place == _aimed?.Slot ? SnapHold : 1);

            if (away < least) {

                (least, near) = (away, (place, null));

            }

            if (_aimed is null) {

                Mark(at.X, at.Y);

            }

        }

        return near;

    }

    private void Mark(double x, double y, double glow = 0) {

        _ui.Ring(x, y, 15 + 3 * glow, 2, UiColor.Accent);
        _ui.Circle(x, y, 4, UiColor.Accent);

    }

    // Marks where a stage has no engine yet, or that there is no tank at all; a click turns to the shelf for it.
    private void DrawMissing(Workshop hall, RocketEditor editor) {

        void Ask(Slot slot, string text, int shelf) {

            if (!Project(hall.ToWorld(Anchor(hall, editor, slot)), out var at)) {

                return;

            }

            var width = _ui.Measure(16, Named(text)) + 60;
            var over = InHall && Over(at.X - 24, at.Y - 24, width, 48);
            var glow = Ease("missing", slot.Stage, over ? 1 : 0, 0);

            Mark(at.X, at.Y, glow);
            _ui.Text(at.X + 30, at.Y + 6, 16, Named(text), UiColor.White.Fade(0.8 + 0.2 * glow));

            if (over && Clicked(at.X - 24, at.Y - 24, width, 48)) {

                (_shelf, _shelfRow, _opening) = (shelf, 0, false);

            }

        }

        if (editor.Design.Stages.Count == 0) {

            Ask(new Slot(PartKind.Tank), "Drag a tank here", TankShelf);

        }

        for (var i = 0; i < editor.Design.Stages.Count; i++) {

            if (editor.Design.Stages[i].Engines.Count == 0) {

                Ask(new Slot(PartKind.Engine, i), "Add an engine", EngineShelf);

            }

        }

    }

    private void Drop(Workshop hall, RocketEditor editor) {

        editor.Try(null, default);
        hall.Let();
        (_aimed, _carrying, _lifted, _number) = (null, false, false, 0);

    }

    private void Take(Workshop hall, PartChoice part, bool lifted = false, int number = 0) {

        hall.Take(part);
        (_aimed, _carrying, _pressed, _lifted, _number) = (null, true, null, lifted, number);

    }

    // Chooses parts of the rocket, carries them off and pulls at the tank that is chosen.
    private void Handle(Workshop hall, RocketEditor editor) {

        var down = _input.IsDown(GlfwMouseButton.Left);

        if (Pull(hall, editor, down)) {

            return;

        }

        if (_pressed is { } pressed) {

            var moved = Math.Abs(Cursor.X - pressed.X) + Math.Abs(Cursor.Y - pressed.Y);

            if (!down) {

                _pressed = null;

            } else if (moved > CarryReach && pressed.Slot.Kind != PartKind.Tank && editor.Holds(pressed.Slot) is { } part) {

                var number = editor.Standing(pressed.Slot)?.Count ?? 0;

                editor.Remove(pressed.Slot);
                Take(hall, part, lifted: true, number);

            }

            return;

        }

        if (InHall && !OverSide && Clicked(ShelfEnd, 0, _ui.Width - ShelfEnd, Bottom - ButtonHeight)) {

            var (from, way) = Sight(hall);

            editor.Selected = hall.Pick(from, way);
            _pressed = editor.Selected is { } slot ? (slot, Cursor.X, Cursor.Y) : null;

        }

        if (editor.Selected is { } chosen && (Pressed(GlfwKey.Delete) || Pressed(GlfwKey.Backspace))) {

            editor.Remove(chosen);

        }

    }

    // Handles at the top and the side of a plain tank. Returns whether the mouse has hold of one.
    private bool Pull(Workshop hall, RocketEditor editor, bool down) {

        if (editor.Selected is not { Kind: PartKind.Tank } slot || editor.Stage(slot) is not { } stage || editor.Tank(stage) is not { Plain: true } || editor.Built is null) {

            _pull = null;

            return false;

        }

        var room = editor.Space(slot);
        var lift = new double3(0, hall.Lift(slot.Stage), 0);
        var right = double3.Normalize(hall.Way(_camera.Rotation * double3.UnitX) with { Y = 0 });

        if (_pull is { } pull) {

            var way = Reached(hall) - pull.From;

            if (!down) {

                _pull = null;

            } else if (pull.Which == 0) {

                Stretch(editor, slot.Stage, TankLength.At(TankLength.Share(pull.Value + way.Y)));

            } else {

                Widen(editor, slot.Stage, TankSpan.At(TankSpan.Share(pull.Value + double3.Dot(way, right) * 2)));

            }

        }

        for (var which = 0; which < 2; which++) {

            var point = lift + (which == 0 ? room.Axis + new double3(0, room.Top, 0) : room.Middle + right * room.Radius);

            if (!Project(hall.ToWorld(point), out var at)) {

                continue;

            }

            var (x, y) = which == 0 ? (at.X, at.Y - 26.0) : (at.X + 26.0, (double)at.Y);
            var held = _pull?.Which == which;
            var glow = Ease("handle", which, held || _pull is null && Over(x - 18, y - 18, 36, 36) ? 1 : 0, 0);

            DrawHandle(x, y, which == 0, 1 + 0.2 * glow);

            if (_pull is null && InHall && Clicked(x - 18, y - 18, 36, 36)) {

                _pull = (which, Reached(hall), which == 0 ? editor.Barrel(stage).Length : stage.Diameter);

            }

        }

        return _pull is not null;

    }

    // An arrow both ways.
    private void DrawHandle(double x, double y, bool upright, double size) {

        float2 At(double along, double across) => upright ? new float2((float)(x + across * size), (float)(y + along * size)) : new float2((float)(x + along * size), (float)(y + across * size));

        _ui.Circle(x, y, 15 * size, UiColor.Black.Fade(0.6));

        foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

            _ui.Polyline([At(side * 4, -5), At(side * 10, 0), At(side * 4, 5)], 2.2, UiColor.Accent);

        }

    }

    private static void Stretch(RocketEditor editor, int index, double length) {

        var stage = editor.Design.Stages[index];
        var (now, dense) = editor.Barrel(stage);

        if (now > 0 && Math.Abs(length - now) > TankLength.Step / 2) {

            editor.Change(d => d.Stages[index].Propellant = Math.Round(length * dense), held: true);

        }

    }

    // It keeps its length, so what it holds grows with it.
    private static void Widen(RocketEditor editor, int index, double width) {

        var before = editor.Design.Stages[index].Diameter;

        if (Math.Abs(width - before) > 1e-6) {

            editor.Change(d => (d.Stages[index].Diameter, d.Stages[index].Propellant) = (width, Math.Round(d.Stages[index].Propellant * Math.Pow(width / before, 2))), held: true);

        }

    }

    private void DrawName(RocketEditor editor) {

        const int Size = 20;

        var name = editor.Design.Name;
        var width = _ui.Measure(Size, Named(name));
        var room = ShelfWidth - 60;
        var over = Over(Edge - 8, TitleBase - 30, room, 42);

        if (_naming) {

            var next = name + _input.Typed;

            if (_input.WasPressed(GlfwKey.Backspace) && next.Length > 0) {

                next = next[..^1];

            }

            editor.Rename(next[..Math.Min(next.Length, LongestName)]);

            if (_input.WasPressed(GlfwKey.Enter) || _input.WasPressed(GlfwKey.Escape) || _input.WasPressed(GlfwMouseButton.Left)) {

                _naming = false;
                editor.Rename(name.Trim().Length > 0 ? name.Trim() : "Rocket");

            }

            _ui.Rect(Edge + width + 3, TitleBase - 19, 2, 24, UiColor.Accent);

        } else if (Clicked(Edge - 8, TitleBase - 30, room, 42)) {

            _naming = true;

        } else if (!_opening && Link(Edge + ShelfWidth - _ui.Measure(15, "Open"), TitleBase, 15, "Open")) {

            (_opening, _shelfRow, _doomed) = (true, 0, "");

        }

        _ui.Text(Edge, TitleBase, Size, Named(name), UiColor.White.Fade(0.85 + 0.15 * Ease("name", 0, over || _naming ? 1 : 0)));

    }

    // A new design, after another or from nothing, with a name that none has yet.
    private VehicleDesign Anew(VehicleDesign? like) {

        var name = like is null ? "Rocket" : $"{like.Name} copy";
        var free = name;

        for (var n = 2; Shed.Catalog.Vehicles.Any(v => v.Name == free); n++) {

            free = $"{name} {n}";

        }

        return RocketEditor.Copy(like, Shed.Catalog.NewId(free), free, Shed.Library);

    }

    // Rockets to go on with: a new one, the player's own, and the others to start a copy from.
    private void DrawRocketList(Workshop hall, RocketEditor editor) {

        var own = Shed.Own.Where(v => v.Id != editor.Design.Id).ToList();
        var rows = new List<(string Name, VehicleDesign? Design, bool Head)> { ("New rocket", null, false) };

        if (own.Count > 0) {

            rows.Add(("Yours", null, true));
            rows.AddRange(own.Select(v => (v.Name, (VehicleDesign?)v, false)));

        }

        rows.Add(("Start from", null, true));
        rows.AddRange(Shed.Models.Select(v => (v.Name, (VehicleDesign?)v, false)));

        const double Top = TitleBase + 30;

        double High(int row) => rows[row].Head ? OpenHead : OpenHeight;

        // The first row from which all the rest fit.
        var (last, room) = (rows.Count, Bottom - ButtonHeight - Top);

        while (last > 0 && room >= High(last - 1)) {

            room -= High(--last);

        }

        Scroll(last, (double)(rows.Count - last) / rows.Count, Top, Bottom - ButtonHeight - Top);

        var y = Top;

        for (var i = _shelfRow; i < rows.Count && y + High(i) <= Bottom - ButtonHeight; y += High(i++)) {

            var (name, design, head) = rows[i];

            if (head) {

                _ui.Text(Edge, y + OpenHead - 14, 14, Named(name), UiColor.White.Fade(0.5));

                continue;

            }

            var middle = y + OpenHeight / 2;
            var asks = design is { Own: true } && _doomed == design.Id;
            var binned = design is { Own: true } && IconButton(Edge + ShelfWidth - 8, middle, i, asks);
            var over = Over(Edge - 12, y, ShelfWidth + 24, OpenHeight);
            var glow = Ease("open", i, over ? 1 : 0, 0);

            _ui.Rect(Edge - 12, y, ShelfWidth + 24, OpenHeight, UiColor.White.Fade(0.08 * glow), 6);
            _ui.Text(Edge, middle + 6, 16, Named(asks ? "Delete for good?" : name), asks ? UiColor.Accent : UiColor.White.Fade(0.72 + 0.28 * glow));

            if (design is not { Own: true }) {

                Chevron(Edge + ShelfWidth - 8 + glow * 3, middle, 1, UiColor.White.Fade(0.5 + 0.5 * glow));

            }

            // The first click only asks.
            if (binned && !asks) {

                _doomed = design!.Id;

                return;

            }

            if (binned) {

                Shed.Delete(design!);
                _doomed = "";

                return;

            }

            if (!Clicked(Edge - 12, y, ShelfWidth + 24, OpenHeight)) {

                continue;

            }

            // Anywhere else on it takes the question back.
            if (asks) {

                _doomed = "";

                return;

            }

            _session.Bring(design is { Own: true } ? StageBuilder.Copy(design) : Anew(design));
            Begin(hall.Editor!);

            return;

        }

    }

    // A bin, or a check mark once it asks.
    private bool IconButton(double x, double y, int which, bool asks) {

        var glow = Ease("bin", which, Over(x - 18, y - OpenHeight / 2, 36, OpenHeight) ? 1 : 0, 0);
        var color = asks ? UiColor.Accent : UiColor.White.Fade(0.5 + 0.5 * glow);

        float2 At(double across, double down) => new((float)(x + across), (float)(y + down));

        if (asks) {

            _ui.Polyline([At(-6, 0), At(-2, 4.5), At(6, -5)], 2, color);

        } else {

            _ui.Line(x - 6.5, y - 4.5, x + 6.5, y - 4.5, 1.5, color);
            _ui.Polyline([At(-2.5, -4.5), At(-2.5, -7), At(2.5, -7), At(2.5, -4.5)], 1.5, color);
            _ui.Polyline([At(-5, -4.5), At(-4.2, 7), At(4.2, 7), At(5, -4.5)], 1.5, color);

        }

        return Clicked(x - 18, y - OpenHeight / 2, 36, OpenHeight);

    }

    // Turns what is in the shelf's place with the wheel, as far as its last first row, and shows how far that is and what share of all is seen.
    private void Scroll(int last, double seen, double top, double track) {

        TakesScroll |= !InHall;
        _shelfRow = Math.Clamp(_shelfRow - (InHall ? 0 : Math.Sign(_input.Scroll)), 0, Math.Max(last, 0));

        if (last > 0) {

            _ui.Rect(Edge + ShelfWidth + 18, top + track * (1 - seen) * Ease("shelf row", 0, _shelfRow) / last, 2, track * seen, UiColor.White.Fade(0.4), 1);

        }

    }

    private void DrawShelf(Workshop hall, RocketEditor editor) {

        const int Size = 14;

        var gap = (ShelfWidth - Shelves.Sum(s => (double)_ui.Measure(Size, s.Name))) / (Shelves.Length - 1);
        var x = Edge;

        for (var i = 0; i < Shelves.Length; i++) {

            var width = _ui.Measure(Size, Shelves[i].Name);
            var glow = Ease("shelf", i, i == _shelf ? 1 : Over(x - gap / 2, ShelfTop - 46, width + gap, 36) ? 0.6 : 0);

            _ui.Text(x, ShelfTop - 24, Size, Shelves[i].Name, UiColor.White.Fade(0.55 + 0.45 * glow));

            if (i == _shelf) {

                _ui.Rect(Ease("shelf line", 0, x), ShelfTop - 15, Ease("shelf line", 1, width), 2, UiColor.Accent);

            } else if (Clicked(x - gap / 2, ShelfTop - 46, width + gap, 36)) {

                (_shelf, _shelfRow) = (i, 0);

            }

            x += width + gap;

        }

        var parts = Shed.Library.Parts.FindAll(p => Shelves[_shelf].Kinds.Contains(p.Kind));
        var fit = (int)((Bottom - ButtonHeight - ShelfTop) / PartHeight);
        var wide = (ShelfWidth - PartGap) / 2;

        var lines = (parts.Count + 1) / 2;

        Scroll(lines - fit, (double)fit / lines, ShelfTop, fit * PartHeight - 12);

        for (var i = _shelfRow * 2; i < Math.Min(parts.Count, (_shelfRow + fit) * 2); i++) {

            DrawPart(hall, editor, parts[i], Edge + i % 2 * (wide + PartGap), ShelfTop + (i / 2 - _shelfRow) * PartHeight, wide);

        }

    }

    private void DrawPart(Workshop hall, RocketEditor editor, PartChoice part, double x, double y, double wide) {

        var fits = editor.Places(part).Count > 0;
        var held = hall.Held == part;
        var glow = Ease(part.Id, 0, held ? 1 : fits && Over(x, y, wide, PartHeight) ? 0.8 : 0, 0);
        var color = UiColor.White.Fade(fits ? 0.78 + 0.22 * glow : 0.3);

        if (hall.Pictures[part.Id] is { } picture) {

            var size = wide * (0.92 + 0.08 * glow);

            _ui.Image(x + (wide - size) / 2, y + 4 + (wide * PictureShare - size * PictureShare) / 2, size, size * PictureShare, picture.From, picture.To, color);

        }

        _ui.Text(x + wide / 2, y + 90, 14, Named(part.Name), held ? UiColor.Accent : color, UiAlign.Middle);
        _ui.Text(x + wide / 2, y + 105, 13, Named(part.From), color.Fade(0.55), UiAlign.Middle);

        if (fits && Clicked(x, y, wide, PartHeight)) {

            Drop(hall, editor);
            Take(hall, part);

        }

    }

    private static UiColor Paint(string finish) => finish switch {

        "black" => UiColor.FromSrgb(0x24262B),
        "orange" => UiColor.FromSrgb(0xC4702E),
        "metal" => UiColor.FromSrgb(0x9BA0A6),
        "steel" => UiColor.FromSrgb(0xC3C8CE),
        "carbon" => UiColor.FromSrgb(0x3A3D42),
        _ => UiColor.FromSrgb(0xF1F1EC),

    };

    private double SideX => _ui.Width - Edge - SideWidth;

    private bool OverSide => _factsEnd > 0 && Over(SideX - 14, TitleBase - 30, SideWidth + 28, _factsEnd - TitleBase + 30);

    // What is chosen on the rocket: what matters of it, and what can be changed about it.
    private void DrawChosen(RocketEditor editor, Slot slot) {

        var opacity = _ui.Opacity;

        _ui.Opacity = opacity * Ease("chosen", 0, 1, 0);
        _ui.Text(SideX, TitleBase, 18, Named(editor.Holds(slot)?.Name ?? editor.Stage(slot)?.Name ?? ""), UiColor.White);
        _fact = TitleBase + 36;

        switch (slot.Kind) {

            case PartKind.Engine when editor.Stage(slot) is { Engines.Count: > 0 }:

                EditEngines(editor, slot);

                break;

            case PartKind.Tank:

                EditTank(editor, slot);

                break;

            case PartKind.Booster:
            case PartKind.Gear:

                EditFree(editor, slot);

                break;

            case PartKind.Payload:

                Fact("Weighs", Tonnes(editor.Design.Cargo!.Mass));

                if (Slider("cargo", 0, SideX, SideX + SideWidth, _fact, editor.Design.Cargo.Mass / 1000, CargoMass).Changed is { } mass) {

                    editor.Change(d => d.Cargo!.Mass = mass * 1000, held: true);

                }

                _fact += FactHeight;

                break;

        }

        if (Link(SideX, _fact + 12, 15, "Remove", which: 1)) {

            editor.Remove(slot);

        }

        _factsEnd = _fact + 30;
        _ui.Opacity = opacity;

    }

    private void Fact(string label, string value) {

        _ui.Text(SideX, _fact + 5, 15, label, UiColor.White.Fade(0.62));
        _ui.Text(SideX + SideWidth, _fact + 5, 15, Named(value), UiColor.White, UiAlign.Right);
        _fact += FactHeight;

    }

    private static string Say(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static string Tonnes(double kilograms) => Say($"{kilograms / 1000:#,0.0} t");

    private static string Metres(double metres) => Say($"{metres:0.0} m");

    private void EditEngines(RocketEditor editor, Slot slot) {

        var stage = editor.Stage(slot)!;
        var choice = stage.Engines[0];
        var entry = Shed.Library.Engine(choice.Engine);

        Fact("Thrust", Say($"{(slot.Stage == 0 && entry.Data.ThrustSeaLevel > 0 ? entry.Data.ThrustSeaLevel : entry.Data.ThrustVacuum) / 1000:#,0} kN"));

        if (Count(choice.Count, [.. Enumerable.Range(1, editor.MostEngines(stage, choice.Engine))]) is { } count) {

            editor.Change(d => d.Stages[slot.Stage].Engines[0].Count = count);

        }

    }

    // Boosters, legs, fins and thrusters.
    private void EditFree(RocketEditor editor, Slot slot) {

        if (editor.Standing(slot) is { } stands && Count(stands.Count, RocketEditor.Counts(slot)) is { } count) {

            editor.Spread(slot, count);

        }

    }

    // One of some numbers, between two buttons.
    private int? Count(int now, int[] numbers) {

        const double Size = 13;

        var x = SideX + SideWidth;
        var next = now;

        foreach (var step in (ReadOnlySpan<int>)[-1, 1]) {

            var other = step > 0 ? numbers.FirstOrDefault(n => n > now) : numbers.LastOrDefault(n => n < now);
            var at = step > 0 ? x - Size : x - 70;
            var glow = Ease("count", step, other > 0 && Over(at - 18, _fact - 18, 36, 36) ? 1 : 0, 0);
            var color = UiColor.White.Fade(other > 0 ? 0.7 + 0.3 * glow : 0.25);

            _ui.Ring(at, _fact, Size, 1.4, color);
            _ui.Line(at - 4.5, _fact, at + 4.5, _fact, 1.6, color);

            if (step > 0) {

                _ui.Line(at, _fact - 4.5, at, _fact + 4.5, 1.6, color);

            }

            next = other > 0 && Clicked(at - 18, _fact - 18, 36, 36) ? other : next;

        }

        _ui.Text(SideX, _fact + 5, 15, Named("How many"), UiColor.White.Fade(0.62));
        _ui.Text(x - 41.5, _fact + 6, 16, Say($"{now}"), UiColor.White, UiAlign.Middle);
        _fact += FactHeight + 8;

        return next == now ? null : next;

    }

    private void EditTank(RocketEditor editor, Slot slot) {

        var stage = editor.Stage(slot)!;
        var tank = editor.Tank(stage);
        var (from, to) = (SideX, SideX + SideWidth);

        if (tank is not { Plain: true } || editor.Built is null) {

            return;

        }

        var length = editor.Barrel(stage).Length;

        Fact("Length", Metres(length));

        if (Slider("length", 0, from, to, _fact, length, TankLength).Changed is { } longer) {

            Stretch(editor, slot.Stage, longer);

        }

        _fact += FactHeight;
        Fact("Diameter", Metres(stage.Diameter));

        if (Slider("width", 0, from, to, _fact, stage.Diameter, TankSpan).Changed is { } wider) {

            Widen(editor, slot.Stage, wider);

        }

        _fact += FactHeight + 4;
        _ui.Text(from, _fact + 5, 15, "Finish", UiColor.White.Fade(0.62));

        for (var i = 0; i < tank.Finishes.Count; i++) {

            var (finish, at) = (tank.Finishes[i], to - 11 - (tank.Finishes.Count - 1 - i) * 30);
            var now = finish == (stage.Finish.Length > 0 ? stage.Finish : tank.Finishes[0]);

            _ui.Circle(at, _fact, 8.5, Paint(finish));
            _ui.Ring(at, _fact, 12, 1.6, now ? UiColor.Accent : UiColor.White.Fade(Over(at - 15, _fact - 15, 30, 30) ? 0.6 : 0.2));

            if (!now && Clicked(at - 15, _fact - 15, 30, 30)) {

                editor.Change(d => d.Stages[slot.Stage].Finish = finish);

            }

        }

        _fact += FactHeight + 8;

    }

    // How much faster each stage makes it, from the top down.
    private void DrawSums(RocketEditor editor) {

        var y = TitleBase;

        void Line(string label, int stage, Slot slot) {

            var over = Over(SideX - 10, y - 21, SideWidth + 20, 30);

            _ui.Text(SideX, y, 15, Named(label), UiColor.White.Fade(over ? 1 : 0.62));
            _ui.Text(SideX + SideWidth, y, 15, _sums is null || stage < 0 ? "" : Named(Say($"{_sums.Stages[stage].Speed / 1000:0.0} km/s")), UiColor.White, UiAlign.Right);

            if (over && Clicked(SideX - 10, y - 21, SideWidth + 20, 30)) {

                editor.Selected = slot;

            }

            y += 30;

        }

        for (var i = editor.Design.Stages.Count - 1; i >= 0; i--) {

            var stage = editor.Design.Stages[i];

            Line(stage.Name, editor.Built?.Stages.FirstOrDefault(s => !s.Side && s.Data.Id == stage.Id)?.Index ?? -1, new Slot(PartKind.Tank, i));

        }

        if (editor.Design.Side is not null) {

            Line("Boosters", 0, new Slot(PartKind.Booster));

        }

    }

    // Whether it can fly, over the button for that.
    private void DrawVerdict(RocketEditor editor) {

        if (editor.Design.Stages.Count == 0) {

            return;

        }

        var (what, how) = _trouble.What.Length > 0 ? _trouble : _spare < 0 ? ("Falls short of orbit", "Lengthen a tank or carry less.") : ("Reaches orbit", "");
        var marked = editor.Design.Stages.Exists(s => s.Engines.Count == 0);
        var lines = how.Length == 0 || marked ? [] : Wrapped(how, 14, SideWidth + 60);
        var y = Bottom - SmallHeight - 22 - lines.Count * 20;

        _ui.Text(_ui.Width - Edge, y, 16, Named(what), how.Length > 0 ? UiColor.Accent : UiColor.White.Fade(0.8), UiAlign.Right);

        foreach (var line in lines) {

            y += 20;
            _ui.Text(_ui.Width - Edge, y, 14, line, UiColor.White.Fade(0.7), UiAlign.Right);

        }

    }

    private List<string> Wrapped(string text, int size, double width) {

        var lines = new List<string>();

        foreach (var word in text.Split(' ')) {

            if (lines.Count > 0 && _ui.Measure(size, $"{lines[^1]} {word}") <= width) {

                lines[^1] += $" {word}";

            } else {

                lines.Add(word);

            }

        }

        return lines;

    }

    // Undoes and redoes with the usual keys.
    private void StepBack(RocketEditor editor) {

        if (!_input.IsDown(GlfwKey.LeftControl) && !_input.IsDown(GlfwKey.RightControl)) {

            return;

        }

        if (editor.CanUndo && Pressed(GlfwKey.Z)) {

            editor.Undo();

        }

        if (editor.CanRedo && Pressed(GlfwKey.Y)) {

            editor.Redo();

        }

    }

}
