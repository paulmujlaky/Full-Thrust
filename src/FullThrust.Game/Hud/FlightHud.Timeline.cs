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
    private const double SketchY = 610;
    private const double SketchReach = 96;

    private const double EarthRadius = 6_371_000;

    private static readonly string[] StepNames = ["Coast", "Change orbit", "Release payload"];
    private static readonly string[] StepIds = ["coast", "change", "release"];
    private static readonly string[] Sides = ["Under", "Over"];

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

            (_line, _row, _inRows) = (clicked, 0, false);

        }

        var foot = TimelineY + LineOffset(lines.Count - 1) + LineStep * 1.6;
        var step = Place(TimelineX, foot, 160, "Add a step", "", _line == lines.Count, add: true);
        var rule = Place(TimelineX + 190, foot, 160, "Add a rule", "", _line == lines.Count + 1, add: true);

        BeginRows(PageX, TimelineY + 10);

        if (_line < lines.Count) {

            DrawLineRows(lines[_line], mission);

        }

        DrawProblems();
        DrawRehearsal();

        var adding = !_inRows && _typing is null && _line >= lines.Count && Pressed(GlfwKey.Enter);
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

        } else if (Answered(rename, GlfwKey.R, PromptLine)) {

            _typing = mission.Name;

        } else if (Answered(rename + 1, GlfwKey.V, PromptLine)) {

            Turn(HangarPage.Vehicle);

        } else if (leave || Hit(rename + 2, PromptLine)) {

            Turn(HangarPage.Choice);

        }

    }

    // How far the rehearsal is, or how it went.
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

        "Rehearsing ".CopyTo(text);

        var share = Write(text[11..], hangar.Progress * 100, 0);

        text[11 + share.Length] = '%';
        _ui.Text(_ui.Width - Margin, PromptLine, 17, text[..(12 + share.Length)], UiColor.White.Fade(0.6), UiAlign.Right);

    }

    private void DrawLineRows(OutlineLine line, MissionDesign mission) {

        switch (line.Part) {

            case MissionPart.Site:

                DrawSiteRows(mission);

                break;

            case MissionPart.Climb:

                DrawClimbRows(mission.Climb);

                break;

            case MissionPart.Ending:

                DrawEndingRows(line.Stage, mission);

                break;

            case MissionPart.Step:

                DrawStepRows(line.Index, mission);

                break;

            case MissionPart.Rule:

                DrawRuleRows(mission.Rules[line.Index], line.Index);

                break;

        }

    }

    private void DrawSiteRows(MissionDesign mission) {

        var first = Shed.Vehicle.Stages[0].Kit;
        var sites = Shed.Library.Sites.FindAll(s => s.Fits.Contains(first) || s.Id == mission.Site);

        if (Choose("Launch site", [.. sites.Select(s => s.Name)], sites.FindIndex(s => s.Id == mission.Site)) is { } site) {

            Replan(m => m.Site = sites[site].Id);

        }

    }

    private void DrawClimbRows(ClimbDesign climb) {

        if (Pick("Path", MissionChoices.Styles, climb.Style) is { } style) {

            Replan(m => m.Climb.Style = style);

        }

        if (Slide("Most load", climb.MaxLoad, 2, 8, 0.1, "g", "0.0") is { } load) {

            Replan(m => m.Climb.MaxLoad = load);

        }

        if (Slide("Most air pressure", climb.MaxPressure / 1000, 0, 60, 1, "kPa", zero: "Any") is { } pressure) {

            Replan(m => m.Climb.MaxPressure = pressure * 1000);

        }

        if (Shed.Vehicle.Cargo is { Fairing.Length: > 0 } && Slide("Fairing opens at", climb.FairingAltitude / 1000, 60, 200, 5, "km") is { } altitude) {

            Replan(m => m.Climb.FairingAltitude = altitude * 1000);

        }

    }

    private void DrawEndingRows(string stage, MissionDesign mission) {

        var vehicle = Shed.Vehicle;
        var last = vehicle.Stages[^1].Id == stage;
        var now = last ? MissionChoices.Finish(mission, stage) : mission.Ending(stage).Do;
        var ways = MissionChoices.For(vehicle, mission, stage, Shed.Library);

        if (Choose("Recovery", [.. ways.Select(w => MissionChoices.Name(w, last))], ways.IndexOf(now)) is { } way) {

            Replan(m => MissionChoices.End(m, stage, ways[way], last));

        }

        // Only a landing on something can be called off.
        if (now is not (Endings.Tower or Endings.Pad or Endings.Ship)) {

            return;

        }

        if (Pick("Decision", MissionChoices.Deciders, mission.Ending(stage).Decide) is { } decide) {

            Replan(m => {

                MissionChoices.End(m, stage, now, last);
                m.Ending(stage).Decide = decide;

            });

        }

    }

    private void DrawStepRows(int index, MissionDesign mission) {

        var step = mission.Steps[index];

        // The first burn is always the one to orbit.
        if (index > 0) {

            if (Choose("Step", StepNames, Array.IndexOf(StepIds, step.Do)) is { } kind) {

                Replan(m => m.Steps[index].Do = StepIds[kind]);

                return;

            }

            var steps = mission.Steps.Count(s => s.Do is not ("return" or "dispose"));

            if (steps > 2 && Choose("Order", [.. Enumerable.Range(1, steps - 1).Select(n => $"{n} of {steps - 1}")], index - 1) is { } place) {

                Replan(m => {

                    var moved = m.Steps[index];

                    m.Steps.RemoveAt(index);
                    m.Steps.Insert(place + 1, moved);

                });

                _line += place + 1 - index;

                return;

            }

        }

        switch (step.Do) {

            case "coast":

                if (Slide("For", step.Minutes, 0.5, 720, 0.5, "min", step.Minutes < 10 ? "0.#" : "N0", ratio: true) is { } minutes) {

                    Replan(m => m.Steps[index].Minutes = minutes);

                }

                break;

            case "reach":
            case "change":

                DrawOrbitRows(index, step, mission);

                break;

        }

    }

    private void DrawOrbitRows(int index, OrbitStepDesign step, MissionDesign mission) {

        var first = step.Do == "reach";
        var known = first ? MissionChoices.Orbits : MissionChoices.Changes;
        var back = mission.Steps.Exists(s => s.Do == "return");
        var most = first ? 2_000 : 100_000;
        var now = known.ToList().FindIndex(o => Math.Abs(o.Perigee - step.Perigee) < 1 && Math.Abs(o.Apogee - step.Apogee) < 1 && (!first || back || Math.Abs((o.Inclination ?? 0) - mission.Inclination) < 0.05 || o.Inclination is null && mission.Inclination < 45));

        if (Choose("Orbit", [.. known.Select(o => o.Name), "Your own"], now < 0 ? known.Count : now) is { } orbit && orbit < known.Count) {

            Replan(m => {

                (m.Steps[index].Perigee, m.Steps[index].Apogee) = (known[orbit].Perigee, known[orbit].Apogee);

                if (first) {

                    m.Inclination = known[orbit].Inclination ?? 0;

                }

            });

            return;

        }

        if (Slide("Lowest", step.Perigee / 1000, first ? 0 : 100, most, first ? 5 : 100, "km", ratio: !first) is { } low) {

            Replan(m => (m.Steps[index].Perigee, m.Steps[index].Apogee) = (low * 1000, Math.Max(m.Steps[index].Apogee, low * 1000)));

        }

        if (Slide("Highest", step.Apogee / 1000, 100, most, first ? 5 : 100, "km", ratio: !first) is { } high) {

            Replan(m => (m.Steps[index].Perigee, m.Steps[index].Apogee) = (Math.Min(m.Steps[index].Perigee, high * 1000), high * 1000));

        }

        if (first && !back && Slide("Tilt", mission.Inclination, 0, 145, 0.5, "°", "0.#", zero: "Due east") is { } tilt) {

            Replan(m => m.Inclination = tilt);

        }

        if (!first && Pick("Burn at", MissionChoices.Places, step.At) is { } at) {

            Replan(m => m.Steps[index].At = at);

        }

        DrawSketch(PageX + ArrowRight / 2 + 60, step);

    }

    // The planet and the orbit round it, to one scale.
    private void DrawSketch(double x, OrbitStepDesign step) {

        const int Points = 96;

        var low = EarthRadius + Math.Min(step.Perigee, step.Apogee);
        var high = EarthRadius + Math.Max(step.Perigee, step.Apogee);
        var scale = SketchReach * 2 / Math.Max(low + high, EarthRadius * 2.6);
        var half = (low + high) / 2;
        var off = half - low;
        var flat = Math.Sqrt(low * high);

        // The whole ellipse in the middle, with the planet off to its near side.
        var planet = x - off * scale;

        _ui.Circle(planet, SketchY, EarthRadius * scale, UiColor.White.Fade(0.16));
        _ui.Ring(planet, SketchY, EarthRadius * scale, 1.2, UiColor.White.Fade(0.6));

        for (var i = 0; i < Points; i++) {

            var angle = i * Math.Tau / Points;

            _points[i] = new float2((float)(x + Math.Cos(angle) * half * scale), (float)(SketchY + Math.Sin(angle) * flat * scale));

        }

        _ui.Polyline(_points.AsSpan(0, Points), 1.5, UiColor.White, closed: true);

    }

    private void DrawRuleRows(RuleDesign rule, int index) {

        var stages = Shed.Vehicle.Stages;
        var conditions = MissionChoices.Conditions;
        var orders = MissionChoices.Orders;
        var stage = Math.Max(stages.FindIndex(s => s.Id == rule.Stage), 0);
        var condition = conditions.First(c => c.Id == rule.When);
        var order = orders.First(o => o.Id == rule.Then);

        if (Choose("On", [.. stages.Select(s => s.Name)], stage) is { } on) {

            Replan(m => m.Rules[index].Stage = stages[on].Id);

        }

        if (Choose("When", [.. conditions.Select(c => c.Name)], IndexOf(conditions, condition)) is { } when) {

            Replan(m => (m.Rules[index].When, m.Rules[index].Value) = (conditions[when].Id, conditions[when].Usual * conditions[when].Scale));

        }

        if (Choose("Is", Sides, rule.Above ? 1 : 0) is { } above) {

            Replan(m => m.Rules[index].Above = above == 1);

        }

        if (Slide("", rule.Value / condition.Scale, condition.Least, condition.Most, condition.Step, condition.Unit, condition.Step < 1 ? "0.0" : "N0") is { } value) {

            Replan(m => m.Rules[index].Value = value * condition.Scale);

        }

        if (Choose("Then", [.. orders.Select(o => o.Name)], IndexOf(orders, order)) is { } then) {

            Replan(m => (m.Rules[index].Then, m.Rules[index].Amount) = (orders[then].Id, orders[then].Usual));

        }

        if (order.Most > 0 && Slide("", rule.Amount, order.Least, order.Id == "engines" ? Math.Max(Shed.Vehicle.Stages[stage].Engines.Sum(e => e.Count), 2) : order.Most, order.Step, order.Unit) is { } amount) {

            Replan(m => m.Rules[index].Amount = amount);

        }

    }

    // One of a few kept under a name of their own.
    private string? Pick(string label, IReadOnlyList<(string Id, string Name)> choices, string now) {

        var names = new string[choices.Count];
        var at = 0;

        for (var i = 0; i < choices.Count; i++) {

            names[i] = choices[i].Name;
            at = choices[i].Id == now ? i : at;

        }

        return Choose(label, names, at) is { } next ? choices[next].Id : null;

    }

    // Just before the last stage's own ending.
    private void AddStep() {

        var place = 0;

        Replan(m => {

            place = m.Steps.FindIndex(s => s.Do is "return" or "dispose");
            place = place < 0 ? m.Steps.Count : place;
            m.Steps.Insert(place, new OrbitStepDesign { Do = "coast", Minutes = 5, Perigee = 600_000, Apogee = 600_000 });

        });

        (_line, _row, _inRows) = (LineOf(MissionPart.Step, place), 0, true);

    }

    private void AddRule() {

        Replan(m => m.Rules.Add(new RuleDesign { Stage = Shed.Vehicle.Stages[0].Id, When = "altitude", Value = 60_000, Then = "throttle", Amount = 70 }));

        (_line, _row, _inRows) = (LineOf(MissionPart.Rule, Shed.Mission.Rules.Count - 1), 0, true);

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
