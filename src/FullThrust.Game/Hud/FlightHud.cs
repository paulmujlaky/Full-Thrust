using System.Globalization;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Controls;
using FullThrust.Game.Flight;
using FullThrust.Game.Platform;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The flight display: the vehicle and its numbers on the left, its engines on the right, and one drawing in the middle that suits the phase.
public sealed partial class FlightHud {

    private const double GaugeX = 104;
    private const double GaugeBase = 858;

    // Where speed and height end and their units begin, with room for six digits before it, so that no unit moves.
    private const double NumbersEnd = 266;

    // From the middle of the clock to the end of the longest one.
    private const double ClockReach = 40;

    // Pixels to a metre of the vehicle's drawing: whole, and for each stage alone, never taller than this.
    private const double GaugeHeight = 280;
    private const double GaugeWidest = 3.9;

    // The least a whole vehicle is drawn high, so that a short one and what comes off it can still be read.
    private const double GaugeLeast = 150;
    private const double OtherLeast = 84;
    private const double CraftLeast = 110;

    // Pixels a craft may take to either side with its legs out, here and as the other one, and metres up to which it counts as one.
    private const double GaugeHalf = 58;
    private const double GaugeEnd = 132;
    private const double OtherHalf = 44;

    // Pixels from the right edge that it and its key end at, clear of the ring round the engines.
    private const double OtherEnd = 195;
    private const double CraftTallest = 40;

    // Share of a tank's width that its bar fills, and metres it stands off the tank's ends.
    private const double TankWidth = 0.78;
    private const double Seam = 0.3;

    // Pixels to a metre from which a drawing has room for its finer lines.
    private const double DetailScale = 2;

    // The engines from below fill the throttle's arc, whatever the vehicle, but no nozzle grows past its share; three boosters abreast get more room.
    private const double RosetteRadius = 43;
    private const double RosetteNozzle = 21;
    private const double ArcGap = 11;
    private const double Abreast = 1.3;

    // Times as long as wide from which engines count as a row, and how far apart boosters are drawn from the rest, 1 where they touch.
    private const double RowShape = 1.7;
    private const double BoosterGap = 1.15;

    // Share of their height over the others that boosters keep, so that they stand out to the sides.
    private const double BoosterRise = 0.6;

    // How far the light parts of a drawing are filled where it stands on its own.
    private const double BodyFill = 0.16;
    private const double PanelFill = 0.4;

    // Height over the ground under which a returning stage is flown in metres.
    private const double CloseHeight = 1500;

    private readonly UiCanvas _ui;
    private readonly FlightSession _session;
    private readonly HudArt _art;
    private readonly CelestialSystem _system;
    private readonly FloatingOrigin _origin;
    private readonly Camera _camera;
    private readonly InputState _input;

    private readonly float2[] _points = new float2[256];

    // A sound of the interface to make once the frame is drawn, and who makes it.
    private string? _sound;

    private double _time;

    // The engines shown at the right and how wide each is drawn in metres, with whose and which stages' they are.
    private int[] _burning = [];
    private double[] _nozzles = [];
    private double2[] _bells = [];
    private long _burningOf;
    private VehicleDefinition? _burningVehicle;

    public FlightHud(UiCanvas canvas, FlightSession session, HudArt art, CelestialSystem system, FloatingOrigin origin, Camera camera, InputState input) {

        _ui = canvas;
        _session = session;
        _art = art;
        _system = system;
        _origin = origin;
        _camera = camera;
        _input = input;

    }

    public Action<string>? Tells { get; set; }

    private double Middle => _ui.Width * 0.5;

    public void Draw(double time) {

        _time = time;
        BeginPage();

        // The flight's own goes out under the screen that comes over it, and the map's under the flight's.
        if (_age < LeaveTime) {

            _ui.Opacity = 1 - Smooth(_age / LeaveTime);

            if (_from == GameScreen.Flight && _session.HudVisible && _session.Screen is GameScreen.Map or GameScreen.Pause or GameScreen.Lost or GameScreen.Summary) {

                DrawFlight();

            } else if (_from == GameScreen.Map && _session.Screen == GameScreen.Flight) {

                DrawMap();

            }

        }

        _ui.Opacity = Smooth(_age / PageTime);

        switch (_session.Screen) {

            case GameScreen.Flight when _session.HudVisible:

                DrawFlight();

                break;

            case GameScreen.Map:

                DrawMap();

                break;

            case GameScreen.Hangar:

                DrawHangar();

                break;

            default:

                DrawScreen();

                break;

        }

        _ui.Opacity = 1;
        DrawCover();
        Go();

        if (_sound is { } sound) {

            _sound = null;
            Tells?.Invoke(sound);

        }

    }

    private void DrawFlight() {

        if (_session.Flight.Lost is not null || _session.Simulation.Focus is not { IsDebris: false } vessel) {

            return;

        }

        _ui.Down = _ui.Height - UiCanvas.DesignHeight;
        _sight = vessel.Fate == VesselFate.Flying ? DockSight.Of(vessel, _session.Simulation.Vessels) : null;
        _arm = vessel.Fate == VesselFate.Flying ? ArmView.Of(vessel) : null;

        DrawGauge(vessel);
        DrawNumbers(vessel);
        DrawEngines(vessel);
        DrawSlot(vessel);
        DrawClock(vessel);
        DrawOther();
        DrawPrompts(vessel);
        DrawSteering(vessel);

    }

    private void DrawGauge(Vessel vessel) {

        var vehicle = vessel.Vehicle;
        var (extent, half, under) = Frame(vessel);
        var scale = Math.Min(GaugeHalf / half, under >= 0 ? CraftLeast / extent : Math.Min(GaugeHeight / extent, Math.Max(GaugeWidest, GaugeLeast / vehicle.Stages[^1].Top)));

        // A wide craft moves over, so that six digits still fit beside it.
        var x = Math.Min(GaugeX, GaugeEnd - half * scale);

        DrawStages(vessel, x, GaugeBase + (vehicle.Stages[vessel.LowestStage].Base - Math.Max(under, 0)) * scale, scale, 1.3);

    }

    // Metres from its foot to its top, or to the end of what is docked there.
    private double Extent(Vessel vessel) => _session.Simulation.Guest(vessel) is { } guest ? Math.Max(vessel.Reach, guest.HostPosition.Y - guest.Vehicle.Stages[guest.LowestStage].Base - vessel.Vehicle.Stages[vessel.LowestStage].Base) : vessel.Reach;

    // How high a vessel is drawn, how far to either side, and how much of it hangs under its foot, which is -1 for one that is no spacecraft on its own.
    private (double Extent, double Half, double Under) Frame(Vessel vessel) {

        var extent = Extent(vessel);
        var guest = _session.Simulation.Guest(vessel);
        var half = guest is null ? Half(vessel) : Math.Max(Half(vessel), Half(guest));

        if (guest is not null && _art.For(vessel.Vehicle)[vessel.LowestStage].End is not null) {

            return (guest.Reach, half, 0);

        }

        if (FlightSimulation.Collar(vessel) < 0 || extent > CraftTallest) {

            return (extent, half, -1);

        }

        var under = _art.For(vessel.Vehicle)[vessel.LowestStage].Under;

        if (guest is not null) {

            extent += _art.For(guest.Vehicle)[guest.LowestStage].Under;

        }

        return (extent + under, half, under);

    }

    private double Half(Vessel vessel) {

        var art = _art.For(vessel.Vehicle);
        var half = 0.0;

        for (var s = 0; s < vessel.Stages.Length; s++) {

            half = vessel.Stages[s] ? Math.Max(half, art[s].Half) : half;

        }

        return half;

    }

    // Nose to nose with what carries it, so upside down.
    private void DrawGuest(Vessel guest, double x, double y, double scale, double line) {

        var art = _art.For(guest.Vehicle);
        var zero = y - guest.HostPosition.Y * scale;

        for (var s = 0; s < guest.Stages.Length; s++) {

            if (guest.Stages[s]) {

                DrawStage(art[s], x, zero + guest.Vehicle.Stages[s].Base * scale, scale, line, UiColor.White, hangs: s == guest.LowestStage, turn: 180);

            }

        }

        for (var t = 0; t < guest.Tanks.Length; t++) {

            var tank = guest.Vehicle.Tanks[t];

            if (!guest.Stages[tank.Stage] || tank.Bottle) {

                continue;

            }

            var half = tank.Radius * TankWidth * scale;
            var height = (tank.Top - tank.Bottom - Seam * 2) * scale;
            var top = zero + (tank.Bottom + Seam) * scale;

            _ui.Rect(x - half, top, half * 2, height, UiColor.White.Fade(0.16));
            _ui.Rect(x - half, top, half * 2, height * Math.Clamp(guest.Tanks[t] / tank.Capacity, 0, 1), UiColor.White);

        }

    }

    // `y` is where the vehicle's own zero would be.
    private void DrawStages(Vessel vessel, double x, double y, double scale, double line) {

        var art = _art.For(vessel.Vehicle);
        var alone = vessel.LowestStage == vessel.HighestStage;

        if (art[vessel.LowestStage].End is { } end && _session.Simulation.Guest(vessel) is { } station) {

            DrawMoored(end, station, x, y - vessel.Vehicle.Stages[vessel.LowestStage].Base * scale, scale, line);

            return;

        }

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (!vessel.Stages[s]) {

                continue;

            }

            if (!alone && Hung(vessel.Vehicle, s)) {

                DrawBehind(vessel.Vehicle, s, vessel.Stages, x, y, scale, line, UiColor.White);

            } else if (!Shut(vessel.Vehicle, s, vessel.Parts)) {

                DrawStage(art[s], x + Beside(vessel, s) * scale, y - vessel.Vehicle.Stages[s].Base * scale, scale, line, UiColor.White, hangs: s == vessel.LowestStage);

            }

            if (vessel.Vehicle.CrownOn(s, vessel.Parts) is { } crown) {

                DrawCrown(crown, x, y, scale, line, UiColor.White);

            }

        }

        for (var t = 0; t < vessel.Tanks.Length; t++) {

            var tank = vessel.Vehicle.Tanks[t];

            if (!vessel.Stages[tank.Stage] || tank.Bottle || !alone && Hung(vessel.Vehicle, tank.Stage) || Shut(vessel.Vehicle, tank.Stage, vessel.Parts)) {

                continue;

            }

            DrawTank(art[tank.Stage], tank, vessel.Vehicle.Stages[tank.Stage].Base, x + Beside(vessel, tank.Stage) * scale, y, scale, vessel.Tanks[t] / tank.Capacity);

        }

        DrawGas(vessel, x, y, scale, line);

        if (_session.Simulation.Guest(vessel) is { } guest) {

            DrawGuest(guest, x, y, scale, line);

        }

    }

    // Whether what stands on another stage closes round this one, or what stands on it reaches well below it.
    private static bool Shut(VehicleDefinition vehicle, int stage, bool[]? there = null) {

        for (var s = 0; s < vehicle.Stages.Length; s++) {

            if (vehicle.CrownOn(s, there) is { } crown && crown.Foot < vehicle.Stages[stage].Base + (s == stage ? -0.5 : 0.5) && crown.Top > vehicle.Stages[stage].Top) {

                return true;

            }

        }

        return false;

    }

    // Metres a side booster is drawn from the middle: right and left in turn, further out the more there are, so that none hides another.
    private static double Beside(Vessel vessel, int stage) => vessel.Aside(stage) ? Beside(vessel.Vehicle, stage) : 0;

    private static double Beside(VehicleDefinition vehicle, int stage) {

        if (!vehicle.Stages[stage].Side) {

            return 0;

        }

        var core = vehicle.Stages[0];
        var ordinal = 0;

        foreach (var other in vehicle.Stages) {

            core = core.Side ? other : core;
            ordinal += other.Side && other.Index < stage ? 1 : 0;

        }

        var wide = vehicle.Stages[stage].Radius;

        return (ordinal % 2 == 0 ? 1 : -1) * (core.Radius + wide * (1.35 + ordinal / 2 * 2.35));

    }

    // The fairing, or what it held.
    private void DrawCrown(in Crown crown, double x, double y, double scale, double line, UiColor color, double body = 0) {

        if (crown.NoseLength > 0 && _art.Fairing(crown.Outline, crown.Length, crown.Radius * 2) is { } fairing) {

            DrawStage(fairing, x, y - crown.Foot * scale, scale, line, color, body: body);

            return;

        }

        _ui.Frame(x - crown.Radius * scale, y - crown.Top * scale, crown.Radius * 2 * scale, crown.Length * scale, Math.Min(crown.Radius * scale * 0.2, 4), line, color);

    }

    // `hangs` shows the nozzle that the stage below would hide, and `body` is how far its light parts are filled.
    private void DrawStage(StageArt art, double x, double y, double scale, double line, UiColor color, bool hangs = false, double body = 0, double turn = 0) {

        var place = UiPlace.At(x, y, scale, turn);

        if (art.Panels is { } panels) {

            _ui.Fill(panels, place, color.Fade(PanelFill));
            _ui.Fill(art.Front, place, color);

            return;

        }

        if (body > 0 && art.Body is { } light) {

            _ui.Fill(light, place, color.Fade(body));

        }

        if (body > 0 && art.Facing is { } facing) {

            _ui.Stroke(facing, place, line * 0.8, color.Fade(0.7));

        }

        if (hangs && art.Nozzle is { } nozzle) {

            _ui.Stroke(nozzle, place, line, color);

        }

        _ui.Stroke(art.Front, place, line, color);

        if (art.Details is { } details && scale > DetailScale) {

            _ui.Stroke(details, place, line * 0.8, color.Fade(0.6));

        }

    }

    // A whole vehicle in lines, standing at a height.
    private void DrawOutline(VehicleDefinition vehicle, double x, double foot, double scale, double line, UiColor color) {

        var art = _art.For(vehicle);

        foreach (var stage in Own(vehicle)) {

            if (Hung(vehicle, stage.Index)) {

                DrawBehind(vehicle, stage.Index, null, x, foot, scale, line, color);

            } else if (!Shut(vehicle, stage.Index)) {

                DrawStage(art[stage.Index], x + Beside(vehicle, stage.Index) * scale, foot - stage.Base * scale, scale, line, color, hangs: stage.Index == 0, BodyFill);

            }

            if (vehicle.CrownOn(stage.Index) is { } crown) {

                DrawCrown(crown, x, foot, scale, line, color, BodyFill);

            }

        }

    }

    // Without the station it is bound for.
    private static IEnumerable<StageDefinition> Own(VehicleDefinition vehicle) => vehicle.Stages.Where(s => s.Data.Abroad is null);

    private static double Tall(VehicleDefinition vehicle) => Own(vehicle).Last() is var last && vehicle.CrownOn(last.Index) is { } crown ? crown.Top : last.Top;

    private static double Wide(VehicleDefinition vehicle) => Own(vehicle).Max(s => Math.Abs(Beside(vehicle, s.Index)) + s.Radius) * 2;

    private void DrawNumbers(Vessel vessel) {

        var environment = vessel.Environment;
        var down = vessel.Fate != VesselFate.Flying;
        var close = vessel.Flown && !down && (Homing(vessel) || Alights(vessel)) && environment.GroundAltitude < CloseHeight;
        var speed = down ? 0 : Speed(vessel);

        // Once the arms are what counts, height is over their rails.
        var height = vessel.Guide.HasOffset && vessel.Guide.Choice == CatchChoice.Catch && vessel.Guide.Offset.Y > 0 ? vessel.Guide.Offset.Y : environment.GroundAltitude - vessel.Mass.CenterOfMass.Y + (_system[environment.Body].IsRoot ? vessel.Vehicle.Stages[vessel.LowestStage].Base : vessel.Sole);

        height = down || vessel.Situation == VesselSituation.Held ? 0 : Math.Max(height, 0);

        Span<char> text = stackalloc char[24];

        if (close) {

            Number(822, Write(text, speed, speed < 10 ? 1 : 0), "m/s");
            Number(854, Write(text, height, 0), "m");

        } else {

            Number(822, Write(text, speed * 3.6, 0), "km/h");
            Number(854, Write(text, height / 1000, height < 100_000 && height >= 50 ? 1 : 0), "km");

        }

    }

    private void Number(double y, ReadOnlySpan<char> number, string unit) {

        _ui.Text(NumbersEnd, y, 30, number, UiColor.White, UiAlign.Right);
        _ui.Text(NumbersEnd + 7, y, 15, unit, UiColor.White.Fade(0.75));

    }

    // A number under its name, with room for so many digits, so that neither its unit nor the name moves as it changes.
    private void Reading(double x, double y, string name, double value, string unit, int room, string format = "N0", UiAlign align = UiAlign.Left) {

        Span<char> text = stackalloc char[24];

        _ui.Text(x, y - 19, 14, name, UiColor.White.Fade(0.6), align);
        _ui.Text(x, y, 17, double.IsFinite(value) ? Written(text, value, unit, format, room) : "Escape", UiColor.White, align);

    }

    // Names keep their words on one line.
    private static string Named(string name) => name.Replace(' ', GlyphAtlas.Joint);

    // A number and its unit, which stays where it is as long as there is room for the digits.
    private static ReadOnlySpan<char> Written(Span<char> text, double value, string unit, string format, int room = 0) {

        value.TryFormat(text, out var length, format, CultureInfo.InvariantCulture);

        if (length < room) {

            text[..length].CopyTo(text[(room - length)..]);
            text[..(room - length)].Fill(GlyphAtlas.Blank);
            length = room;

        }

        if (unit.Length > 0) {

            if (unit is not ("%" or "°")) {

                text[length++] = ' ';

            }

            unit.CopyTo(text[length..]);
            length += unit.Length;

        }

        return text[..length];

    }

    private static ReadOnlySpan<char> Write(Span<char> buffer, double value, int decimals) {

        value.TryFormat(buffer, out var length, decimals > 0 ? "N1" : "N0", CultureInfo.InvariantCulture);

        return buffer[..length];

    }

    private static bool Homing(Vessel vessel) => vessel.Phase?.Program is "descent" or "brake" or "landing" or "entry" or "parachute";

    private void DrawEngines(Vessel vessel) {

        var stage = vessel.ActiveStage;

        if (stage < 0) {

            return;

        }

        var vehicle = vessel.Vehicle;
        var engines = Burning(vessel, stage);

        // Three in a row need more room than a cluster.
        var spread = Spread(_bells);
        var rosette = Math.Max(spread.X, spread.Y) > Math.Min(spread.X, spread.Y) * RowShape ? RosetteRadius * Abreast : RosetteRadius;
        var arc = rosette + ArcGap;
        var x = _ui.Width - 47 - arc;
        var y = 801.0;
        var lit = 0.0;
        var (center, scale) = Rosette(vehicle, engines, _bells, rosette, RosetteNozzle);

        for (var i = 0; i < engines.Length; i++) {

            var e = engines[i];
            var (across, down) = _bells[i] - center;
            var state = vessel.Engines[e];
            var radius = _nozzles[i] * scale;
            var level = state.Failed ? 0 : Math.Clamp(state.Level, 0, 1);

            _ui.Ring(x + across * scale, y + down * scale, radius, 1.2, UiColor.White.Fade(0.5 + 0.5 * level));

            if (level > 0.02) {

                _ui.Circle(x + across * scale, y + down * scale, radius + 0.5, UiColor.White.Fade(level));
                lit = Math.Max(lit, level);

            }

        }

        if (lit <= 0 && (vessel.Controls.Throttle <= 0 || vessel.Situation == VesselSituation.Held && vessel.Flown)) {

            return;

        }

        Arc(x, y, arc, 135, 405, 2.4, UiColor.White.Fade(0.25));
        Arc(x, y, arc, 135, 135 + 270 * vessel.Controls.Throttle, 2.4, UiColor.White.Fade(lit > 0 ? 1 : 0.5));

        // What the assist would set.
        if (!vessel.Guide.Engaged && vessel.Situation == VesselSituation.Flying && vessel.Guide.Throttle > 0) {

            var mark = (135 + 270 * vessel.Guide.Throttle) * Math.PI / 180;

            _ui.Line(x + Math.Cos(mark) * (arc - 4), y + Math.Sin(mark) * (arc - 4), x + Math.Cos(mark) * (arc + 4), y + Math.Sin(mark) * (arc + 4), 2.4, UiColor.Accent);

        }

    }

    // The engines to show: those of the active stage, along with those of the boosters beside it.
    private int[] Burning(Vessel vessel, int stage) {

        var key = 0L;

        for (var s = 0; s < vessel.Stages.Length; s++) {

            key |= vessel.Stages[s] && (s == stage || vessel.Aside(s) || vessel.Aside(stage) && vessel.Vehicle.Stages[s].Base <= vessel.Vehicle.Stages[stage].Base) ? 1L << s : 0;

        }

        if (key != _burningOf || _burningVehicle != vessel.Vehicle) {

            (_burningOf, _burningVehicle) = (key, vessel.Vehicle);
            _burning = [.. vessel.Vehicle.Stages.Where(s => (key >> s.Index & 1) != 0).SelectMany(s => s.Engines)];

            // All of a kind alike, and none into its neighbour.
            _nozzles = [.. _burning.Select(e => Math.Min(vessel.Vehicle.Engines[e].Engine.Data.ExitDiameter * 0.5, _burning.Where(o => vessel.Vehicle.Engines[o].Engine == vessel.Vehicle.Engines[e].Engine).Min(o => Spacing(vessel.Vehicle, _burning, o)) * 0.38))];
            _bells = Bells(vessel.Vehicle, _burning);

        }

        return _burning;

    }

    // Where to draw them, in metres, seen from below with the boosters at the sides and a lone stage's belly on top. Boosters move in until they all but touch the others.
    private static double2[] Bells(VehicleDefinition vehicle, int[] engines) {

        var lying = Array.Exists(vehicle.Stages, s => s.Side && Math.Abs(s.Axis.X) > Math.Abs(s.Axis.Z));
        var places = engines.Select(e => vehicle.Engines[e].Position).Select(p => lying ? new double2(p.X, p.Z) : new double2(p.Z, -p.X)).ToArray();
        var core = Enumerable.Range(0, engines.Length).Where(i => !vehicle.Stages[vehicle.Engines[engines[i]].Stage].Side).ToArray();

        if (core.Length is 0 || core.Length == engines.Length) {

            return places;

        }

        double Bell(int i) => vehicle.Engines[engines[i]].Engine.Data.ExitDiameter / 2;

        (double2 Middle, double Radius) Round(int[] some) {

            var (least, most) = Bounds(some.Select(i => places[i]));
            var middle = (least + most) * 0.5;

            return (middle, some.Max(i => (places[i] - middle).Length() + Bell(i)));

        }

        var inner = Round(core);

        foreach (var side in Enumerable.Range(0, engines.Length).Except(core).GroupBy(i => vehicle.Engines[engines[i]].Stage).ToArray()) {

            var outer = Round([.. side]);
            var away = outer.Middle - inner.Middle;
            var aside = new double2(away.X, away.Y * BoosterRise);
            var moved = aside * Math.Min((inner.Radius + outer.Radius) * BoosterGap / aside.Length(), 1) - away;

            foreach (var i in side) {

                places[i] += moved;

            }

        }

        return places;

    }

    private static (double2 Least, double2 Most) Bounds(IEnumerable<double2> places) {

        var least = new double2(double.MaxValue, double.MaxValue);
        var most = -least;

        foreach (var place in places) {

            least = new double2(Math.Min(least.X, place.X), Math.Min(least.Y, place.Y));
            most = new double2(Math.Max(most.X, place.X), Math.Max(most.Y, place.Y));

        }

        return (least, most);

    }

    private static double2 Spread(double2[] places) {

        var (least, most) = Bounds(places);

        return most - least;

    }

    // The middle of a few engines, and the pixels to a metre at which all of them fit a radius.
    private static (double2 Center, double Scale) Rosette(VehicleDefinition vehicle, int[] engines, double2[] places, double radius, double nozzle) {

        var (least, most) = Bounds(places);
        var center = (least + most) * 0.5;
        var widest = engines.Select(e => vehicle.Engines[e].Engine.Data.ExitDiameter / 2).Append(0.1).Max();
        var reach = widest;

        for (var i = 0; i < engines.Length; i++) {

            reach = Math.Max(reach, (places[i] - center).Length() + vehicle.Engines[engines[i]].Engine.Data.ExitDiameter / 2);

        }

        return (center, Math.Min(radius / reach, nozzle / widest));

    }

    private static double Spacing(VehicleDefinition vehicle, int[] engines, int engine) {

        var nearest = double.MaxValue;

        foreach (var e in engines) {

            var step = vehicle.Engines[e].Position - vehicle.Engines[engine].Position;

            nearest = e == engine ? nearest : Math.Min(nearest, Math.Sqrt(step.X * step.X + step.Z * step.Z));

        }

        return nearest;

    }

    // Degrees clockwise from the right.
    private void Arc(double x, double y, double radius, double from, double to, double width, UiColor color) {

        var steps = Math.Clamp((int)(Math.Abs(to - from) / 5) + 1, 1, 80);

        if (Math.Abs(to - from) < 0.5) {

            return;

        }

        for (var i = 0; i <= steps; i++) {

            var angle = (from + (to - from) * i / steps) * Math.PI / 180;

            _points[i] = new float2((float)(x + Math.Cos(angle) * radius), (float)(y + Math.Sin(angle) * radius));

        }

        _ui.Polyline(_points.AsSpan(0, steps + 1), width, color);

    }

    private void DrawClock(Vessel vessel) {

        Span<char> text = stackalloc char[24];

        var clock = Clock(text, SinceLiftoff(vessel));
        var auto = vessel.Guide.Engaged && vessel.Fate == VesselFate.Flying && (vessel.Situation != VesselSituation.Held || vessel.Flown);
        var end = Middle - (_ui.Measure(16, clock) + (auto ? 18 + _ui.Measure(16, "Auto") : 0)) * 0.5;

        end += _ui.Text(end, 867, 16, clock, UiColor.White.Fade(0.85));

        if (auto) {

            _ui.Circle(end + 9, 861.5, 1.8, UiColor.White.Fade(0.6));

            end += 18 + _ui.Text(end + 18, 867, 16, "Auto", UiColor.Accent);

        }

        DrawRate(end + 10, 867);

    }

    private void DrawRate(double x, double y, UiAlign align = UiAlign.Left) {

        var way = align == UiAlign.Right ? -1 : 1;
        var reason = _session.RateReason;

        if (_session.Warping || _session.Rate > 1) {

            x += way * (DrawFactor(x, y, align) + 10);

        }

        if (reason.Length > 0) {

            _ui.Text(x, y, 14, reason, UiColor.White.Fade(0.6), align);

        }

    }

    // How many times faster than life time runs; returns the width of it.
    private double DrawFactor(double x, double y, UiAlign align) {

        Span<char> text = stackalloc char[24];

        text[0] = '×';
        ((long)Math.Round(_session.Rate)).TryFormat(text[1..], out var length, "N0", CultureInfo.InvariantCulture);
        _ui.Text(x, y, 16, text[..(length + 1)], UiColor.Accent, align);

        return _ui.Measure(16, text[..(length + 1)]);

    }

    // Seconds, counting up to liftoff from what the countdown's remaining steps take.
    private double SinceLiftoff(Vessel vessel) {

        if (!double.IsNaN(vessel.LiftoffTime)) {

            return _time - vessel.LiftoffTime;

        }

        if (vessel.Phase is not { } phase) {

            return 0;

        }

        var left = vessel.Guide.Step > 0 ? vessel.Guide.StepTime - _time : 0;

        for (var i = Math.Max(vessel.Guide.Step, 1); i < phase.Steps.Count; i++) {

            left += phase.Steps[i].After;

        }

        return -Math.Max(left, 0);

    }

    private static ReadOnlySpan<char> Clock(Span<char> buffer, double seconds) {

        var before = seconds < 0;
        var whole = (long)(before ? Math.Ceiling(-seconds) : seconds);
        var length = 0;

        if (before) {

            buffer[length++] = '−';

        }

        if (whole >= 3600) {

            buffer[length..].TryWrite(CultureInfo.InvariantCulture, $"{whole / 3600}:{whole / 60 % 60:00}:{whole % 60:00}", out var written);

            return buffer[..(length + written)];

        }

        buffer[length..].TryWrite(CultureInfo.InvariantCulture, $"{whole / 60:00}:{whole % 60:00}", out var count);

        return buffer[..(length + count)];

    }

    // The vehicle the pilot can switch to next.
    private void DrawOther() {

        if (_session.Flight.Other is not { } other) {

            return;

        }

        const double Height = 84;

        var bottom = other.Vehicle.Stages[other.LowestStage].Base;
        var (extent, half, under) = Frame(other);
        var scale = Math.Min(OtherHalf / half, under >= 0 ? Height / extent : Math.Min(Height / extent, Math.Max(1.55, OtherLeast / other.Vehicle.Stages[^1].Top)));
        var key = _session.Actions.KeyName(GameAction.SwitchVehicle);
        var beside = Math.Max(26, half * scale + 9);
        var x = _ui.Width - OtherEnd - KeyWidth(key) - beside;

        DrawStages(other, x, 854 + (bottom - Math.Max(under, 0)) * scale, scale, 1.1);
        Key(x + beside, 853, key);

    }

    private void DrawPrompts(Vessel vessel) {

        var simulation = _session.Simulation;
        var actions = _session.Actions;
        var program = vessel.Phase?.Program;

        // Clear of the taller drawings.
        var y = _arm is not null ? 676.0 : Entering(vessel) ? 712.0 : Aiming || Glides(vessel) || Alights(vessel) || program is "descent" or "brake" or "landing" or "parachute" ? 700.0 : vessel.Guide.Abort != AbortMode.None ? 726.0 : 742.0;
        var above = y - 34;

        _prompts = 0;

        if (vessel.Fate != VesselFate.Flying) {

            if (_session.Flight.Other is { } other) {

                Prompt(actions.KeyName(GameAction.SwitchVehicle), StageName(other));

            }

        } else {

            var guide = vessel.Guide;
            var window = simulation.CanChoose(vessel) ? Window(vessel) : 0;

            if (simulation.NextStepName(vessel) is { } step && !guide.Engaged && (vessel.Situation == VesselSituation.Held || guide.Ready)) {

                Prompt(actions.KeyName(GameAction.NextStep), vessel.Situation == VesselSituation.Held && !vessel.Flown ? "Launch" : step);

            } else if (!guide.Engaged && vessel.Phase is { } phase) {

                Prompt(actions.KeyName(GameAction.Assist), phase.Name);

            }

            if (_session.Flight.Next(vessel) is { } part) {

                Prompt(actions.KeyName(GameAction.Deploy), part == FlightController.Gear ? "Gear" : "Chute");

            }

            if (_session.Flight.Armed) {

                Prompt(actions.KeyName(GameAction.Terminate), "Destroy");

            }

            if (_session.Flight.Offered is var offered and not AbortMode.None) {

                Prompt(actions.KeyName(GameAction.Catch), AbortName(offered));
                Prompt(actions.KeyName(GameAction.Divert), _session.Flight.OfferedLast ? "Cancel" : "Next");

            }

            if (window > 0) {

                Prompt(actions.KeyName(GameAction.Catch), simulation.Target(vessel) is LaunchPad ? "Catch" : "Land");
                Prompt(actions.KeyName(GameAction.Divert), "Divert", 1 - window);

                if (Wrong(vessel) is { } wrong) {

                    _ui.Text(Middle, above, 15, wrong, UiColor.Accent, UiAlign.Middle);
                    above -= 26;

                }

            }

        }

        PlacePrompts(y);

        if (_session.Notice is { } notice) {

            _ui.Text(Middle, above, 17, notice, UiColor.White, UiAlign.Middle);

        }

    }

    // Share of the time to choose between the arms and the water that is left.
    private double Window(Vessel vessel) {

        var phase = vessel.Phase!;
        var guide = vessel.Guide;

        if (phase.Get("offshore", 0) > 0) {

            return guide.Goal > 0 ? Math.Clamp(guide.ToGo / guide.Goal, 0.02, 1) : 1;

        }

        var from = vessel.Environment.Altitude - phase.Get("decideAbove", 0);

        return Math.Clamp(from / 45_000, 0, 1);

    }

    // What speaks against a catch, if anything does.
    private string? Wrong(Vessel vessel) {

        var checks = _session.Simulation.Checks(vessel);

        return !checks.Engines ? "Engine failed" : !checks.Propellant ? "Low propellant" : !checks.Tower ? _session.Simulation.Target(vessel) is LaunchPad ? "Tower occupied" : "Pad occupied" : !checks.Path ? "Off course" : null;

    }

    private static string StageName(Vessel vessel) => vessel.Vehicle.Stages[Math.Max(vessel.LowestStage, 0)].Data.Name;

    // While flown by hand: a dot off the nose, and a ring where the assist would point it.
    private void DrawSteering(Vessel vessel) {

        if (vessel.Guide.Engaged || Glides(vessel) || !vessel.Guide.HasAttitude || vessel.Situation != VesselSituation.Flying || _session.Views.View == FlightView.Onboard) {

            return;

        }

        var reach = (vessel.Vehicle.Stages[vessel.HighestStage].Top - vessel.Vehicle.Stages[vessel.LowestStage].Base) * 0.6;
        var axis = new double3(0, reach, 0);

        if (Project(vessel.CenterOfMass + vessel.Rotation * axis, out var nose) && Project(vessel.CenterOfMass + vessel.Guide.Attitude * axis, out var wanted)) {

            _ui.Ring(wanted.X, wanted.Y, 11, 1.8, UiColor.Accent);
            _ui.Circle(nose.X, nose.Y, 3.4, UiColor.White);

        }

    }

    // Where a point of the world is on the screen, in design units; false behind the camera.
    private bool Project(double3 point, out float2 place) {

        var local = _origin.ToLocal(point);
        var clip = new float4(local, 1) * _projection;

        place = new float2((clip.X / clip.W * 0.5f + 0.5f) * _ui.Width, (clip.Y / clip.W * 0.5f + 0.5f) * _ui.Height - _ui.Down);

        return clip.W > 1e-4f;

    }

    private float4x4 _projection;

    // Call once the camera is in place.
    public void Look() => _projection = _camera.ViewMatrix(_origin) * _camera.ProjectionMatrix(_ui.Width / _ui.Height);

}
