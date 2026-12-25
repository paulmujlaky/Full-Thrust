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
    private const double NumbersX = 156;

    // Pixels to a metre of the vehicle's drawing: whole, and for each stage alone, never taller than this.
    private const double GaugeHeight = 280;
    private const double GaugeWidest = 3.9;

    // Share of a tank's width that its bar fills, and metres it stands off the tank's ends.
    private const double TankWidth = 0.78;
    private const double Seam = 0.3;

    // Pixels to a metre from which a drawing has room for its finer lines.
    private const double DetailScale = 2;

    private const double RosetteScale = 8.8;
    private const double RosetteRadius = 42;
    private const double ArcRadius = 53;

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
        var bottom = vehicle.Stages[vessel.LowestStage].Base;
        var scale = Math.Min(GaugeHeight / (vehicle.Stages[vessel.HighestStage].Top - bottom), GaugeWidest);

        DrawStages(vessel, GaugeX, GaugeBase + bottom * scale, scale, 1.3);

    }

    // `y` is where the vehicle's own zero would be.
    private void DrawStages(Vessel vessel, double x, double y, double scale, double line) {

        var art = _art.For(vessel.Vehicle);

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s]) {

                DrawStage(art[s], x, y - vessel.Vehicle.Stages[s].Base * scale, scale, line, UiColor.White);

            }

        }

        for (var t = 0; t < vessel.Tanks.Length; t++) {

            var tank = vessel.Vehicle.Tanks[t];

            if (!vessel.Stages[tank.Stage]) {

                continue;

            }

            var half = tank.Radius * TankWidth * scale;
            var top = y - (tank.Top - Seam) * scale;
            var height = (tank.Top - tank.Bottom - Seam * 2) * scale;
            var full = height * Math.Clamp(vessel.Tanks[t] / tank.Capacity, 0, 1);

            _ui.Rect(x - half, top, half * 2, height, UiColor.White.Fade(0.16));
            _ui.Rect(x - half, top + height - full, half * 2, full, UiColor.White);

        }

        DrawGas(vessel, x, y, scale, line);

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

        var width = _ui.Text(NumbersX, y, 30, number, UiColor.White);

        _ui.Text(NumbersX + width + 7, y, 15, unit, UiColor.White.Fade(0.75));

    }

    private static ReadOnlySpan<char> Write(Span<char> buffer, double value, int decimals) {

        value.TryFormat(buffer, out var length, decimals > 0 ? "N1" : "N0", CultureInfo.InvariantCulture);

        return buffer[..length];

    }

    private static bool Homing(Vessel vessel) => vessel.Phase?.Program is "descent" or "landing" or "entry";

    private void DrawEngines(Vessel vessel) {

        var stage = vessel.ActiveStage;

        if (stage < 0) {

            return;

        }

        var x = _ui.Width - 100;
        var y = 801.0;
        var vehicle = vessel.Vehicle;
        var engines = vehicle.Stages[stage].Engines;
        var reach = 0.1;
        var lit = 0.0;

        foreach (var e in engines) {

            reach = Math.Max(reach, Math.Sqrt(vehicle.Engines[e].Position.X * vehicle.Engines[e].Position.X + vehicle.Engines[e].Position.Z * vehicle.Engines[e].Position.Z));

        }

        var scale = Math.Min(RosetteScale, RosetteRadius / reach);

        foreach (var e in engines) {

            // Seen from below, turned a quarter so the belly is on top.
            var position = vehicle.Engines[e].Position;
            var state = vessel.Engines[e];
            var radius = Math.Min(vehicle.Engines[e].Engine.Data.ExitDiameter * 0.5, Spacing(vehicle, engines, e) * 0.38) * scale;
            var level = state.Failed ? 0 : Math.Clamp(state.Level, 0, 1);

            _ui.Ring(x + position.Z * scale, y - position.X * scale, radius, 1.2, UiColor.White.Fade(0.5 + 0.5 * level));

            if (level > 0.02) {

                _ui.Circle(x + position.Z * scale, y - position.X * scale, radius + 0.5, UiColor.White.Fade(level));
                lit = Math.Max(lit, level);

            }

        }

        if (lit <= 0 && vessel.Controls.Throttle <= 0) {

            return;

        }

        Arc(x, y, ArcRadius, 135, 405, 2.4, UiColor.White.Fade(0.25));
        Arc(x, y, ArcRadius, 135, 135 + 270 * vessel.Controls.Throttle, 2.4, UiColor.White.Fade(lit > 0 ? 1 : 0.5));

        // What the assist would set.
        if (!vessel.Guide.Engaged && vessel.Situation == VesselSituation.Flying && vessel.Guide.Throttle > 0) {

            var mark = (135 + 270 * vessel.Guide.Throttle) * Math.PI / 180;

            _ui.Line(x + Math.Cos(mark) * (ArcRadius - 4), y + Math.Sin(mark) * (ArcRadius - 4), x + Math.Cos(mark) * (ArcRadius + 4), y + Math.Sin(mark) * (ArcRadius + 4), 2.4, UiColor.Accent);

        }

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
        var auto = vessel.Guide.Engaged && vessel.Fate == VesselFate.Flying && vessel.Situation != VesselSituation.Held;
        var end = Middle - (_ui.Measure(16, clock) + (auto ? 18 + _ui.Measure(16, "Auto") : 0)) * 0.5;

        end += _ui.Text(end, 867, 16, clock, UiColor.White.Fade(0.85));

        if (auto) {

            _ui.Circle(end + 9, 861.5, 1.8, UiColor.White.Fade(0.6));

            end += 18 + _ui.Text(end + 18, 867, 16, "Auto", UiColor.Accent);

        }

        DrawRate(end + 10, 867);

    }

    private void DrawRate(double x, double y) {

        if (_session.Rate <= 1) {

            return;

        }

        Span<char> text = stackalloc char[24];

        text[0] = '×';
        ((long)_session.Rate).TryFormat(text[1..], out var length, "N0", CultureInfo.InvariantCulture);
        _ui.Text(x, y, 16, text[..(length + 1)], UiColor.Accent);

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

    // The vehicle the pilot can switch to.
    private void DrawOther() {

        if (_session.Flight.Other is not { } other) {

            return;

        }

        const double Height = 84;

        var x = _ui.Width - 236;
        var bottom = other.Vehicle.Stages[other.LowestStage].Base;
        var scale = Math.Min(Height / (other.Vehicle.Stages[other.HighestStage].Top - bottom), 1.55);

        DrawStages(other, x, 854 + bottom * scale, scale, 1.1);
        Key(x + 26, 853, _session.Actions.KeyName(GameAction.SwitchVehicle));

    }

    private void DrawPrompts(Vessel vessel) {

        var simulation = _session.Simulation;
        var actions = _session.Actions;
        var program = vessel.Phase?.Program;

        // Clear of the taller drawings.
        var y = program == "entry" ? 712.0 : program is "descent" or "landing" ? 700.0 : 742.0;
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

                Prompt(actions.KeyName(GameAction.Catch), "Catch");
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

        return !checks.Engines ? "Engine out" : !checks.Propellant ? "Low propellant" : !checks.Tower ? "Tower busy" : !checks.Path ? "Off course" : null;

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
