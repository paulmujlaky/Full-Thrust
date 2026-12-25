using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The hangar's page for a mission: the flight as a line down the page, and what can be chosen at each of its places.
public sealed partial class FlightHud {

    private const double TimelineX = 70;
    private const double TimelineY = 160;

    // Of the drawing of an orbit: its middle, and pixels to its furthest point.
    private const double OrbitX = PageX + 235;
    private const double OrbitY = 360;
    private const double OrbitReach = 104;

    // Of the drawing of the climb, and the kilometres it goes up.
    private const double ClimbY = 180;
    private const double ClimbWidth = 330;
    private const double ClimbHeight = 230;
    private const double ClimbTop = 220;

    // Of the words beside it.
    private const double OpeningWidth = 210;

    private const double EarthRadius = 6_371_000;

    private static readonly string[] StepNames = ["Coast", "Change orbit", "Release payload"];
    private static readonly string[] StepIds = ["coast", "change", "release"];
    private static readonly string[] Sides = ["below", "above"];

    private void DrawMissionPage() {

        var lines = Shed.Lines;
        var mission = Shed.Mission;

        _session.Look = null;

        if (Heading(Margin, 96, mission.Name) is { } name) {

            Replan(m => m.Name = name);

        }

        // After the lines come the places to add a step and a rule.
        var count = lines.Count + 2;

        _line = Math.Clamp(_line, 0, count - 1);

        if (DrawLines(TimelineX, TimelineY, _line) is >= 0 and var clicked) {

            (_line, _item, _inside) = (clicked, 0, false);

        }

        var foot = TimelineY + LineOffset(lines.Count - 1) + LineStep * 1.6;
        var step = Place(TimelineX, foot, 160, "Add step", "", _line == lines.Count, add: true);
        var rule = Place(TimelineX + 190, foot, 160, "Add rule", "", _line == lines.Count + 1, add: true);

        BeginItems();

        if (_line < lines.Count) {

            EditLine(lines[_line], mission);

        }

        DrawProblems();
        DrawRehearsal();

        var adding = !_inside && _typing is null && _line >= lines.Count && Pressed(GlfwKey.Enter);
        var chosen = _line;
        var leave = Walk(ref _line, count);

        if (_typing is not null) {

            PromptName();

            return;

        }

        if (step || adding && chosen == lines.Count) {

            AddStep();

            return;

        }

        if (rule || adding && chosen == lines.Count + 1) {

            AddRule();

            return;

        }

        var line = _line < lines.Count ? lines[_line] : null;
        var remove = -1;

        if (line is { Part: MissionPart.Rule } or { Part: MissionPart.Step, Index: > 0 }) {

            remove = _prompts;
            Prompt("Del", "Remove");

        }

        // What happens in orbit happens in the order it is written.
        var steps = mission.Steps.Count(s => s.Do is not ("return" or "dispose"));
        var later = -1;

        if (line is { Part: MissionPart.Step, Index: > 0 } && steps > 2) {

            later = _prompts;
            Prompt("O", "Move");

        }

        var rename = _prompts;

        Prompt("R", "Rename");
        Prompt("V", "Vehicle");
        Prompt("Esc", "Back");
        PlacePrompts(PromptLine);

        if (remove >= 0 && Answered(remove, GlfwKey.Delete, PromptLine)) {

            Replan(m => {

                if (line!.Part == MissionPart.Rule) {

                    m.Rules.RemoveAt(line.Index);

                } else {

                    m.Steps.RemoveAt(line.Index);

                }

            });

        } else if (later >= 0 && Answered(later, GlfwKey.O, PromptLine)) {

            // One place on, and from the last to the first after reaching orbit.
            var place = line!.Index + 1 < steps ? line.Index + 1 : 1;

            Replan(m => {

                var moved = m.Steps[line.Index];

                m.Steps.RemoveAt(line.Index);
                m.Steps.Insert(place, moved);

            });

            _line = LineOf(MissionPart.Step, place);

        } else if (Answered(rename, GlfwKey.R, PromptLine)) {

            _typing = mission.Name;

        } else if (Answered(rename + 1, GlfwKey.V, PromptLine)) {

            Turn(HangarPage.Vehicle);

        } else if (leave || Hit(rename + 2, PromptLine)) {

            Turn(HangarPage.Choice);

        }

    }

    // How far the rehearsal is, or that it went well.
    private void DrawRehearsal() {

        var hangar = Shed;

        if (hangar.Made.Problems.Count > 0 || hangar.Problems.Count > 0) {

            return;

        }

        Span<char> text = stackalloc char[32];

        if (hangar.Ready) {

            _ui.Text(_ui.Width - Margin, PromptLine, 17, "Ready to fly", UiColor.White, UiAlign.Right);

            return;

        }

        const string Doing = "Simulating flight ";

        Doing.CopyTo(text);

        var share = Written(text[Doing.Length..], hangar.Progress * 100, "%", "N0", null, 3);

        _ui.Text(_ui.Width - Margin, PromptLine, 17, text[..(Doing.Length + share.Length)], UiColor.White.Fade(0.6), UiAlign.Right);

    }

    private void EditLine(OutlineLine line, MissionDesign mission) {

        switch (line.Part) {

            case MissionPart.Site:

                EditSite(mission);

                break;

            case MissionPart.Climb:

                EditClimb(mission.Climb);

                break;

            case MissionPart.Ending:

                EditEnding(line.Stage, mission);

                break;

            case MissionPart.Step:

                EditStep(line.Index, mission);

                break;

            case MissionPart.Rule:

                EditRule(mission.Rules[line.Index], line.Index);

                break;

        }

    }

    private void EditSite(MissionDesign mission) {

        var first = Shed.Vehicle.Stages[0].Kit;
        var sites = Shed.Library.Sites.FindAll(s => s.Fits.Contains(first) || s.Id == mission.Site);

        if (Tabs(PageX, 180, [.. sites.Select(s => s.Name)], sites.FindIndex(s => s.Id == mission.Site)) is { } site) {

            Replan(m => m.Site = sites[site].Id);

        }

        Caption(PageX, 208, Shed.Library.Site(mission.Site).Site);

    }

    // The ways up to choose from as they are flown, with the height the fairing opens at.
    private void EditClimb(ClimbDesign climb) {

        var styles = MissionChoices.Styles;
        var now = Math.Max(styles.ToList().FindIndex(s => s.Id == climb.Style), 0);
        var foot = ClimbY + ClimbHeight;
        var (_, chosen) = Item(PageX - 10, ClimbY - 10, ClimbWidth + 20, ClimbHeight + 50);
        int? next = chosen && _nudge != 0 && now + Math.Sign(_nudge) is var beside && beside >= 0 && beside < styles.Count ? beside : null;

        _ui.Line(PageX - 10, foot, PageX + ClimbWidth, foot, 1.2, UiColor.White.Fade(0.4));

        for (var s = 0; s < styles.Count; s++) {

            for (var i = 0; i <= CurveSteps; i++) {

                var along = i / (double)CurveSteps;

                _points[i] = new float2((float)(PageX + along * ClimbWidth), (float)(foot - Rise(s, along) * ClimbHeight));

            }

            _ui.Polyline(_points.AsSpan(0, CurveSteps + 1), s == now ? 2.2 : 1.2, s != now ? UiColor.White.Fade(chosen ? 0.45 : 0.3) : chosen ? UiColor.Accent : UiColor.White);

        }

        // The one nearest to the mouse.
        if (Clicked(PageX - 10, ClimbY - 10, ClimbWidth + 20, ClimbHeight + 10)) {

            var along = Math.Clamp((Cursor.X - PageX) / ClimbWidth, 0, 1);
            var height = (foot - Cursor.Y) / ClimbHeight;
            var nearest = Enumerable.Range(0, styles.Count).MinBy(s => Math.Abs(Rise(s, along) - height));

            next = nearest == now ? null : nearest;

        }

        _ui.Text(PageX, foot + 26, 17, $"{styles[now].Name} ascent", Tint(chosen));

        if (Shed.Vehicle.Cargo is { Fairing.Length: > 0 }) {

            DrawOpening(climb, now, foot);

        }

        if (next is { } style) {

            Replan(m => m.Climb.Style = styles[style].Id);

        }

        if (Dial(PageX + DialRadius, foot + 100, "Acceleration limit", climb.MaxLoad, new Limits(2, 8, 0.1), "g", "0.0") is { } load) {

            Replan(m => m.Climb.MaxLoad = load);

        }

        if (Dial(PageX + DialRadius + 185, foot + 100, "Dynamic pressure limit", climb.MaxPressure / 1000, new Limits(0, 60, 1), "kPa", zero: "None") is { } pressure) {

            Replan(m => m.Climb.MaxPressure = pressure * 1000);

        }

    }

    // Share of the height gained, by the share of the way along.
    private static double Rise(int style, double along) => 1 - Math.Pow(1 - along, style switch { 0 => 3.6, 1 => 2.2, _ => 1.45 });

    // A line across the climb where the fairing opens.
    private void DrawOpening(ClimbDesign climb, int style, double foot) {

        var limits = new Limits(60, 200, 5);
        var kilometres = climb.FairingAltitude / 1000;
        var y = foot - Math.Min(kilometres / ClimbTop, 1) * ClimbHeight;
        var along = 0.0;

        while (along < 1 && Rise(style, along) < kilometres / ClimbTop) {

            along += 0.01;

        }

        var (index, chosen) = Item(PageX, y - 12, ClimbWidth + OpeningWidth, 24);

        _ui.Line(PageX, y, PageX + ClimbWidth, y, 1.2, UiColor.White.Fade(chosen ? 0.8 : 0.35), 5, 5);
        _ui.Circle(PageX + along * ClimbWidth, y, chosen ? 6 : 4.5, chosen ? UiColor.Accent : UiColor.White);
        _ui.Text(PageX + ClimbWidth + 12, y + 5, 15, $"Fairing opens at {Measured(kilometres, "km", "N0", limits.Room("N0"))}", Tint(chosen));

        if ((Grab(index, PageX + ClimbWidth, y - 12, OpeningWidth, 24) || Grab(index, PageX + along * ClimbWidth - 14, y - 12, 28, 24) ? limits.From(kilometres, limits.Settle((foot - Cursor.Y) / ClimbHeight * ClimbTop)) : Nudged(chosen, kilometres, limits)) is { } altitude) {

            Replan(m => m.Climb.FairingAltitude = altitude * 1000);

        }

    }

    private void EditEnding(string stage, MissionDesign mission) {

        var vehicle = Shed.Vehicle;
        var last = vehicle.Stages[^1].Id == stage;
        var now = last ? MissionChoices.Finish(mission, stage) : mission.Ending(stage).Do;
        var ways = MissionChoices.For(vehicle, mission, stage, Shed.Library);

        if (Tiles(PageX, 160, [.. ways.Select(w => (w, MissionChoices.Name(w, last)))], ways.IndexOf(now)) is { } way) {

            Replan(m => MissionChoices.End(m, stage, ways[way], last));

        }

        // Only a landing on something can be called off.
        if (now is not (Endings.Tower or Endings.Pad or Endings.Ship)) {

            return;

        }

        var deciders = MissionChoices.Deciders;

        if (Tabs(PageX, 330, [.. deciders.Select(d => d.Name)], IndexOf(deciders, mission.Ending(stage).Decide)) is { } decide) {

            Replan(m => {

                MissionChoices.End(m, stage, now, last);
                m.Ending(stage).Decide = deciders[decide].Id;

            });

        }

    }

    private static int IndexOf(IReadOnlyList<(string Id, string Name)> choices, string now) {

        for (var i = 0; i < choices.Count; i++) {

            if (choices[i].Id == now) {

                return i;

            }

        }

        return 0;

    }

    private void EditStep(int index, MissionDesign mission) {

        var step = mission.Steps[index];

        // The first burn is always the one to orbit.
        if (index > 0 && Tabs(PageX, 180, StepNames, Array.IndexOf(StepIds, step.Do)) is { } kind) {

            Replan(m => m.Steps[index].Do = StepIds[kind]);

            return;

        }

        switch (step.Do) {

            case "coast":

                if (Dial(PageX + DialRadius, 260, "Duration", step.Minutes, new Limits(0.5, 720, 0.5, Ratio: true), "min", step.Minutes < 10 ? "0.#" : "N0") is { } minutes) {

                    Replan(m => m.Steps[index].Minutes = minutes);

                }

                break;

            case "reach":
            case "change":

                EditOrbit(index, step, mission);

                break;

        }

    }

    // The orbit round the planet, to one scale, with its lowest and its highest point to pull at.
    private void EditOrbit(int index, OrbitStepDesign step, MissionDesign mission) {

        var first = step.Do == "reach";
        var known = first ? MissionChoices.Orbits : MissionChoices.Changes;
        var back = mission.Steps.Exists(s => s.Do == "return");
        var limits = first ? new Limits(0, 2_000, 5) : new Limits(100, 100_000, 100, Ratio: true);
        var now = known.ToList().FindIndex(o => Math.Abs(o.Perigee - step.Perigee) < 1 && Math.Abs(o.Apogee - step.Apogee) < 1 && (!first || back || Math.Abs((o.Inclination ?? 0) - mission.Inclination) < 0.05 || o.Inclination is null && mission.Inclination < 45));
        var pen = PageX - ArrowGap;

        if (Word(ref pen, first ? 180 : 226, [.. known.Select(o => o.Name), .. now < 0 ? ["Custom"] : Array.Empty<string>()], now < 0 ? known.Count : now) is { } orbit && orbit < known.Count) {

            Replan(m => {

                (m.Steps[index].Perigee, m.Steps[index].Apogee) = (known[orbit].Perigee, known[orbit].Apogee);

                if (first) {

                    m.Inclination = known[orbit].Inclination ?? 0;

                }

            });

            return;

        }

        var half = DrawOrbit(step);

        if (Point(OrbitX - half, OrbitY, -1, "Lowest point", step.Perigee / 1000, limits) is { } low) {

            Replan(m => (m.Steps[index].Perigee, m.Steps[index].Apogee) = (low * 1000, Math.Max(m.Steps[index].Apogee, low * 1000)));

        }

        if (Point(OrbitX + half, OrbitY, 1, "Highest point", step.Apogee / 1000, limits with { Least = 100 }) is { } high) {

            Replan(m => (m.Steps[index].Perigee, m.Steps[index].Apogee) = (Math.Min(m.Steps[index].Perigee, high * 1000), high * 1000));

        }

        if (first && !back && Dial(PageX + DialRadius, 540, "Inclination", mission.Inclination, new Limits(0, 145, 0.5), "deg", "0.#", zero: "East") is { } tilt) {

            Replan(m => m.Inclination = tilt);

        }

        if (first) {

            return;

        }

        var places = MissionChoices.Places;

        Caption(PageX, 520, "Start of burn");

        if (Tabs(PageX, 546, [.. places.Select(p => p.Name)], IndexOf(places, step.At)) is { } at) {

            Replan(m => m.Steps[index].At = places[at].Id);

        }

    }

    // Returns half its length, as drawn.
    private double DrawOrbit(OrbitStepDesign step) {

        const int Points = 96;

        var low = EarthRadius + Math.Min(step.Perigee, step.Apogee);
        var high = EarthRadius + Math.Max(step.Perigee, step.Apogee);
        var scale = OrbitReach * 2 / Math.Max(low + high, EarthRadius * 2.6);
        var half = (low + high) / 2;
        var flat = Math.Sqrt(low * high);

        // The whole ellipse in the middle, with the planet off to its near side.
        var planet = OrbitX - (half - low) * scale;

        _ui.Circle(planet, OrbitY, EarthRadius * scale, UiColor.White.Fade(0.16));
        _ui.Ring(planet, OrbitY, EarthRadius * scale, 1.2, UiColor.White.Fade(0.6));

        for (var i = 0; i < Points; i++) {

            var angle = i * Math.Tau / Points;

            _points[i] = new float2((float)(OrbitX + Math.Cos(angle) * half * scale), (float)(OrbitY + Math.Sin(angle) * flat * scale));

        }

        _ui.Polyline(_points.AsSpan(0, Points), 1.5, UiColor.White, closed: true);

        return half * scale;

    }

    // A rule reads as a sentence, and every underlined word of it can be another.
    private void EditRule(RuleDesign rule, int index) {

        const double Step = 46;

        var stages = Shed.Vehicle.Stages;
        var conditions = MissionChoices.Conditions;
        var orders = MissionChoices.Orders;
        var stage = Math.Max(stages.FindIndex(s => s.Id == rule.Stage), 0);
        var condition = conditions.First(c => c.Id == rule.When);
        var order = orders.First(o => o.Id == rule.Then);
        var (x, y) = (PageX, 180.0);

        Say(ref x, y, "On the");

        if (Word(ref x, y, [.. stages.Select(s => s.Name)], stage) is { } on) {

            Replan(m => m.Rules[index].Stage = stages[on].Id);

        }

        (x, y) = (PageX, y + Step);
        Say(ref x, y, "when");

        if (Word(ref x, y, [.. conditions.Select(c => Small(c.Name))], IndexOf(conditions, condition)) is { } when) {

            Replan(m => (m.Rules[index].When, m.Rules[index].Value) = (conditions[when].Id, conditions[when].Usual * conditions[when].Scale));

        }

        Say(ref x, y, condition.Id == "engines" ? "are" : "is");

        if (Word(ref x, y, Sides, rule.Above ? 1 : 0) is { } above) {

            Replan(m => m.Rules[index].Above = above == 1);

        }

        if (Word(ref x, y, rule.Value / condition.Scale, new Limits(condition.Least, condition.Most, condition.Step), condition.Unit, condition.Step < 1 ? "0.0" : "N0") is { } value) {

            Replan(m => m.Rules[index].Value = value * condition.Scale);

        }

        (x, y) = (PageX, y + Step);
        Say(ref x, y, "then");

        if (Word(ref x, y, [.. orders.Select(o => Small(o.Name))], IndexOf(orders, order)) is { } then) {

            Replan(m => (m.Rules[index].Then, m.Rules[index].Amount) = (orders[then].Id, orders[then].Usual));

        }

        if (order.Most <= 0) {

            return;

        }

        var most = order.Id == "engines" ? Math.Max(stages[stage].Engines.Sum(e => e.Count), 2) : order.Most;

        if (Word(ref x, y, rule.Amount, new Limits(order.Least, most, order.Step), order.Unit) is { } amount) {

            Replan(m => m.Rules[index].Amount = amount);

        }

    }

    // As it is written within a sentence.
    private static string Small(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    // Just before the last stage's own ending.
    private void AddStep() {

        var place = 0;

        Replan(m => {

            place = m.Steps.FindIndex(s => s.Do is "return" or "dispose");
            place = place < 0 ? m.Steps.Count : place;
            m.Steps.Insert(place, new OrbitStepDesign { Do = "coast", Minutes = 5, Perigee = 600_000, Apogee = 600_000 });

        });

        (_line, _item, _inside) = (LineOf(MissionPart.Step, place), 0, true);

    }

    private void AddRule() {

        Replan(m => m.Rules.Add(new RuleDesign { Stage = Shed.Vehicle.Stages[0].Id, When = "altitude", Value = 60_000, Then = "throttle", Amount = 70 }));

        (_line, _item, _inside) = (LineOf(MissionPart.Rule, Shed.Mission.Rules.Count - 1), 0, true);

    }

    private int LineOf(MissionPart part, int index) {

        for (var i = 0; i < Shed.Lines.Count; i++) {

            if (Shed.Lines[i].Part == part && Shed.Lines[i].Index == index) {

                return i;

            }

        }

        return 0;

    }

}
