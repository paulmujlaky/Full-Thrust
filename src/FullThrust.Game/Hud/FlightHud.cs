using System.Globalization;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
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

    private double _time;

    // The engines shown at the right and how wide each is drawn in metres, with whose and which stages' they are.
    private int[] _burning = [];
    private double[] _nozzles = [];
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

    private double Middle => _ui.Width * 0.5;

    public void Draw(double time) {

        _time = time;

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

    }

    private void DrawFlight() {

        if (_session.Flight.Lost is not null || _session.Simulation.Focus is not { IsDebris: false } vessel) {

            return;

        }

        _ui.Down = _ui.Height - UiCanvas.DesignHeight;
        _ui.Shade(0, 630, _ui.Width, 270, UiColor.Black.Fade(0.74));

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
        var scale = Math.Min(GaugeHeight / vessel.Reach, GaugeWidest);

        DrawStages(vessel, GaugeX, GaugeBase + vehicle.Stages[vessel.LowestStage].Base * scale, scale, 1.3);

    }

    // `y` is where the vehicle's own zero would be.
    private void DrawStages(Vessel vessel, double x, double y, double scale, double line) {

        var art = _art.For(vessel.Vehicle);

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s]) {

                DrawStage(art[s], x + Beside(vessel, s) * scale, y - vessel.Vehicle.Stages[s].Base * scale, scale, line, UiColor.White);

            }

        }

        if (vessel.Crown is { } crown) {

            DrawCrown(crown, x, y, scale, line, UiColor.White);

        }

        for (var t = 0; t < vessel.Tanks.Length; t++) {

            var tank = vessel.Vehicle.Tanks[t];

            if (!vessel.Stages[tank.Stage] || tank.Bottle) {

                continue;

            }

            var half = tank.Radius * TankWidth * scale;
            var middle = x + Beside(vessel, tank.Stage) * scale;
            var top = y - (tank.Top - Seam) * scale;
            var height = (tank.Top - tank.Bottom - Seam * 2) * scale;
            var full = height * Math.Clamp(vessel.Tanks[t] / tank.Capacity, 0, 1);

            _ui.Rect(middle - half, top, half * 2, height, UiColor.White.Fade(0.16));
            _ui.Rect(middle - half, top + height - full, half * 2, full, UiColor.White);

        }

        DrawGas(vessel, x, y, scale, line);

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
    private void DrawCrown(in Crown crown, double x, double y, double scale, double line, UiColor color) {

        const int Steps = 10;

        var count = 0;

        void Add(double across, double height) => _points[count++] = new float2((float)(x + across * scale), (float)(y - height * scale));

        Add(-crown.Radius, crown.Foot);

        for (var i = -Steps; i <= Steps && crown.NoseLength > 0; i++) {

            var turn = i / (double)Steps * Math.PI / 2;

            Add(crown.Radius * Math.Sin(turn), crown.Top - crown.NoseLength * (1 - Math.Cos(turn)));

        }

        if (crown.NoseLength <= 0) {

            Add(-crown.Radius, crown.Top);
            Add(crown.Radius, crown.Top);

        }

        Add(crown.Radius, crown.Foot);
        _ui.Polyline(_points.AsSpan(0, count), line, color, closed: true);

    }

    private void DrawStage(StageArt art, double x, double y, double scale, double line, UiColor color) {

        var place = UiPlace.At(x, y, scale);

        _ui.Stroke(art.Front, place, line, color);

        if (art.Details is { } details && scale > DetailScale) {

            _ui.Stroke(details, place, line * 0.8, color);

        }

    }

    private void DrawNumbers(Vessel vessel) {

        var environment = vessel.Environment;
        var down = vessel.Fate != VesselFate.Flying;
        var close = vessel.Flown && !down && Homing(vessel) && environment.GroundAltitude < CloseHeight;
        var speed = down ? 0 : environment.AirSpeed;

        // Once the arms are what counts, height is over their rails.
        var height = vessel.Guide.HasOffset && vessel.Guide.Choice == CatchChoice.Catch && vessel.Guide.Offset.Y > 0 ? vessel.Guide.Offset.Y : environment.GroundAltitude - vessel.Mass.CenterOfMass.Y + vessel.Vehicle.Stages[vessel.LowestStage].Base;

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
        _ui.Text(x, y, 17, double.IsFinite(value) ? Written(text, value, unit, format, null, room) : "Escape", UiColor.White, align);

    }

    private static ReadOnlySpan<char> Write(Span<char> buffer, double value, int decimals) {

        value.TryFormat(buffer, out var length, decimals > 0 ? "N1" : "N0", CultureInfo.InvariantCulture);

        return buffer[..length];

    }

    private static bool Homing(Vessel vessel) => vessel.Phase?.Program is "descent" or "brake" or "landing" or "entry";

    private void DrawEngines(Vessel vessel) {

        var stage = vessel.ActiveStage;

        if (stage < 0) {

            return;

        }

        var vehicle = vessel.Vehicle;
        var engines = Burning(vessel, stage);

        // Seen from below: boosters at the sides stay there, and one stage alone is turned a quarter so that its belly is on top.
        var flat = vehicle.Stages[0].Side;
        var rosette = Array.Exists(engines, e => vehicle.Engines[e].Stage != stage) ? RosetteRadius * Abreast : RosetteRadius;
        var arc = rosette + ArcGap;
        var x = _ui.Width - 47 - arc;
        var y = 801.0;
        var lit = 0.0;
        var (center, scale) = Rosette(vehicle, engines, rosette, RosetteNozzle);

        for (var i = 0; i < engines.Length; i++) {

            var e = engines[i];
            var position = vehicle.Engines[e].Position - center;
            var (across, down) = flat ? (position.X, position.Z) : (position.Z, -position.X);
            var state = vessel.Engines[e];
            var radius = _nozzles[i] * scale;
            var level = state.Failed ? 0 : Math.Clamp(state.Level, 0, 1);

            _ui.Ring(x + across * scale, y + down * scale, radius, 1.2, UiColor.White.Fade(0.5 + 0.5 * level));

            if (level > 0.02) {

                _ui.Circle(x + across * scale, y + down * scale, radius + 0.5, UiColor.White.Fade(level));
                lit = Math.Max(lit, level);

            }

        }

        if (lit <= 0 && vessel.Controls.Throttle <= 0) {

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

        }

        return _burning;

    }

    // The middle of a few engines, and the pixels to a metre at which all of them fit a radius.
    private static (double3 Center, double Scale) Rosette(VehicleDefinition vehicle, int[] engines, double radius, double nozzle) {

        var least = new double3(double.MaxValue, 0, double.MaxValue);
        var most = -least;
        var widest = 0.1;

        foreach (var e in engines) {

            var position = vehicle.Engines[e].Position;

            least = new double3(Math.Min(least.X, position.X), 0, Math.Min(least.Z, position.Z));
            most = new double3(Math.Max(most.X, position.X), 0, Math.Max(most.Z, position.Z));
            widest = Math.Max(widest, vehicle.Engines[e].Engine.Data.ExitDiameter / 2);

        }

        var center = (least + most) * 0.5;
        var reach = widest;

        foreach (var e in engines) {

            var off = vehicle.Engines[e].Position - center;

            reach = Math.Max(reach, Math.Sqrt(off.X * off.X + off.Z * off.Z) + vehicle.Engines[e].Engine.Data.ExitDiameter / 2);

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
        var before = clock[0] == '−' ? 1 : 0;

        // The digits stay in the middle when the sign before them goes, and what stands beside them keeps clear of the longest clock.
        var width = _ui.Text(Middle, 867, 16, clock[before..], UiColor.White.Fade(0.85), UiAlign.Middle);

        _ui.Text(Middle - width / 2, 867, 16, clock[..before], UiColor.White.Fade(0.85), UiAlign.Right);

        if (vessel.Guide.Engaged && vessel.Fate == VesselFate.Flying && vessel.Situation != VesselSituation.Held) {

            _ui.Text(Middle - ClockReach - 12, 867, 16, "Autopilot", UiColor.Accent, UiAlign.Right);

        }

        DrawRate(Middle + ClockReach + 12, 867);

    }

    private void DrawRate(double x, double y, UiAlign align = UiAlign.Left) {

        if (_session.Rate <= 1) {

            return;

        }

        Span<char> text = stackalloc char[24];

        text[0] = '×';
        ((long)_session.Rate).TryFormat(text[1..], out var length, "N0", CultureInfo.InvariantCulture);
        _ui.Text(x, y, 16, text[..(length + 1)], UiColor.Accent, align);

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

        var x = _ui.Width - 236;
        var bottom = other.Vehicle.Stages[other.LowestStage].Base;
        var scale = Math.Min(Height / other.Reach, 1.55);

        DrawStages(other, x, 854 + bottom * scale, scale, 1.1);
        Key(x + 26, 853, _session.Actions.KeyName(GameAction.SwitchVehicle));

    }

    private void DrawPrompts(Vessel vessel) {

        var simulation = _session.Simulation;
        var actions = _session.Actions;
        var program = vessel.Phase?.Program;

        // Clear of the taller drawings.
        var y = program == "entry" ? 712.0 : program is "descent" or "brake" or "landing" ? 700.0 : 742.0;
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

                Prompt(actions.KeyName(GameAction.NextStep), vessel.Situation == VesselSituation.Held ? "Launch" : step);

            } else if (!guide.Engaged && vessel.Phase is { } phase) {

                Prompt(actions.KeyName(GameAction.Assist), phase.Name);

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

        if (vessel.Guide.Engaged || !vessel.Guide.HasAttitude || vessel.Situation != VesselSituation.Flying || _session.Views.View == FlightView.Onboard) {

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
