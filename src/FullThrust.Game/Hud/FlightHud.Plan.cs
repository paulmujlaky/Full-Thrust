using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Game.Flight;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The flight drawn from left to right, with a point for all that happens in it; what can be changed about the chosen one stands below.
public sealed partial class FlightHud {

    private enum EventKind {

        Climb,
        Separation,
        Fairing,
        Step,
        Ending,

    }

    // `Stage` belongs to separations and the ending, `Index` to steps.
    private readonly record struct FlightEvent(EventKind Kind, string Name, string Stage = "", int Index = -1);

    // The ground of the drawing over the bottom of the page, how far the first orbit is over it, and how much further each burn goes.
    private const double PlanGround = 390;
    private const double PlanRise = 280;
    private const double PlanStep = 42;

    // Of its width, what the way up to orbit gets.
    private const double PlanClimb = 0.36;

    // Columns below it.
    private const double PlanGap = 60;
    private const int MostSteps = 9;

    private static readonly string[] StepNames = ["Coast", "Change orbit", "Release payload"];
    private static readonly string[] StepIds = ["coast", "change", "release"];
    private static readonly string[] BurnNames = ["Now", "Lowest point", "Highest point", "Equator"];

    private int _event;

    private List<FlightEvent> Events() {

        var (vehicle, mission) = (Shed.Vehicle, Shed.Mission);
        var events = new List<FlightEvent> { new(EventKind.Climb, "Liftoff") };

        if (vehicle.Side is { Count: > 0 } side) {

            events.Add(new FlightEvent(EventKind.Separation, side.Count > 1 ? $"{side.Stage.Name}s separate" : $"{side.Stage.Name} separates", "side"));

        }

        foreach (var stage in MissionChoices.Launcher(vehicle, Shed.Library).SkipLast(1)) {

            events.Add(new FlightEvent(EventKind.Separation, $"{stage.Name} separates", stage.Id));

        }

        if (vehicle.Cargo is { Fairing.Length: > 0 }) {

            events.Add(new FlightEvent(EventKind.Fairing, "Fairing opens"));

        }

        for (var i = 0; i < mission.Steps.Count; i++) {

            // Trims on the way would only crowd the ones that matter.
            if (mission.Steps[i].Do is "return" or "dispose" or "splashdown" or "correct") {

                continue;

            }

            events.Add(new FlightEvent(EventKind.Step, MissionChoices.Name(mission.Steps[i]), Index: i));

        }

        var last = vehicle.Stages[^1].Id;

        events.Add(new FlightEvent(EventKind.Ending, MissionChoices.Name(MissionChoices.Finish(mission, last), true, KitOf(last)), last));

        return events;

    }

    private void DrawPlan() {

        PageTitle("Flight plan");

        var events = Events();

        _event = Math.Clamp(_event + (Pressed(GlfwKey.Right) ? 1 : 0) - (Pressed(GlfwKey.Left) ? 1 : 0), 0, events.Count - 1);

        DrawTimeline(events);

        var chosen = events[_event];
        var top = _ui.Height - PlanGround + 84;

        _ui.Text(Edge, top, 24, Named(chosen.Name), UiColor.White);
        EditEvent(chosen, top + 58);

        var y = Bottom - ButtonHeight / 2 + 6;
        var steps = Shed.Mission.Steps;

        if (!Shed.Mission.Suborbital && !Shed.Mission.Lunar && steps.Count < MostSteps && Link(Edge, y, 18, "Add step")) {

            AddStep(chosen);

        } else if (chosen is { Kind: EventKind.Step, Index: > 0 } && !Shed.Mission.Lunar && Link(Edge + 130, y, 18, "Remove step")) {

            Shed.Change((_, m) => m.Steps.RemoveAt(chosen.Index));
            _event--;

        }

        if (Primary("Done") || Pressed(GlfwKey.Escape)) {

            Leave(HangarPage.Ready);

        }

    }

    // Whether it only goes up and comes back under parachutes, which leaves no way to climb to choose.
    private bool StraightUp => Shed.Mission.Suborbital && EndingOf(Shed.Vehicle.Stages[^1].Id) == Endings.Parachute;

    // After the chosen step, or as the first thing in orbit.
    private void AddStep(FlightEvent after) {

        var steps = Shed.Mission.Steps;
        var end = steps.FindIndex(s => s.Do is "return" or "dispose");
        var place = after.Kind == EventKind.Step ? after.Index + 1 : after.Kind == EventKind.Ending ? end < 0 ? steps.Count : end : Math.Min(1, steps.Count);

        Shed.Change((_, m) => m.Steps.Insert(place, new OrbitStepDesign { Do = "coast", Minutes = 5, Perigee = 600_000, Apogee = 600_000 }));
        _event = Events().FindIndex(e => e.Index == place);

    }

    private void DrawTimeline(List<FlightEvent> events) {

        var ground = _ui.Height - PlanGround;
        var (left, right) = (Edge + 120, _ui.Width - Edge - 70);
        var orbit = events.FindIndex(e => e.Kind == EventKind.Step);

        orbit = orbit < 0 ? events.Count - 1 : orbit;

        var reached = new float2((float)(left + (right - left) * (Shed.Mission.Suborbital ? 0.5 : PlanClimb)), (float)(ground - PlanRise));
        var pad = new float2((float)left, (float)ground);
        var (steep, flat) = (pad + (reached - pad) * new float2(0.14f, 0.55f), pad + (reached - pad) * new float2(0.45f, 1));

        float2 Climb(double share) => UiPath.Curve(pad, steep, flat, reached, (float)share);

        _ui.Line(Edge, ground, _ui.Width - Edge, ground, 1.2, UiColor.White.Fade(0.22));

        Span<float2> places = stackalloc float2[events.Count];

        var steps = Shed.Mission.Steps;
        var level = reached.Y;
        var before = 0.0;

        for (var i = 0; i < events.Count; i++) {

            if (i <= orbit) {

                places[i] = Climb((double)i / orbit);

                if (i == orbit && events[i].Index >= 0) {

                    before = steps[events[i].Index].Apogee;

                }

                continue;

            }

            // A burn shows in where the next point is.
            if (events[i - 1].Index is >= 0 and var done && steps[done].Do == "change") {

                level -= (float)(Math.Sign(steps[done].Apogee + steps[done].Perigee - before * 2) * PlanStep);
                before = (steps[done].Apogee + steps[done].Perigee) / 2;

            }

            if (events[i - 1].Index is >= 0 and var gone && MissionChoices.IsFixed(steps[gone])) {

                level -= steps[gone].Do is "moon" or "flyby" ? (float)PlanStep : 0;
                before = steps[gone].Do is "capture" or "distant" ? (steps[gone].Apogee + steps[gone].Perigee) / 2 : before;

            }

            places[i] = new float2((float)(reached.X + (right - reached.X) * (i - orbit) / (events.Count - 1 - orbit)), Math.Clamp(level, reached.Y - 70, reached.Y + 80));

        }

        // The last stage comes down, fades out on the way, or goes on past the edge.
        var end = EndingOf(events[^1].Stage);

        if (end is Endings.Tower or Endings.Sea or Endings.Pad or Endings.Parachute) {

            places[^1].Y = (float)ground;

        } else if (end == Endings.Expend) {

            places[^1].Y = Math.Min(places[^2].Y + 110, (float)ground - 60);

        }

        for (var i = 0; i <= 48; i++) {

            _points[i] = Climb(i / 48.0);

        }

        _ui.Polyline(_points.AsSpan(0, 49), 2.2, UiColor.White);

        for (var i = orbit; i < events.Count - 1; i++) {

            var bend = new float2((places[i + 1].X - places[i].X) * (i == events.Count - 2 && end != Endings.Stay ? 0.75f : 0.5f), 0);
            var falls = i == events.Count - 2 && end != Endings.Stay;

            for (var p = 0; p <= 32; p++) {

                _points[p] = UiPath.Curve(places[i], places[i] + bend, falls ? places[i + 1] - new float2(bend.X * 0.05f, (places[i + 1].Y - places[i].Y) * 0.5f) : places[i + 1] - bend, places[i + 1], p / 32f);

            }

            _ui.Polyline(_points.AsSpan(0, 33), 2.2, UiColor.White);

        }

        if (end == Endings.Stay) {

            _ui.Line(places[^1].X, places[^1].Y, _ui.Width - 10, places[^1].Y, 2.2, UiColor.White.Fade(0.4));

        }

        DrawReturns(events, places, ground);
        DrawEvents(events, places, orbit);

    }

    // Where the stages that are dropped on the way come down.
    private void DrawReturns(List<FlightEvent> events, ReadOnlySpan<float2> places, double ground) {

        var before = (Way: "", X: 0.0);

        for (var i = 0; i < events.Count; i++) {

            var way = events[i].Kind == EventKind.Separation ? EndingOf(events[i].Stage) : Endings.Expend;

            if (way == Endings.Expend) {

                continue;

            }

            var home = way == Endings.Tower || way == Endings.Pad && !Shed.Library.Site(Shed.Mission.Site).Downrange;
            var from = places[i];
            var to = new float2(home ? places[0].X + 96 : Math.Max(from.X + 170, places[0].X + 290), (float)ground);

            for (var p = 0; p <= 32; p++) {

                _points[p] = UiPath.Curve(from, from + new float2(home ? 80 : 60, -50), to + new float2(home ? 40 : -20, -170), to, p / 32f);

            }

            _ui.Polyline(_points.AsSpan(0, 33), 1.6, UiColor.White.Fade(0.6), dash: 6, gap: 6);
            _ui.Circle(to.X, to.Y, 4, UiColor.White.Fade(0.8));

            // Two that end alike at one place share its name.
            if (before != (way, to.X)) {

                _ui.Text(to.X, to.Y + 28, 16, Named(MissionChoices.Name(way, false, KitOf(events[i].Stage))), UiColor.White.Fade(0.62), UiAlign.Middle);

            }

            before = (way, to.X);

        }

    }

    private void DrawEvents(List<FlightEvent> events, ReadOnlySpan<float2> places, int orbit) {

        var crowded = events.Count > orbit + 1 && places[orbit + 1].X - places[orbit].X < 170;

        for (var i = 0; i < events.Count; i++) {

            var (place, name) = (places[i], Named(events[i].Name));
            var width = _ui.Measure(16, name);
            var aside = i > 0 && i < orbit;
            var falls = i == events.Count - 1 && place.Y > places[i - 1].Y + 1;
            var low = i == 0 || falls || crowded && i > orbit && (i - orbit) % 2 == 1 && place.Y < _ui.Height - PlanGround - 40;
            var (x, y) = aside ? (place.X - 18 - width, place.Y - 4) : (place.X - width / 2, place.Y + (low ? 30 : -22));
            var over = Over(place.X - 22, place.Y - 22, 44, 44) || Over(x - 8, y - 20, width + 16, 30);
            var glow = Ease("event", i, over || i == _event ? 1 : 0, 0);
            var chosen = Ease("event mark", i, i == _event ? 1 : 0);

            _ui.Circle(place.X, place.Y, 5.5 + glow * 1.5 + chosen * 2, UiColor.White);

            if (chosen > 0) {

                _ui.Circle(place.X, place.Y, 9 * chosen, UiColor.Accent);

            }

            _ui.Text(x, y, 16, name, UiColor.White.Fade(0.62 + 0.38 * glow));

            if (over && Clicked(0, 0, _ui.Width, _ui.Height)) {

                _event = i;

            }

        }

    }

    private void EditEvent(FlightEvent chosen, double y) {

        var mission = Shed.Mission;

        switch (chosen.Kind) {

            case EventKind.Climb:

                var styles = MissionChoices.Styles;
                var climb = mission.Climb;

                if (!StraightUp && Pills("climb", Column(0), y + 26, [.. styles.Select(s => s.Name)], Math.Max(styles.ToList().FindIndex(s => s.Id == climb.Style), 0)) is { } style) {

                    Shed.Change((_, m) => m.Climb.Style = styles[style].Id);

                }

                if (!StraightUp) {

                    _ui.Text(Column(0), y - 6, 17, "Climb", UiColor.White.Fade(0.62));

                }

                var column = StraightUp ? 0 : 1;

                if (Cell(column, y, "Highest acceleration", climb.MaxLoad, new Limits(2, 8, 0.1), v => Said(v, "0.0", "g")) is { } load) {

                    Shed.Change((_, m) => m.Climb.MaxLoad = load);

                }

                if (Cell(column + 1, y, "Highest air pressure", climb.MaxPressure / 1000, new Limits(0, 60, 1), v => v > 0 ? Said(v, "N0", "kPa") : "No limit") is { } pressure) {

                    Shed.Change((_, m) => m.Climb.MaxPressure = pressure * 1000);

                }

                break;

            case EventKind.Fairing:

                if (Cell(0, y, "Height", mission.Climb.FairingAltitude / 1000, new Limits(60, 200, 5), v => Said(v, "N0", "km")) is { } height) {

                    Shed.Change((_, m) => m.Climb.FairingAltitude = height * 1000);

                }

                break;

            case EventKind.Separation or EventKind.Ending:

                EditReturn(chosen, y);

                break;

            case EventKind.Step:

                EditStep(chosen.Index, mission.Steps[chosen.Index], y);

                break;

        }

    }

    private void EditReturn(FlightEvent chosen, double y) {

        var last = chosen.Kind == EventKind.Ending;
        var ways = MissionChoices.For(Shed.Preset, Shed.Mission, chosen.Stage, Shed.Library);
        var now = EndingOf(chosen.Stage);

        _ui.Text(Edge, y - 6, 17, "Afterwards", UiColor.White.Fade(0.62));

        if (Pills("ending", Edge, y + 26, [.. ways.Select(w => MissionChoices.Name(w, last, KitOf(chosen.Stage)))], ways.IndexOf(now)) is { } way) {

            Shed.Change((_, m) => MissionChoices.End(m, chosen.Stage, ways[way], last));

        }

        // Only a landing on something can be called off.
        if (now is not (Endings.Tower or Endings.Pad or Endings.Ship)) {

            return;

        }

        var deciders = MissionChoices.Deciders;
        var x = Middle + 40;

        _ui.Text(x, y - 6, 17, "Before landing", UiColor.White.Fade(0.62));

        if (Pills("decider", x, y + 26, [.. deciders.Select(d => d.Name)], Math.Max(deciders.ToList().FindIndex(d => d.Id == Shed.Mission.Ending(chosen.Stage).Decide), 0)) is { } decider) {

            Shed.Change((_, m) => {

                MissionChoices.End(m, chosen.Stage, now, last);
                m.Ending(chosen.Stage).Decide = deciders[decider].Id;

            });

        }

    }

    private void EditStep(int index, OrbitStepDesign step, double y) {

        // The first burn is always the one to orbit.
        if (index > 0 && !Shed.Mission.Lunar && Pills("step", Column(2), y - 66, StepNames, Array.IndexOf(StepIds, step.Do)) is { } kind) {

            Shed.Change((_, m) => m.Steps[index].Do = StepIds[kind]);

            return;

        }

        if (step.Do == "coast" && Cell(0, y, "Duration", step.Minutes, new Limits(0.5, 720, 0.5, Ratio: true), v => Said(v, v < 10 ? "0.#" : "N0", "min")) is { } minutes) {

            Shed.Change((_, m) => m.Steps[index].Minutes = minutes);

        }

        if (step.Do is "moon" or "home" or "land" && Cell(0, y, step.Do == "land" ? "Time on the Moon" : "Travel time", step.Hours, step.Do == "land" ? new Limits(2, 75, 0.5) : new Limits(50, 120, 1), v => Said(v, "0.#", "h")) is { } hours) {

            Shed.Change((_, m) => m.Steps[index].Hours = hours);

        }

        if (step.Do == "land") {

            if (Cell(1, y, "Latitude", step.Latitude, new Limits(-30, 30, 0.1), v => Compass(v, "N", "S")) is { } latitude) {

                Shed.Change((_, m) => m.Steps[index].Latitude = latitude);

            }

            if (Cell(2, y, "Longitude", step.Longitude, new Limits(-60, 60, 0.1), v => Compass(v, "E", "W")) is { } longitude) {

                Shed.Change((_, m) => m.Steps[index].Longitude = longitude);

            }

        }

        if (step.Do is not ("reach" or "change" or "capture")) {

            return;

        }

        if (StraightUp) {

            if (Cell(0, y, "Height", step.Apogee / 1000, new Limits(80, 120, 1), v => Said(v, "N0", "km")) is { } top) {

                Shed.Change((_, m) => m.Steps[index].Apogee = top * 1000);

            }

            return;

        }

        var first = step.Do == "reach";
        var limits = first ? new Limits(100, 1_000, 5) : step.Do == "capture" ? new Limits(20, 10_000, 1, Ratio: true) : new Limits(100, 100_000, 100, Ratio: true);

        if (Cell(0, y, "Lowest point", step.Perigee / 1000, limits with { Least = first && step.Perigee <= 0 ? 0 : limits.Least }, v => Said(v, "N0", "km")) is { } low) {

            Shed.Change((_, m) => (m.Steps[index].Perigee, m.Steps[index].Apogee) = (low * 1000, Math.Max(m.Steps[index].Apogee, low * 1000)));

        }

        if (Cell(1, y, "Highest point", step.Apogee / 1000, limits, v => Said(v, "N0", "km")) is { } high) {

            Shed.Change((_, m) => (m.Steps[index].Perigee, m.Steps[index].Apogee) = (Math.Min(m.Steps[index].Perigee, high * 1000), high * 1000));

        }

        if (step.Do == "change") {

            _ui.Text(Column(2), y - 6, 17, "Burn at", UiColor.White.Fade(0.62));

            if (Pills("burn", Column(2), y + 26, BurnNames, Math.Max(MissionChoices.Places.ToList().FindIndex(p => p.Id == step.At), 0)) is { } at) {

                Shed.Change((_, m) => m.Steps[index].At = MissionChoices.Places[at].Id);

            }

        } else if (first && !Shed.Mission.Steps.Exists(s => s.Do == "return") && Cell(2, y, "Tilt from the equator", Shed.Mission.Inclination, new Limits(0, 145, 0.5), v => v > 0 ? Said(v, "0.#", "°") : "Due east") is { } tilt) {

            Shed.Change((_, m) => m.Inclination = tilt);

        }

    }

    private double ColumnWidth => (_ui.Width - Edge * 2 - PlanGap * 2) / 3;

    private double Column(int column) => Edge + column * (ColumnWidth + PlanGap);

    // A slider with its name and its value over it.
    private double? Cell(int column, double y, string label, double value, in Limits limits, Func<double, string> say) {

        var x = Column(column);
        var (changed, seen) = Slider(label, 0, x, x + ColumnWidth, y + 26, value, limits);

        _ui.Text(x, y - 6, 17, label, UiColor.White.Fade(0.62));
        _ui.Text(x + ColumnWidth, y - 6, 17, say(seen), UiColor.White, UiAlign.Right);

        return changed;

    }

    private static string Compass(double degrees, string ahead, string behind) => $"{Said(Math.Abs(degrees), "0.0", "°")} {(degrees < 0 ? behind : ahead)}";

    private static string Said(double value, string format, string unit) => value.ToString(format, CultureInfo.InvariantCulture) + (unit == "°" ? "" : " ") + unit;

}
