using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Space;
using FullThrust.Game.Flight;
using FullThrust.Game.Platform;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The map, and what covers the flight: pause, settings, a loss and the summary. Each draws itself and answers its own keys.
public sealed partial class FlightHud {

    private const int OrbitSteps = 180;
    private const int KeyRows = 14;

    private static readonly double[] HudSizes = [0.8, 0.9, 1, 1.15, 1.3, 1.5];
    private static readonly double[] MouseSpeeds = [0.4, 0.6, 0.8, 1, 1.25, 1.6, 2];

    private int _selected;
    private bool _binding;

    private void DrawScreen() {

        if (_session.Screen is GameScreen.Flight) {

            return;

        }

        if (_session.Fresh) {

            _binding = false;
            _selected = _session.Screen == GameScreen.Pause ? _session.Simulation.Checkpoints.Count - 1 : 0;

        }

        _prompts = 0;
        _ui.Rect(0, 0, _ui.Width, _ui.Height, UiColor.Black.Fade(0.66));
        _ui.Down = (_ui.Height - UiCanvas.DesignHeight) * 0.5f;

        switch (_session.Screen) {

            case GameScreen.Pause:

                DrawPause();

                break;

            case GameScreen.Settings:

                DrawSettings();

                break;

            case GameScreen.Keys:

                DrawKeys();

                break;

            case GameScreen.Lost:

                DrawLost();

                break;

            case GameScreen.Summary:

                DrawSummary();

                break;

        }

    }

    private bool Pressed(GlfwKey key) => !_session.Fresh && !_wrote && _input.WasPressed(key);

    private void Move(int count) {

        if (count > 0) {

            _selected = Math.Clamp(_selected + (Pressed(GlfwKey.Down) ? 1 : 0) - (Pressed(GlfwKey.Up) ? 1 : 0), 0, count - 1);

        }

    }

    private void DrawPause() {

        var checkpoints = _session.Simulation.Checkpoints;
        var y = 340.0;

        Move(checkpoints.Count);

        Span<char> text = stackalloc char[24];

        for (var i = 0; i < checkpoints.Count; i++) {

            var checkpoint = checkpoints[i];
            var liftoff = checkpoint.Vessels[Math.Max(checkpoint.Focus, 0)].LiftoffTime;
            var row = y + i * 34;

            if (Over(Middle - 150, row - 22, 300, 32) && _input.MouseDelta != double2.Zero || Clicked(Middle - 150, row - 22, 300, 32)) {

                _selected = i;

            }

            var color = i == _selected ? UiColor.White : UiColor.White.Fade(0.6);

            if (i < checkpoints.Count - 1) {

                _ui.Line(Middle - 130, row + 1, Middle - 130, row + 20, 1.4, UiColor.White.Fade(0.4));

            }

            _ui.Circle(Middle - 130, row - 6, i == _selected ? 6 : 4, i == _selected ? UiColor.Accent : UiColor.White.Fade(0.7));
            _ui.Text(Middle - 108, row, 18, checkpoint.Name, color);
            _ui.Text(Middle + 140, row, 16, double.IsNaN(liftoff) ? "00:00" : Clock(text, checkpoint.Time - liftoff), color, UiAlign.Right);

        }

        y += checkpoints.Count * 34 + 26;

        if (checkpoints.Count > 0) {

            Prompt("Enter", "Restart here");

        }

        Prompt("Esc", "Resume");
        PlacePrompts(y);

        if (checkpoints.Count > 0 && Answered(0, GlfwKey.Enter, y)) {

            _session.Restart(checkpoints[_selected]);

            return;

        }

        if (Answered(_prompts - 1, GlfwKey.Escape, y)) {

            _session.Screen = GameScreen.Flight;

            return;

        }

        y += 50;
        _prompts = 0;
        Prompt("S", "Settings");
        Prompt("N", "New flight");
        Prompt("H", "Hangar");
        Prompt("Q", "Quit");
        PlacePrompts(y);

        if (Answered(0, GlfwKey.S, y)) {

            _session.Screen = GameScreen.Settings;

        } else if (Answered(1, GlfwKey.N, y)) {

            _session.NewFlight();

        } else if (Answered(2, GlfwKey.H, y)) {

            _session.OpenHangar();

        } else if (Answered(3, GlfwKey.Q, y)) {

            _session.Quit = true;

        }

    }

    private void DrawSettings() {

        var settings = _session.Settings;

        Span<char> text = stackalloc char[24];

        Move(4);

        var change = (Pressed(GlfwKey.Right) ? 1 : 0) - (Pressed(GlfwKey.Left) ? 1 : 0);

        if (Row(0, 360, "Engine failures", settings.Failures switch { FailureRate.Off => "Off", FailureRate.Realistic => "Realistic", _ => "Frequent" }, change) is var failures and not 0) {

            settings.Failures = (FailureRate)Math.Clamp((int)settings.Failures + failures, 0, 2);

        }

        if (Row(1, 396, "HUD size", Percent(text, settings.HudScale), change) is var size and not 0) {

            settings.HudScale = Next(HudSizes, settings.HudScale, size);

        }

        if (Row(2, 432, "Mouse speed", Percent(text, settings.MouseSpeed), change) is var speed and not 0) {

            settings.MouseSpeed = Next(MouseSpeeds, settings.MouseSpeed, speed);

        }

        if (Row(3, 468, "Keys", "", 0) != 0 || _selected == 3 && Pressed(GlfwKey.Enter)) {

            _session.Screen = GameScreen.Keys;

            return;

        }

        _session.ApplySettings();
        Prompt("Esc", "Back");
        PlacePrompts(530);

        if (Answered(0, GlfwKey.Escape, 530)) {

            settings.Save(_session.Actions);
            _session.Screen = _session.Behind;

        }

    }

    // Returns which way its value was changed.
    private int Row(int index, double y, string label, ReadOnlySpan<char> value, int change) {

        var clicked = Clicked(Middle - 190, y - 24, 380, 36);

        if (clicked || Over(Middle - 190, y - 24, 380, 36) && _input.MouseDelta != double2.Zero) {

            _selected = index;

        }

        var color = index == _selected ? UiColor.White : UiColor.White.Fade(0.6);

        _ui.Text(Middle - 180, y, 18, label, color);

        if (value.IsEmpty) {

            Chevron(Middle + 174, y - 6, 1, color);

        } else {

            _ui.Text(Middle + 120, y, 18, value, color, UiAlign.Middle);

            if (index == _selected) {

                Chevron(Middle + 58, y - 6, -1, color);
                Chevron(Middle + 180, y - 6, 1, color);

            }

        }

        return clicked ? Cursor.X < Middle + 120 && !value.IsEmpty ? -1 : 1 : index == _selected ? change : 0;

    }

    private void Chevron(double x, double y, int side, UiColor color) {

        _ui.Polyline([new float2((float)(x - side * 3), (float)y - 5), new float2((float)(x + side * 3), (float)y), new float2((float)(x - side * 3), (float)y + 5)], 1.6, color);

    }

    private static ReadOnlySpan<char> Percent(Span<char> buffer, double value) {

        buffer.TryWrite(CultureInfo.InvariantCulture, $"{value * 100:N0}%", out var length);

        return buffer[..length];

    }

    private static double Next(double[] steps, double value, int direction) {

        var nearest = 0;

        for (var i = 0; i < steps.Length; i++) {

            nearest = Math.Abs(steps[i] - value) < Math.Abs(steps[nearest] - value) ? i : nearest;

        }

        return steps[Math.Clamp(nearest + direction, 0, steps.Length - 1)];

    }

    private void DrawKeys() {

        var actions = _session.Actions;
        var fresh = false;

        if (!_binding) {

            Move(ActionMap.Count);

            var column = (Pressed(GlfwKey.Right) ? KeyRows : 0) - (Pressed(GlfwKey.Left) ? KeyRows : 0);

            if (_selected + column >= 0 && _selected + column < ActionMap.Count) {

                _selected += column;

            }

        }

        for (var i = 0; i < ActionMap.Count; i++) {

            var x = Middle - 330 + i / KeyRows * 360;
            var y = 180 + i % KeyRows * 34;

            if (!_binding && Clicked(x - 10, y - 24, 320, 34)) {

                _selected = i;
                _binding = fresh = true;

            }

            var chosen = i == _selected;

            _ui.Text(x, y, 17, ActionMap.Label((GameAction)i), chosen ? UiColor.White : UiColor.White.Fade(0.6));

            if (chosen && _binding) {

                _ui.Text(x + 300, y, 16, "Press a key", UiColor.Accent, UiAlign.Right);

            } else {

                var name = actions.KeyName((GameAction)i);

                Key(x + 300 - KeyWidth(name), y, name);

            }

            if (chosen) {

                _ui.Circle(x - 16, y - 6, 3.4, UiColor.Accent);

            }

        }

        const double Bottom = 700;

        if (_binding) {

            if (!fresh && _input.Struck is { } key) {

                if (key is not (GlfwKey.Escape or GlfwKey.F3 or GlfwKey.F12)) {

                    actions.Bind((GameAction)_selected, key);

                }

                _binding = false;

            }

            return;

        }

        Prompt("Enter", "Change");
        Prompt("Bksp", "Reset all");
        Prompt("Esc", "Back");
        PlacePrompts(Bottom);

        if (Answered(0, GlfwKey.Enter, Bottom)) {

            _binding = true;

        } else if (Answered(1, GlfwKey.Backspace, Bottom)) {

            actions.Reset();

        } else if (Answered(2, GlfwKey.Escape, Bottom)) {

            _session.Settings.Save(actions);
            _session.Screen = GameScreen.Settings;

        }

    }

    private void DrawLost() {

        if (_session.Flight.Lost is not { } lost) {

            _session.Screen = GameScreen.Flight;

            return;

        }

        var reason = "";
        var speed = 0.0;

        foreach (var record in _session.Simulation.Records) {

            if (record.Vessel == lost.Id) {

                reason = record.Reason;
                speed = record.Speed;

            }

        }

        Span<char> text = stackalloc char[80];

        text.TryWrite(CultureInfo.InvariantCulture, $"{lost.Name} {(reason.StartsWith("hit") || reason.StartsWith("struck") || reason == "crashed" ? $"{reason} at {speed:N0} m/s" : reason)}", out var length);

        _ui.Text(Middle, 420, 26, "Vehicle lost", UiColor.White, UiAlign.Middle);
        _ui.Text(Middle, 452, 16, text[..length], UiColor.White.Fade(0.75), UiAlign.Middle);

        var retry = _session.Retry;
        var other = _session.Flight.Other;
        var retried = -1;
        var switched = -1;

        if (retry is not null) {

            retried = _prompts;
            Prompt("Enter", "Retry");

        }

        if (other is not null) {

            switched = _prompts;
            Prompt(_session.Actions.KeyName(GameAction.SwitchVehicle), StageName(other));

        }

        var renewed = _prompts;

        Prompt("N", "New flight");
        Prompt("H", "Hangar");
        PlacePrompts(516);

        if (retried >= 0 && Answered(retried, GlfwKey.Enter, 516)) {

            _session.Restart(retry!);

        } else if (switched >= 0 && Answered(switched, _session.Actions.Key(GameAction.SwitchVehicle), 516)) {

            _session.Flight.SwitchVehicle();
            _session.Screen = GameScreen.Flight;

        } else if (Answered(renewed, GlfwKey.N, 516)) {

            _session.NewFlight();

        } else if (Answered(renewed + 1, GlfwKey.H, 516)) {

            _session.OpenHangar();

        }

    }

    private void DrawSummary() {

        var records = _session.Simulation.Records;

        if (_session.Simulation.Vessels.Count == 0 && _session.Flight.Vehicle is null || _session.Flight.Vehicle is not { } vehicle) {

            return;

        }

        var art = _art.For(vehicle);
        var deliveries = _session.Simulation.Deliveries;
        var lost = 0;
        var home = 0;

        foreach (var record in records) {

            lost += record.Fate == VesselFate.Lost && !record.Spent ? 1 : 0;
            home += record.Fate == VesselFate.Lost ? 0 : 1;

        }

        _ui.Text(Middle, 230, 26, lost == 0 ? "Mission complete" : home + deliveries.Count > 0 ? "Partly complete" : "Flight over", UiColor.White, UiAlign.Middle);

        Span<char> text = stackalloc char[80];

        for (var i = 0; i < Math.Min(deliveries.Count, 3); i++) {

            var orbit = deliveries[i].Orbit;
            var radius = _system[deliveries[i].Body].Radius;

            text.TryWrite(CultureInfo.InvariantCulture, $"{deliveries[i].Name} released at {(orbit.Periapsis - radius) / 1000:N0} × {(orbit.Apoapsis - radius) / 1000:N0} km", out var length);
            _ui.Text(Middle, 264 + i * 24, 17, text[..length], UiColor.White.Fade(0.75), UiAlign.Middle);

        }

        var step = Math.Min(300, (_ui.Width - 100) / Math.Max(records.Count, 1));

        for (var i = 0; i < records.Count; i++) {

            var record = records[i];
            var gone = record.Fate == VesselFate.Lost;
            var x = Middle - (records.Count - 1) * step / 2 + i * step - 50;
            var scale = Math.Min(Math.Min(240 / vehicle.Stages[record.Stage].Data.Length, 60 / vehicle.Stages[record.Stage].Data.Diameter), 3.6);
            var y = 500.0;

            DrawStage(art[record.Stage], x, 580, scale, 1.3, UiColor.White.Fade(gone ? 0.45 : 1));
            _ui.Text(x + 60, y, 18, record.Name, UiColor.White);
            _ui.Text(x + 60, y += 24, 16, gone && record.Spent ? "Expended" : record.Fate.ToString(), gone && !record.Spent ? UiColor.Accent : UiColor.White.Fade(0.75));

            if (gone) {

                continue;

            }

            if (record.Miss > 0) {

                text.TryWrite(CultureInfo.InvariantCulture, $"{record.Miss:N1} m off", out var miss);
                _ui.Text(x + 60, y += 24, 16, text[..miss], UiColor.White.Fade(0.75));

            }

            text.TryWrite(CultureInfo.InvariantCulture, $"{record.Speed:N1} m/s", out var speed);
            _ui.Text(x + 60, y + 24, 16, text[..speed], UiColor.White.Fade(0.75));

        }

        Prompt("Enter", "Fly again");
        Prompt("H", "Hangar");
        Prompt("Esc", "Close");
        PlacePrompts(660);

        if (Answered(0, GlfwKey.Enter, 660)) {

            _session.NewFlight();

        } else if (Answered(1, GlfwKey.H, 660)) {

            _session.OpenHangar();

        } else if (Answered(2, GlfwKey.Escape, 660)) {

            _session.Screen = GameScreen.Flight;

        }

    }

    private void DrawMap() {

        if (_session.Simulation.Focus is not { IsDebris: false } vessel) {

            return;

        }

        _ui.Down = _ui.Height - UiCanvas.DesignHeight;

        var body = _system[vessel.Environment.Body];
        var center = _system.StateAt(body.Index, _time).Position;
        var orbit = _session.Simulation.Orbit(vessel);

        var close = _session.MapClose;

        if (close) {

            DrawPath(center, body.Radius);

        } else if (vessel.Situation != VesselSituation.Held) {

            DrawOrbitLine(vessel, orbit, center, body.Radius);

        }

        if (_session.Simulation.Target(vessel) is { } pad) {

            Mark(_system.BodyFixedToWorld(pad.Body, pad.Center, _time).Position, center, body.Radius, 4, UiColor.White.Fade(0.8));

        }

        if (close && vessel.Guide.HasImpact && _session.Path.Lands) {

            Mark(_session.Path.Points[^1], center, body.Radius, 4, UiColor.Accent);

        } else if (!close && vessel.Guide.HasImpact && Homing(vessel)) {

            Mark(_system.BodyFixedToWorld(body.Index, vessel.Guide.Impact, _time).Position, center, body.Radius, 4, UiColor.Accent);

        }

        Span<char> text = stackalloc char[40];

        if (!close && _session.NextEvent is { } next && vessel.Phase?.Program is "orbit" or "deorbit" or "coast" or "transfer") {

            var ahead = _system.Propagator.Propagate(new Core.Simulation.StateVector(vessel.CenterOfMass - center, vessel.Velocity - _system.StateAt(body.Index, _time).Velocity), body.GravitationalParameter, _session.NextEvent!.Value - _time).Position;

            if (Mark(center + ahead, center, body.Radius, 5, UiColor.Accent) is { } place) {

                _ui.Text(place.X - 12, place.Y - 10, 14, Clock(text, _session.NextEvent!.Value - _time), UiColor.White, UiAlign.Right);

            }

        }

        Mark(vessel.CenterOfMass, center, body.Radius, 5.5, UiColor.White);

        if (orbit.Periapsis > body.Radius && orbit.IsClosed) {

            text.TryWrite(CultureInfo.InvariantCulture, $"{(orbit.Apoapsis - body.Radius) / 1000:N0} × {(orbit.Periapsis - body.Radius) / 1000:N0} km", out var length);
            _ui.Text(64, 853, 18, text[..length], UiColor.White);

        } else if (vessel.Situation != VesselSituation.Held) {

            _ui.Text(64, 853, 18, Distance(text, "Apogee ", orbit.Apoapsis - body.Radius), UiColor.White);

        }

        var clock = Clock(text, SinceLiftoff(vessel));
        var width = _ui.Text(_ui.Width - 64, 853, 16, clock, UiColor.White.Fade(0.85), UiAlign.Right);

        DrawRate(_ui.Width - 64 - width - 54, 853);

        var actions = _session.Actions;

        _prompts = 0;

        if (_session.Rate > 1) {

            Prompt(actions.KeyName(GameAction.WarpToEvent), "Stop");

        } else if (_session.NextEvent is not null) {

            Prompt(actions.KeyName(GameAction.WarpToEvent), "Warp ahead");

        }

        if (!vessel.Guide.Engaged && vessel.Phase is { } phase && vessel.Situation != VesselSituation.Held) {

            Prompt(actions.KeyName(GameAction.Assist), phase.Name);

        }

        Prompt(actions.KeyName(GameAction.Camera), close ? "Planet" : "Path");
        Prompt(actions.KeyName(GameAction.Map), "Close");
        PlacePrompts(853);

        if (vessel.Guide.Engaged && vessel.Fate == VesselFate.Flying) {

            _ui.Text(Middle, 822, 15, "Auto", UiColor.Accent, UiAlign.Middle);

        }

    }

    // Points nearer together on the screen than the eye can tell are passed over.
    private void DrawPath(double3 center, double radius) {

        const float Apart = 3;

        var path = _session.Path.Points;
        var count = 0;

        for (var i = 0; i < path.Length; i++) {

            var seen = Seen(path[i], center, radius) && Project(path[i], out _points[count]);

            if (seen && count > 0 && i < path.Length - 1 && (_points[count] - _points[count - 1]).Length() < Apart) {

                continue;

            }

            if (seen && ++count < _points.Length) {

                continue;

            }

            _ui.Polyline(_points.AsSpan(0, count), 1.6, UiColor.White.Fade(0.9));

            // A full run goes on from where it stopped, one that went behind the body starts afresh.
            _points[0] = _points[Math.Max(count - 1, 0)];
            count = seen ? 1 : 0;

        }

        _ui.Polyline(_points.AsSpan(0, count), 1.6, UiColor.White.Fade(0.9));

    }

    // The part behind the body is left out.
    private void DrawOrbitLine(Vessel vessel, OrbitalElements orbit, double3 center, double radius) {

        if (!orbit.IsClosed) {

            return;

        }

        var mu = _system[vessel.Environment.Body].GravitationalParameter;
        var count = 0;

        for (var i = 0; i <= OrbitSteps; i++) {

            orbit.TrueAnomaly = Math.Tau * i / OrbitSteps;

            var position = orbit.ToState(mu).Position;
            var point = center + position;

            if (position.Length() > radius && Seen(point, center, radius) && Project(point, out var place)) {

                _points[count++] = place;

                continue;

            }

            _ui.Polyline(_points.AsSpan(0, count), 1.4, UiColor.White.Fade(0.9));
            count = 0;

        }

        _ui.Polyline(_points.AsSpan(0, count), 1.4, UiColor.White.Fade(0.9));

    }

    private float2? Mark(double3 point, double3 center, double radius, double size, UiColor color) {

        if (!Seen(point, center, radius) || !Project(point, out var place)) {

            return null;

        }

        _ui.Circle(place.X, place.Y, size, color);

        return place;

    }

    // Whether the body does not stand between the camera and a point.
    private bool Seen(double3 point, double3 center, double radius) {

        var way = point - _camera.Position;
        var distance = way.Length();
        var along = double3.Dot(center - _camera.Position, way) / distance;

        if (along <= 0 || along >= distance) {

            return true;

        }

        return (_camera.Position + way * (along / distance) - center).Length() > radius * 0.997;

    }

}
