using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The way to a flight: home, a rocket, a mission, and what can be changed about the two before the launch.
public sealed partial class FlightHud {

    // Of the rockets side by side: the room each gets, how tall the tallest in sight is drawn, and how far over the bottom they stand.
    private const double RocketPitch = 340;
    private const double RocketHeight = 420;
    private const double RocketFoot = 290;
    private const double RocketAside = 60;

    // Drawn where the way parts between choosing and building one: some to choose from, and one that comes apart.
    private const double StartHeight = 470;
    private const string StartWhole = "falcon-heavy";

    private static readonly string[] StartRow = ["falcon-9", "saturn-v", "space-shuttle", "starship-v3", "soyuz"];

    // The companies in a row under the title.
    private const double MakerBase = 158;
    private const double MakerGap = 40;

    private const double MissionHeight = 64;
    private const double MissionWidth = 520;

    private Hangar Shed => _session.Hangar;

    // The first rocket and the first mission in sight, and the rocket last chosen of each company.
    private int _firstRocket;
    private int _firstMission;
    private readonly Dictionary<string, string> _chosenOf = [];

    // The company whose rockets and the mission whose path are drawn; another's comes up once this one's has gone.
    private string _drawnMaker = "";
    private MissionDesign? _drawnMission;

    private const double SwapTime = 0.05;

    private void DrawHangar() {

        Rise();

        switch (_session.Page) {

            case HangarPage.Home:

                DrawHome();

                break;

            case HangarPage.Start:

                DrawStart();

                break;

            case HangarPage.Rocket:

                DrawRockets();

                break;

            case HangarPage.Build:

                DrawBuild();

                break;

            case HangarPage.Site:

                DrawSites();

                break;

            case HangarPage.Mission:

                DrawMissions();

                break;

            case HangarPage.Ready:

                DrawReady();

                break;

            case HangarPage.Plan:

                DrawPlan();

                break;

        }

    }

    private void DrawHome() {

        // Low, over the dark of the Earth, which leaves the horizon free.
        var y = Bottom - 210;

        _ui.Text(Edge, y, 48, Title, UiColor.White);

        if (Link(Edge, y + 80, 24, "Fly", strong: true) || Pressed(GlfwKey.Enter)) {

            Leave(HangarPage.Start);

        } else if (Link(Edge, y + 142, 24, "Settings")) {

            Leave(GameScreen.Settings);

        } else if (Link(Edge, y + 204, 24, "Quit")) {

            _session.Quit = true;

        }

    }

    // Two ways to a rocket, each half of the page.
    private void DrawStart() {

        var foot = _ui.Height - RocketFoot;
        var half = Middle - Edge;

        double Side(int which) => Ease("way", which, Over(Edge + which * half, TitleBase, half, Bottom - ButtonHeight - TitleBase) ? 1 : 0, 0, 0.12);

        for (var which = 0; which < 2; which++) {

            var glow = Side(which);
            var x = Edge + (which + 0.5) * half;
            var color = UiColor.White.Fade(0.55 + 0.45 * glow);

            if (which == 0) {

                DrawRow(x, foot, half - 80, 1.3 + 0.4 * glow, color);

            } else {

                DrawApart(x, foot, 1.3 + 0.4 * glow, 0.7 + 0.3 * glow, color);

            }

            _ui.Text(x, foot + 84, 30, which == 0 ? "Choose A Rocket" : "Build Your Own", color, UiAlign.Middle);

        }

        if (GoBack()) {

            Leave(HangarPage.Home);

        } else if (Clicked(Edge, TitleBase, half, Bottom - ButtonHeight - TitleBase)) {

            Leave(HangarPage.Rocket);

        } else if (Clicked(Middle, TitleBase, half, Bottom - ButtonHeight - TitleBase)) {

            Leave(() => _session.OpenShop(Anew(null)));

        }

    }

    // Some rockets side by side, to one scale.
    private void DrawRow(double x, double foot, double width, double line, UiColor color) {

        const double Apart = 34;

        var rockets = StartRow.Select(id => Shed.Catalog.Vehicle(id)).OfType<VehicleDesign>().Select(Shed.Sketch).OfType<VehicleDefinition>().ToList();

        if (rockets.Count == 0) {

            return;

        }

        var scale = Math.Min(StartHeight / rockets.Max(Tall), (width - Apart * (rockets.Count - 1)) / rockets.Sum(Wide));
        var at = x - (rockets.Sum(Wide) * scale + Apart * (rockets.Count - 1)) / 2;

        foreach (var rocket in rockets) {

            DrawOutline(rocket, at + Wide(rocket) * scale / 2, foot, scale, line, color);
            at += Wide(rocket) * scale + Apart;

        }

    }

    // One rocket taken to pieces, which draw a little further away from each other the more it is open.
    private void DrawApart(double x, double foot, double line, double open, UiColor color) {

        const double Apart = 46;

        if (Shed.Catalog.Vehicle(StartWhole) is not { } design || Shed.Sketch(design) is not { } vehicle) {

            return;

        }

        var art = _art.For(vehicle);
        var stages = Own(vehicle).ToList();
        var steps = stages.Count(s => !s.Side);
        var scale = (StartHeight - Apart * steps) / Tall(vehicle);
        var lift = 0.0;

        foreach (var stage in stages) {

            var aside = Beside(vehicle, stage.Index);
            var y = foot - stage.Base * scale - lift * Apart * open;

            DrawStage(art[stage.Index], x + aside * scale + Math.Sign(aside) * Apart * open, y, scale, line, color, hangs: true, BodyFill);
            lift += stage.Side ? 0 : 1;

            if (vehicle.CrownOn(stage.Index) is { } crown) {

                DrawCrown(crown, x, foot - lift * Apart * open, scale, line, color, BodyFill);

            }

        }

    }

    private void DrawRockets() {

        PageTitle("Choose a rocket");

        DrawMakers();

        var maker = Shed.Vehicle.Manufacturer;

        if (_age <= _step) {

            _drawnMaker = maker;

        }

        var up = Swapped("company", _drawnMaker == maker);

        if (_drawnMaker != maker && up <= 0) {

            _drawnMaker = maker;
            _firstRocket = 0;

            foreach (var key in _eased.Keys.Where(k => k.What is "rockets" or "rocket lit" or "rocket mark").ToList()) {

                _eased.Remove(key);

            }

        }

        var settled = _drawnMaker == maker;
        var rockets = Shed.Vehicles.Where(v => v.Manufacturer == _drawnMaker).ToList();
        var now = rockets.FindIndex(v => v.Id == Shed.Vehicle.Id);
        var fit = Math.Min((int)((_ui.Width - (Edge + RocketAside) * 2) / RocketPitch), rockets.Count);

        if (_age <= _step) {

            _firstRocket = now - fit / 2;

        }

        var next = now + (Pressed(GlfwKey.Right) ? 1 : 0) - (Pressed(GlfwKey.Left) ? 1 : 0);

        if (settled && next != now && next >= 0 && next < rockets.Count) {

            Shed.Choose(rockets[next]);
            _firstRocket = Math.Clamp(_firstRocket, next - fit + 1, next);

        }

        TakesScroll = true;
        _firstRocket = Math.Clamp(_firstRocket - Math.Sign(_input.Scroll), 0, rockets.Count - fit);

        var foot = _ui.Height - RocketFoot;
        var offset = Ease("rockets", 0, _firstRocket, time: 0.12);
        var left = Middle - fit * RocketPitch / 2;

        // All to one scale, which follows the tallest in sight, so that small ones do not vanish beside each other.
        var seen = rockets.Skip(_firstRocket).Take(fit).Select(Shed.Sketch).Where(v => v is not null).ToList();
        var scale = Ease("rockets", 1, seen.Count == 0 ? 1 : seen.Min(v => Math.Min(RocketHeight / Tall(v!), (RocketPitch - 60) / Wide(v!))), time: 0.12);

        _ui.Line(Edge, foot, _ui.Width - Edge, foot, 1.2, UiColor.White.Fade(0.22));

        // A company's come and go together.
        var opacity = _ui.Opacity;

        _ui.Opacity = opacity * up;

        for (var i = Math.Max((int)offset - 1, 0); i < Math.Min(offset + fit + 1, rockets.Count); i++) {

            var place = i - offset;
            var there = Smooth(1 - Math.Max(-place, place - (fit - 1)) * 1.5);

            if (there > 0) {

                DrawRocket(rockets[i], i, left + (place + 0.5) * RocketPitch, foot, scale, there, i == now, settled);

            }

        }

        _ui.Opacity = opacity;
        DrawScroll(rockets.Count, fit, offset, foot);

        if (GoBack()) {

            Leave(HangarPage.Start);

        } else if (Primary("Continue", Shed.Missions.Count > 0)) {

            Leave(Shed.Sites.Count > 1 ? HangarPage.Site : HangarPage.Mission);

        }

    }

    // Whose rockets are shown is whose the chosen one is.
    private void DrawMakers() {

        var now = Shed.Vehicle.Manufacturer;
        var makers = Shed.Vehicles.Select(v => v.Manufacturer).Distinct().ToList();
        var x = Edge;
        var line = (X: 0.0, Width: 0.0);

        _chosenOf[now] = Shed.Vehicle.Id;

        for (var i = 0; i < makers.Count; i++) {

            var (name, width) = (Named(makers[i]), _ui.Measure(20, Named(makers[i])));
            var over = Over(x - MakerGap / 2, MakerBase - 32, width + MakerGap, 52);
            var glow = Ease("maker", i, makers[i] == now ? 1 : over ? 0.6 : 0);

            _ui.Text(x, MakerBase, 20, name, UiColor.White.Fade(0.5 + 0.5 * glow));

            if (makers[i] == now) {

                line = (x, width);

            } else if (Clicked(x - MakerGap / 2, MakerBase - 32, width + MakerGap, 52)) {

                var rockets = Shed.Vehicles.Where(v => v.Manufacturer == makers[i]).ToList();

                Shed.Choose(rockets.Find(v => v.Id == _chosenOf.GetValueOrDefault(makers[i])) ?? rockets[0]);

            }

            x += width + MakerGap;

        }

        if (line.Width > 0) {

            _ui.Rect(Ease("maker line", 0, line.X), MakerBase + 11, Ease("maker line", 1, line.Width), 2, UiColor.Accent);

        }

    }

    private void DrawRocket(VehicleDesign rocket, int index, double x, double foot, double scale, double there, bool chosen, bool settled) {

        var (left, top, high) = (x - RocketPitch / 2 + 10, foot - RocketHeight, RocketHeight + 100);
        var over = Over(left, top, RocketPitch - 20, high);
        var glow = Ease("rocket lit", index, chosen ? 1 : over ? 0.6 : 0);
        var color = UiColor.White.Fade(there * (0.55 + 0.45 * glow));

        if (Shed.Sketch(rocket) is { } vehicle) {

            DrawOutline(vehicle, x, foot, scale, 1.3 + 0.4 * glow, color);

        }

        var mark = Ease("rocket mark", index, chosen ? 1 : 0) * _ui.Measure(20, Named(rocket.Name)) / 2;

        _ui.Text(x, foot + 42, 20, Named(rocket.Name), color, UiAlign.Middle);

        if (mark > 0.5) {

            _ui.Line(x - mark, foot + 53, x + mark, foot + 53, 2, UiColor.Accent.Fade(there));

        }

        var reach = rocket.Capacity > 0 ? string.Create(CultureInfo.InvariantCulture, $"Up to {rocket.Capacity / 1000:0.#} t to orbit") : rocket.Own ? "Not finished" : "Suborbital";

        _ui.Text(x, foot + 80, 16, reach, UiColor.White.Fade(there * 0.62), UiAlign.Middle);

        if (settled && there > 0.9 && !chosen && Clicked(left, top, RocketPitch - 20, high)) {

            Shed.Choose(rocket);

        }

    }

    // How much of something is to be seen that goes before another takes its place, which then comes up.
    private double Swapped(string what, bool stays) {

        var share = Ease(what, 0, stays ? 1 : 0, time: SwapTime);

        // The last of it takes long to go and shows no more.
        return Smooth((share - 0.05) / 0.9);

    }

    // Arrows at both sides, and how far along the row this is, once there are more than fit.
    private void DrawScroll(int count, int fit, double offset, double foot) {

        const double Track = 220;

        if (count <= fit) {

            return;

        }

        var y = foot - RocketHeight / 2;

        foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

            var x = side < 0 ? Edge + 16 : _ui.Width - Edge - 16;
            var can = side < 0 ? _firstRocket > 0 : _firstRocket < count - fit;
            var glow = Ease("arrow", side, !can ? -0.3 : Over(x - 34, y - 60, 68, 120) ? 1 : 0, 0);

            Chevron(x, y, side, UiColor.White.Fade(0.45 + 0.55 * glow), 2.4);

            if (can && Clicked(x - 34, y - 60, 68, 120)) {

                _firstRocket = Math.Clamp(_firstRocket + side * Math.Max(fit - 1, 1), 0, count - fit);

            }

        }

        var line = Bottom - ButtonHeight / 2;

        _ui.Rect(Middle - Track / 2, line - 1.5, Track, 3, UiColor.White.Fade(0.18), 1.5);
        _ui.Rect(Middle - Track / 2 + Track * offset / count, line - 1.5, Track * fit / count, 3, UiColor.White.Fade(0.8), 1.5);

    }

    private void DrawMissions() {

        PageTitle("Choose a mission");

        var missions = Shed.Missions;
        var now = Math.Max(missions.ToList().FindIndex(m => m.Id == Shed.Mission.Id), 0);
        var fit = Math.Min((int)((Bottom - ButtonHeight - 20 - RowsTop) / MissionHeight), missions.Count);
        var next = now + (Pressed(GlfwKey.Down) ? 1 : 0) - (Pressed(GlfwKey.Up) ? 1 : 0);

        if (next != now && next >= 0 && next < missions.Count) {

            Shed.Choose(missions[next]);
            _firstMission = Math.Clamp(_firstMission, next - fit + 1, next);

        }

        TakesScroll = true;
        _firstMission = Math.Clamp(_firstMission - Math.Sign(_input.Scroll), 0, missions.Count - fit);

        var offset = Ease("missions", 0, _firstMission, time: 0.1);
        var shown = missions[now];

        for (var i = 0; i < missions.Count; i++) {

            var place = i - offset;
            var there = Smooth(1 - Math.Max(-place, place - (fit - 1)) * 1.5);

            if (there <= 0) {

                continue;

            }

            var mission = missions[i];
            var middle = RowsTop + (place + 0.5) * MissionHeight;
            var over = Over(Edge - 24, middle - MissionHeight / 2, MissionWidth, MissionHeight);
            var hover = Ease("mission", i, over ? 1 : 0, 0, 0.09);
            var glow = Ease("mission lit", i, over || i == now ? 1 : 0);

            // The name makes room within its own row, so that nothing else has to move.
            _ui.Text(Edge, middle + 7 - 12 * hover, 20, Named(mission.Name), UiColor.White.Fade(there * (0.62 + 0.38 * glow)));

            if (hover > 0) {

                _ui.Text(Edge, middle + 21 - 3 * hover, 15, Named(mission.Description), UiColor.White.Fade(there * hover * 0.7));

            }

            _ui.Circle(Edge - 20, middle, 4 * Ease("mission mark", i, i == now ? 1 : 0), UiColor.Accent.Fade(there));
            shown = over ? mission : shown;

            if (i != now && there > 0.9 && Clicked(Edge - 24, middle - MissionHeight / 2, MissionWidth, MissionHeight)) {

                Shed.Choose(mission);

            }

        }

        if (_age <= _step) {

            _drawnMission = shown;

        }

        var seen = Swapped("path", _drawnMission!.Id == shown.Id);

        if (seen <= 0) {

            _drawnMission = shown;

        }

        var opacity = _ui.Opacity;

        _ui.Opacity = opacity * seen;
        DrawMissionPath(_drawnMission!);
        _ui.Opacity = opacity;

        if (GoBack()) {

            Leave(Shed.Sites.Count > 1 ? HangarPage.Site : HangarPage.Rocket);

        } else if (Primary("Continue")) {

            Leave(HangarPage.Ready);

        }

    }

    // Not to scale: from the pad to the last orbit, and how each stage comes back.
    private void DrawMissionPath(MissionDesign mission) {

        // Laid out for this much of a page, at its bottom right corner.
        var (right, foot) = (_ui.Width - 1600, _ui.Height - 900);

        float2 At(double x, double y) => new((float)(right + x), (float)(foot + y));

        void Curve(float2 a, float2 b, float2 c, float2 d, double line, UiColor color, bool dashed = false) {

            const int Steps = 48;

            for (var i = 0; i <= Steps; i++) {

                _points[i] = UiPath.Curve(a, b, c, d, i / (float)Steps);

            }

            _ui.Polyline(_points.AsSpan(0, Steps + 1), line, color, dash: dashed ? 6 : 0, gap: dashed ? 6 : 0);

        }

        var pale = UiColor.White.Fade(0.65);

        if (mission.Suborbital) {

            DrawHopPath(mission, At, Curve);
            return;

        }

        var (pad, away) = (At(750, 755), UiPath.Curve(At(750, 755), At(800, 588), At(950, 412), At(1640, 322), 0.28f));

        Curve(At(600, 900), At(775, 650), At(1125, 550), At(1640, 566), 1.6, UiColor.White.Fade(0.45));
        Curve(pad, At(800, 588), At(950, 412), At(1640, 322), 2.2, UiColor.White);
        _ui.Circle(pad.X, pad.Y, 6, UiColor.White);
        _ui.Circle(away.X, away.Y, 4.5, UiColor.White);
        _ui.Text(pad.X + 20, pad.Y + 26, 16, Named(Shed.Library.Site(mission.Site).Name), pale);

        // About the Earth only; the Moon is where the way leads after that.
        var orbits = mission.Steps.TakeWhile(s => !MissionChoices.IsFixed(s)).Where(s => s.Do is "reach" or "change").ToList();

        if (orbits.Count > 0) {

            var (first, last) = (orbits[0], orbits[^1]);

            _ui.Text(right + 1530, foot + 318, 16, Named(MissionOutline.Orbit(first)), pale, UiAlign.Right);

            if (last != first || mission.Lunar) {

                var burn = UiPath.Curve(pad, At(800, 588), At(950, 412), At(1640, 322), 0.72f);

                Curve(burn, burn + new float2(110, -34), At(1420, 270), At(1640, 130), 1.6, UiColor.White.Fade(0.8));
                _ui.Circle(burn.X, burn.Y, 4.5, UiColor.White);
                _ui.Text(right + 1530, foot + 160, 16, Named(mission.Lunar ? "The Moon" : MissionOutline.Orbit(last)), pale, UiAlign.Right);

            }

        }

        var ways = MissionChoices.Launcher(Shed.Preset, Shed.Library).SkipLast(1).Select(s => s.Id).Concat(Shed.Preset.Side is null ? [] : ["side"]).Select(id => mission.Ending(id).Do).Distinct().ToList();

        foreach (var way in ways) {

            var name = Named(MissionChoices.Name(way, false, KitWith(way)));

            if (way == Endings.Tower || way == Endings.Pad && !Shed.Library.Site(mission.Site).Downrange) {

                Curve(away, At(900, 470), At(700, 520), At(704, 785), 1.6, pale, dashed: true);
                _ui.Circle(right + 704, foot + 785, 4.5, UiColor.White);
                _ui.Text(right + 684, foot + 778, 16, name, pale, UiAlign.Right);

            } else if (way is Endings.Ship or Endings.Sea or Endings.Pad) {

                Curve(away, At(938, 488), At(1005, 510), At(1047, 617), 1.6, pale, dashed: true);
                _ui.Circle(right + 1047, foot + 617, 4.5, UiColor.White);
                _ui.Text(right + 1036, foot + 664, 16, name, pale);

            }

        }

    }

    // One that only goes up and comes back down: over the edge of space, its booster to the pad and its last stage beside it.
    private void DrawHopPath(MissionDesign mission, Func<double, double, float2> at, HopCurve curve) {

        var pale = UiColor.White.Fade(0.65);
        var (pad, top, end) = (at(790, 714), at(1085, 262), at(1370, 688));
        var part = UiPath.Curve(pad, at(800, 420), at(925, 262), top, 0.62f);

        curve(at(600, 742), at(900, 690), at(1240, 672), at(1640, 700), 1.6, UiColor.White.Fade(0.45), false);
        curve(at(700, 330), at(950, 296), at(1240, 290), at(1640, 312), 1.2, UiColor.White.Fade(0.3), true);
        _ui.Text(at(1530, 0).X, at(0, 296).Y, 15, Named("Edge of space"), UiColor.White.Fade(0.5), UiAlign.Right);

        curve(pad, at(800, 420), at(925, 262), top, 2.2, UiColor.White, false);
        curve(top, at(1245, 262), at(1360, 420), end, 2.2, UiColor.White, false);
        _ui.Circle(pad.X, pad.Y, 6, UiColor.White);
        _ui.Circle(top.X, top.Y, 4.5, UiColor.White);
        _ui.Text(pad.X - 20, pad.Y - 8, 16, Named(Shed.Library.Site(mission.Site).Name), pale, UiAlign.Right);
        _ui.Text(top.X, top.Y - 22, 16, Named(MissionOutline.Orbit(mission.Steps[0])), pale, UiAlign.Middle);

        if (mission.Ending(Shed.Preset.Stages[0].Id).Do is var way and (Endings.Pad or Endings.Tower) && Shed.Preset.Stages.Count > 1) {

            var home = at(910, 702);

            curve(part, part + new float2(85, -40), at(940, 470), home, 1.6, pale, true);
            _ui.Circle(part.X, part.Y, 4.5, UiColor.White);
            _ui.Circle(home.X, home.Y, 4.5, UiColor.White);
            _ui.Text(home.X, home.Y + 34, 16, Named(MissionChoices.Name(way, false)), pale, UiAlign.Middle);

        }

        var last = MissionChoices.Finish(mission, Shed.Preset.Stages[^1].Id);

        _ui.Circle(end.X, end.Y, 4.5, UiColor.White);
        _ui.Text(end.X, end.Y + 38, 16, Named(MissionChoices.Name(last, true)), pale, UiAlign.Middle);

    }

    private delegate void HopCurve(float2 a, float2 b, float2 c, float2 d, double line, UiColor color, bool dashed);

    // The kit of a stage that ends one way, whose ship or pad gives that its name.
    private KitData? KitWith(string way) {

        var stage = Shed.Preset.Stages.SkipLast(1).FirstOrDefault(s => Shed.Mission.Ending(s.Id).Do == way);

        return stage is null ? null : Shed.Library.Kit(stage.Kit);

    }

    private void DrawReady() {

        var (vehicle, mission) = (Shed.Vehicle, Shed.Mission);

        PageTitle(vehicle.Name);
        _row = RowsTop;

        if (RowLink("Mission", mission.Name)) {

            Leave(HangarPage.Mission);

        }

        var most = Math.Max(vehicle.Capacity, 1000) / 1000;

        var top = Shed.Library.Kit(vehicle.Stages[^1].Kit);

        if (top.Bay is not null) {

            EditGlider(vehicle, mission, top);

        }

        // A spacecraft on top is the payload.
        if (top.Bay is null && vehicle.Capacity > 0 && !vehicle.Stages.Any(s => MissionChoices.IsCraft(s, Shed.Library)) && RowSlider("Payload", (vehicle.Cargo?.Mass ?? 0) / 1000, new Limits(0, most, most > 50 ? 0.5 : 0.1), v => v > 0 ? string.Create(CultureInfo.InvariantCulture, $"{v:0.0} t") : "None") is { } mass) {

            Shed.Change((v, _) => Load(v, mass * 1000));

        }

        if (vehicle.Side is { Count: > 0 } side) {

            EditEnding(side.Count > 1 ? side.Stage.Name + "s" : side.Stage.Name, "side");

        }

        foreach (var stage in vehicle.Stages) {

            // The last stage of most only burns up or stays: that is left to the flight plan, and so is all that a spacecraft does.
            if (!MissionChoices.IsCraft(stage, Shed.Library) && (stage != vehicle.Stages[^1] || Shed.Library.Kit(stage.Kit).Endings.Contains(Endings.Sea))) {

                EditEnding(stage.Name, stage.Id);

            }

        }

        if (Shed.Sites.Count > 1 && RowLink("Launch site", Shed.Library.Site(mission.Site).Name)) {

            Leave(HangarPage.Site);

        }

        if (RowLink("Flight plan", $"{Events().Count} steps")) {

            Leave(HangarPage.Plan);

        }

        var problems = Shed.Problems;

        for (var i = 0; i < Math.Min(problems.Count, 3); i++) {

            _ui.Text(_ui.Width - Edge, Bottom - ButtonHeight - 24 - (Math.Min(problems.Count, 3) - 1 - i) * 26, 17, problems[i], UiColor.Accent.Fade(Ease("problem", i, 1, 0)), UiAlign.Right);

        }

        if (GoBack()) {

            Leave(HangarPage.Mission);

        } else if (Primary("Launch", Shed.Made.Problems.Count == 0)) {

            Leave(_session.Launch);

        }

    }

    // Which of its craft flies, what lies in its hold and where it lands; a flight of old has all but the last settled.
    private void EditGlider(VehicleDesign vehicle, MissionDesign mission, KitData kit) {

        if (mission.Cargo.Length == 0 && mission.Steps.Exists(s => s.Do == "deploy")) {

            if (RowChoice(kit.Stage.Name, [.. kit.Variants.Select(v => v.Name)], kit.Variants.FindIndex(v => v.Id == mission.Craft)) is { } craft) {

                Shed.Change((_, m) => m.Craft = kit.Variants[craft].Id);

            }

            var loads = Shed.Library.Payloads.FindAll(p => p.Bay);

            if (RowChoice("Payload", [.. loads.Select(p => p.Name)], loads.FindIndex(p => p.Id == vehicle.Cargo?.Payload)) is { } load) {

                Shed.Change((v, _) => v.Cargo = new CargoDesign { Payload = loads[load].Id, Mass = loads[load].Mass });

            }

        }

        if (mission.Steps.Exists(s => s.Do == "runway") && RowChoice("Runway", [.. kit.Runways], kit.Runways.IndexOf(mission.Runway)) is { } runway) {

            Shed.Change((_, m) => m.Runway = kit.Runways[runway]);

        }

    }

    private void EditEnding(string label, string stage) {

        var last = Shed.Vehicle.Stages[^1].Id == stage;
        var ways = MissionChoices.For(Shed.Preset, Shed.Mission, stage, Shed.Library);
        var now = ways.IndexOf(EndingOf(stage));

        // No choice at all.
        if (ways.Count < 2) {

            return;

        }

        if (RowChoice(label, [.. ways.Select(w => MissionChoices.Name(w, last, KitOf(stage)))], now) is { } way) {

            Shed.Change((_, m) => MissionChoices.End(m, stage, ways[way], last));

        }

    }

    private KitData KitOf(string stage) => Shed.Library.Kit(stage == "side" ? Shed.Vehicle.Side!.Stage : Shed.Vehicle.Stages.Find(s => s.Id == stage)!);

    private string EndingOf(string stage) => Shed.Vehicle.Stages[^1].Id == stage ? MissionChoices.Finish(Shed.Mission, stage) : Shed.Mission.Ending(stage).Do;

    private void Load(VehicleDesign vehicle, double mass) {

        var cargo = vehicle.Cargo ??= new CargoDesign();
        var usual = Shed.Preset.Cargo?.Payload ?? "";

        cargo.Mass = mass;
        cargo.Payload = mass <= 0 ? "" : usual.Length > 0 ? usual : Shed.Library.Payloads[0].Id;

    }

}
