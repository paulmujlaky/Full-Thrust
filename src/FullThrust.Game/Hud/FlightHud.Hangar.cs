using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The hangar: what is to fly and where to, beside the vehicle as it stands on its pad. Its pages change the vehicle, an engine and the mission.
public sealed partial class FlightHud {

    private enum HangarPage {

        Choice,
        Vehicle,
        Engine,
        Mission,

    }

    private const double Margin = 64;
    private const double PromptLine = 853;

    // The right half of a page: what can be changed about the place chosen on the left.
    private const double PageX = 540;

    private const double LineStep = 34;

    // How dark the page is behind all this, and from where to where it clears.
    private const double Shadow = 0.74;
    private const double ShadowEdge = 480;
    private const double ShadowWidth = 860;

    // The vehicles to choose from: where they stand, how tall the tallest is drawn, the room between them, and the most in sight.
    private const double LineupFoot = 400;
    private const double LineupHeight = 262;
    private const double LineupGap = 44;
    private const int LineupMost = 5;

    private HangarPage _page;

    // Chosen on the vehicle's and the mission's page.
    private int _unit;
    private int _line;

    // The player has asked to launch, or to delete, and is waited for.
    private bool _eager;
    private bool _doomed;

    private Hangar Shed => _session.Hangar;

    private void DrawHangar() {

        if (_session.Fresh) {

            (_page, _eager, _doomed, _typing) = (HangarPage.Choice, false, false, null);

        }

        Tick();

        _prompts = 0;
        _ui.Down = 0;
        _ui.Rect(0, 0, ShadowEdge, _ui.Height, UiColor.Black.Fade(Shadow));
        _ui.Shade(ShadowEdge, 0, ShadowWidth, _ui.Height, UiColor.Black.Fade(Shadow), across: true);
        _ui.Down = _ui.Height - UiCanvas.DesignHeight;
        _ui.Shade(0, 660, _ui.Width, 240, UiColor.Black.Fade(0.74));

        switch (_page) {

            case HangarPage.Vehicle:

                DrawVehiclePage();

                break;

            case HangarPage.Engine:

                DrawEnginePage();

                break;

            case HangarPage.Mission:

                DrawMissionPage();

                break;

            default:

                DrawChoicePage();

                break;

        }

    }

    private void Turn(HangarPage page) {

        (_page, _inside, _item, _typing, _doomed) = (page, page is HangarPage.Choice or HangarPage.Engine, 0, null, false);

    }

    // What to fly, and the whole flight at a glance.
    private void DrawChoicePage() {

        var hangar = Shed;

        _inside = true;
        _session.Look = null;

        BeginItems();
        Heading(Margin, 96, hangar.Vehicle.Name);

        if (Lineup() is { } vehicle) {

            hangar.Choose(hangar.Catalog.Vehicles[vehicle]);
            _doomed = false;

        }

        var missions = hangar.Missions;
        var pen = Margin - ArrowGap;

        if (Word(ref pen, 478, [.. missions.Select(m => m.Name)], IndexOf(missions, hangar.Mission)) is { } mission) {

            hangar.Choose(missions[mission]);
            _doomed = false;

        }

        DrawLines(Margin + 6, 528, -1, brief: true);
        DrawFigures();
        DrawProblems();

        var ready = hangar.Ready;
        var flawed = hangar.Made.Problems.Count > 0;
        var launch = -1;

        if (!flawed) {

            launch = _prompts;
            Prompt("Enter", _eager ? "Launching when ready" : "Launch", ready ? -1 : Math.Max(hangar.Progress, 0.02));

        }

        var change = _prompts;

        Prompt("V", "Vehicle");
        Prompt("M", "Mission");

        var delete = -1;

        if (!hangar.Catalog.IsPreset(hangar.Vehicle.Id) || !hangar.Catalog.IsPreset(hangar.Mission.Id)) {

            delete = _prompts;
            Prompt("Del", _doomed ? "Confirm delete" : _item == 0 && !hangar.Catalog.IsPreset(hangar.Vehicle.Id) || hangar.Catalog.IsPreset(hangar.Mission.Id) ? "Delete vehicle" : "Delete mission");

        }

        var settings = _prompts;

        Prompt("S", "Settings");
        Prompt("Q", "Quit");
        PlacePrompts(PromptLine);

        if (launch >= 0 && Answered(launch, GlfwKey.Enter, PromptLine)) {

            _eager = !_eager || ready;

        } else if (Answered(change, GlfwKey.V, PromptLine)) {

            Turn(HangarPage.Vehicle);

        } else if (Answered(change + 1, GlfwKey.M, PromptLine)) {

            Turn(HangarPage.Mission);

        } else if (delete >= 0 && Answered(delete, GlfwKey.Delete, PromptLine)) {

            Delete();

        } else if (Answered(settings, GlfwKey.S, PromptLine)) {

            _session.Screen = GameScreen.Settings;

        } else if (Answered(settings + 1, GlfwKey.Q, PromptLine)) {

            _session.Quit = true;

        }

        if (_eager && hangar.Ready) {

            _eager = false;
            _session.Launch();

        }

    }

    // The vehicles side by side to one scale. Returns the place of the one that is chosen instead, if any.
    private int? Lineup() {

        var vehicles = Shed.Catalog.Vehicles;
        var now = IndexOf(vehicles, Shed.Vehicle);
        var from = Math.Clamp(now - LineupMost / 2, 0, Math.Max(vehicles.Count - LineupMost, 0));
        var shown = vehicles.Skip(from).Take(LineupMost).Select(v => (Vehicle: Shed.Sketch(v), At: 0.0, Half: 0.0)).ToArray();
        var tallest = 1.0;

        foreach (var (vehicle, _, _) in shown) {

            tallest = Math.Max(tallest, vehicle is null ? 0 : Tall(vehicle));

        }

        var scale = LineupHeight / tallest;
        var x = Margin;

        for (var i = 0; i < shown.Length; i++) {

            shown[i].Half = Math.Max(shown[i].Vehicle is { } vehicle ? Wide(vehicle) * scale / 2 : 0, 14);
            shown[i].At = x + shown[i].Half;
            x += shown[i].Half * 2 + LineupGap;

        }

        var (_, chosen) = Item(Margin - 16, LineupFoot - LineupHeight - 14, x - LineupGap - Margin + 32, LineupHeight + 50);
        int? next = chosen && _nudge != 0 && now + Math.Sign(_nudge) is var beside && beside >= 0 && beside < vehicles.Count ? beside : null;

        for (var i = 0; i < shown.Length; i++) {

            var (vehicle, at, half) = shown[i];
            var here = from + i == now;

            if (vehicle is not null) {

                DrawOutline(vehicle, at, LineupFoot, scale, here ? 1.5 : 1.1, UiColor.White.Fade(here ? 1 : 0.35));

            }

            if (here) {

                _ui.Circle(at, LineupFoot + 18, chosen ? 5 : 3.5, chosen ? UiColor.Accent : UiColor.White);

            } else if (Clicked(at - half - LineupGap / 2, LineupFoot - LineupHeight - 14, half * 2 + LineupGap, LineupHeight + 50)) {

                next = from + i;

            }

        }

        // There are more than are in sight.
        if (from > 0) {

            Chevron(Margin - 30, LineupFoot - 60, -1, UiColor.White.Fade(0.5));

        }

        if (from + shown.Length < vehicles.Count) {

            Chevron(x - LineupGap + 24, LineupFoot - 60, 1, UiColor.White.Fade(0.5));

        }

        return next;

    }

    private static double Tall(VehicleDefinition vehicle) => vehicle.CrownOn(vehicle.Stages.Length - 1)?.Top ?? vehicle.Stages[^1].Top;

    private static double Wide(VehicleDefinition vehicle) => vehicle.Stages.Max(s => Math.Abs(Beside(vehicle, s.Index)) + s.Radius) * 2;

    // A whole vehicle in lines, standing at a height.
    private void DrawOutline(VehicleDefinition vehicle, double x, double foot, double scale, double line, UiColor color) {

        var art = _art.For(vehicle);

        foreach (var stage in vehicle.Stages) {

            DrawStage(art[stage.Index], x + Beside(vehicle, stage.Index) * scale, foot - stage.Base * scale, scale, line, color);

        }

        if (vehicle.CrownOn(vehicle.Stages.Length - 1) is { } crown) {

            DrawCrown(crown, x, foot, scale, line, color);

        }

    }

    // Asks once more first.
    private void Delete() {

        if (!_doomed) {

            _doomed = true;

            return;

        }

        _doomed = false;

        if (_item == 0 && !Shed.Catalog.IsPreset(Shed.Vehicle.Id) || Shed.Catalog.IsPreset(Shed.Mission.Id)) {

            Shed.Delete();

        } else {

            Shed.DeleteMission();

        }

    }

    private static int IndexOf<T>(IReadOnlyList<T> list, T item) where T : class {

        for (var i = 0; i < list.Count; i++) {

            if (ReferenceEquals(list[i], item)) {

                return i;

            }

        }

        return -1;

    }

    // The mission from the pad down the page, with what its rehearsal found; in brief, only where things go. Returns the line that was clicked, or -1.
    private int DrawLines(double x, double y, int chosen, bool brief = false) {

        var lines = Shed.Lines;
        var clicked = -1;
        var shown = 0;

        for (var i = 0; i < lines.Count; i++) {

            var line = lines[i];

            if (brief && (line.Part is MissionPart.Climb or MissionPart.Rule || line.Part == MissionPart.Step && Shed.Mission.Steps[line.Index].Do == "coast")) {

                continue;

            }

            var row = y + (brief ? shown * LineStep : LineOffset(i));
            var (result, wrong) = Result(line, brief ? " t propellant left" : " t left");

            if (shown++ > 0 && line.Part != MissionPart.Rule) {

                _ui.Line(x, row - LineStep + 2, x, row - 14, 1.4, UiColor.White.Fade(0.3));

            }

            if (Place(x, row, line.Part == MissionPart.Rule ? 440 : 350, line.Title, line.Detail, i == chosen, wrong: wrong)) {

                clicked = i;

            }

            if (result.Length > 0) {

                _ui.Text(x + 362, row, 15, result, wrong ? UiColor.Accent : UiColor.White.Fade(0.45));

            }

        }

        return clicked;

    }

    // Rules stand apart from what happens in any case.
    private double LineOffset(int line) => line * LineStep + (line < Shed.Lines.Count && Shed.Lines[line].Part == MissionPart.Rule ? LineStep * 0.6 : 0);

    // What the rehearsal says about a line, and whether that is bad.
    private (string Text, bool Wrong) Result(OutlineLine line, string left) {

        if (Shed.Plan is not { } plan || line.Part != MissionPart.Ending) {

            return ("", false);

        }

        var last = Shed.Vehicle.Stages[^1].Id == line.Stage;
        var how = last ? MissionChoices.Finish(Shed.Mission, line.Stage) : Shed.Mission.Ending(line.Stage).Do;

        if (how is Endings.Stay or Endings.Expend) {

            return last && plan.Rehearsal.Rest > 0 ? (Tonnes(plan.Rehearsal.Rest) + left, false) : ("", false);

        }

        var least = double.PositiveInfinity;

        foreach (var report in plan.Rehearsal.Stages) {

            if (report.Stage != line.Stage && !(line.Stage == "side" && report.Stage.StartsWith("side-", StringComparison.Ordinal))) {

                continue;

            }

            if (report.Fate == VesselFate.Lost) {

                return (report.Reason, true);

            }

            least = Math.Min(least, report.Left);

        }

        return double.IsInfinity(least) ? ("", false) : (Tonnes(least) + left, false);

    }

    private static string Tonnes(double kilograms) => string.Create(CultureInfo.InvariantCulture, $"{kilograms / 1000:N1}");

    private void DrawProblems() {

        var problems = Shed.Problems;

        for (var i = 0; i < Math.Min(problems.Count, 4); i++) {

            _ui.Text(Margin, PromptLine - 46 - (Math.Min(problems.Count, 4) - 1 - i) * 24, 16, problems[i], UiColor.Accent);

        }

    }

    // The vehicle as a whole, at the right edge.
    private void DrawFigures() {

        if (Shed.Figures is not { } figures) {

            return;

        }

        Span<char> text = stackalloc char[16];

        var y = PromptLine - 155;

        Figure(y, Write(text, figures.Height, 0), "m tall");
        Figure(y + 37, Write(text, figures.Mass / 1000, 0), "t at liftoff");

        text.TryWrite(CultureInfo.InvariantCulture, $"{figures.Lift:N2}", out var length);
        Figure(y + 74, text[..length], "thrust-to-weight ratio", figures.Lift < 1.05);

        text.TryWrite(CultureInfo.InvariantCulture, $"{figures.Speed / 1000:N1}", out length);
        Figure(y + 111, text[..length], "km/s delta-v");

    }

    private void Figure(double y, ReadOnlySpan<char> number, string unit, bool wrong = false) {

        var end = _ui.Width - Margin;
        var width = _ui.Text(end, y, 15, unit, UiColor.White.Fade(0.75), UiAlign.Right);

        _ui.Text(end - width - 7, y, 30, number, wrong ? UiColor.Accent : UiColor.White, UiAlign.Right);

    }

    private void Remake(Action<VehicleDesign> change) {

        change(Shed.Edit());
        Shed.Changed();

    }

    private void Replan(Action<MissionDesign> change) {

        change(Shed.EditMission());
        Shed.Changed();

    }

}
