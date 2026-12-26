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

// The map, and what covers the flight: pause, settings, a loss and the summary.
public sealed partial class FlightHud {

    private const int OrbitSteps = 180;
    private const int KeyRows = 14;

    // Of a menu down the left.
    private const double MenuHeight = 62;

    private static readonly string[] FailureNames = ["Off", "Realistic", "Frequent"];

    private int _selected;
    private bool _binding;

    private void DrawScreen() {

        if (_session.Screen is GameScreen.Flight or GameScreen.Loading) {

            return;

        }

        Rise();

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

    // One line of a menu down the left, at the next place in it.
    private bool MenuItem(string text) {

        var y = _row;

        _row += MenuHeight;

        return Link(Edge, y, 24, text);

    }

    private void DrawPause() {

        PageTitle("Paused");
        _row = RowsTop + 40;

        if (MenuItem("Resume") || Pressed(GlfwKey.Escape)) {

            Leave(GameScreen.Flight);

            return;

        }

        if (MenuItem("Restart from")) {

            _open = _open == "restart" ? null : "restart";

        }

        if (DrawRestarts()) {

            return;

        }

        if (MenuItem("Settings")) {

            Leave(GameScreen.Settings);

        } else if (MenuItem("Change flight")) {

            Leave(_session.OpenHangar);

        } else if (MenuItem("Quit")) {

            _session.Quit = true;

        }

    }

    // Slides out from under its line of the menu. Returns whether the flight was put back.
    private bool DrawRestarts() {

        const double Width = 330;

        var share = Ease("restart", 0, _open == "restart" ? 1 : 0);

        if (share <= 0) {

            return false;

        }

        var checkpoints = _session.Simulation.Checkpoints;
        var opacity = _ui.Opacity;
        var chosen = -2;

        Span<char> text = stackalloc char[24];

        for (var i = -1; i < checkpoints.Count; i++) {

            var y = _row - 14 + (i + 1) * OptionHeight * share;
            var over = Over(Edge + 18, y - 28, Width + 24, OptionHeight);
            var color = UiColor.White.Fade(0.62 + 0.38 * Ease("restart", i + 2, over ? 1 : 0, 0));

            _ui.Opacity = opacity * Smooth(share * 1.6 - 0.6);
            _ui.Text(Edge + 30, y, 18, i < 0 ? "Launch pad" : Named(checkpoints[i].Name), color);

            if (i >= 0) {

                var liftoff = checkpoints[i].Vessels[Math.Max(checkpoints[i].Focus, 0)].LiftoffTime;

                _ui.Text(Edge + 30 + Width, y, 18, double.IsNaN(liftoff) ? "00:00" : Clock(text, checkpoints[i].Time - liftoff), color, UiAlign.Right);

            }

            if (over && share > 0.9 && Clicked(Edge + 18, y - 28, Width + 24, OptionHeight)) {

                chosen = i;

            }

        }

        _ui.Opacity = opacity;
        _row += ((checkpoints.Count + 1) * OptionHeight + 10) * share;

        if (chosen == -1) {

            Leave(_session.NewFlight);

        } else if (chosen >= 0) {

            Leave(() => _session.Restart(checkpoints[chosen]));

        }

        return chosen > -2;

    }

    private static readonly Limits Loudness = new(0, 1, 0.05);

    private void DrawSettings() {

        var settings = _session.Settings;

        PageTitle("Settings");
        _row = RowsTop;

        if (RowPills("Engine failures", FailureNames, (int)settings.Failures) is { } failures) {

            settings.Failures = (FailureRate)failures;

        }

        // Taken once the mouse lets go, as the page itself changes size with it.
        if (RowSlider("Interface size", settings.HudScale, new Limits(0.8, 1.5, 0.05), Percent, late: true) is { } size) {

            settings.HudScale = size;

        }

        if (RowSlider("Mouse speed", settings.MouseSpeed, new Limits(0.4, 2, 0.1), Percent) is { } speed) {

            settings.MouseSpeed = speed;

        }

        var fold = RowFold("Volume");

        if (RowSlider("Volume", settings.Volume, Loudness, Percent) is { } volume) {

            settings.Volume = volume;

        }

        DrawVolumes(settings, fold);

        if (RowLink("Keys", "")) {

            Leave(GameScreen.Keys);

            return;

        }

        _session.ApplySettings();

        if (GoBack()) {

            settings.Save(_session.Actions);
            Leave(_session.Behind);

        }

    }

    // Slides out from under the volume of everything.
    private void DrawVolumes(GameSettings settings, double share) {

        if (share <= 0) {

            return;

        }

        var top = _row;
        var opacity = _ui.Opacity;

        _ui.Opacity = opacity * Smooth(share * 1.6 - 0.6);

        settings.MusicVolume = Volume("Music", 0, settings.MusicVolume);
        settings.EffectsVolume = Volume("Effects", 1, settings.EffectsVolume);
        settings.InterfaceVolume = Volume("Interface", 2, settings.InterfaceVolume);

        _ui.Opacity = opacity;
        _row = top + 3 * RowHeight * share;

        double Volume(string label, int which, double now) {

            _row = top + which * RowHeight * share;

            return RowSlider(label, now, Loudness, Percent, inset: 18) ?? now;

        }

    }

    private static string Percent(double value) => string.Create(CultureInfo.InvariantCulture, $"{value * 100:N0}%");

    private void DrawKeys() {

        const double Pitch = 40;
        const double Wide = 400;
        const double Gap = 90;

        var actions = _session.Actions;
        var fresh = false;

        if (_session.Fresh) {

            _binding = false;

        }

        PageTitle("Keys");

        for (var i = 0; i < ActionMap.Count; i++) {

            var x = Edge + i / KeyRows * (Wide + Gap);
            var y = RowsTop + 30 + i % KeyRows * Pitch;
            var over = !_binding && Over(x - 12, y - 26, Wide + 24, Pitch);
            var waits = _binding && i == _selected;

            if (over && Clicked(x - 12, y - 26, Wide + 24, Pitch)) {

                (_selected, _binding, fresh, waits) = (i, true, true, true);

            }

            _ui.Text(x, y, 17, ActionMap.Label((GameAction)i), UiColor.White.Fade(0.62 + 0.38 * Ease("key", i, over || waits ? 1 : 0, 0)));

            if (waits) {

                _ui.Text(x + Wide, y, 16, "Press a key", UiColor.Accent, UiAlign.Right);

            } else {

                var name = actions.KeyName((GameAction)i);

                Key(x + Wide - KeyWidth(name), y, name);

            }

        }

        if (_binding) {

            if (!fresh && _input.Struck is { } key) {

                if (key is not (GlfwKey.Escape or GlfwKey.F3 or GlfwKey.F12)) {

                    actions.Bind((GameAction)_selected, key);

                }

                _binding = false;

            }

            return;

        }

        if (GoBack()) {

            _session.Settings.Save(actions);
            Leave(GameScreen.Settings);

        } else if (Link(Edge + 110, Bottom - ButtonHeight / 2 + 6, 18, "Reset all")) {

            actions.Reset();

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

        text.TryWrite(CultureInfo.InvariantCulture, $"{Named(lost.Name)} {(reason.StartsWith("hit") || reason.StartsWith("struck") || reason == "crashed" ? $"{reason} at {speed:N0} m/s" : reason)}", out var length);

        PageTitle("Vehicle lost");
        _ui.Text(Edge, TitleBase + 36, 18, text[..length], UiColor.White.Fade(0.7));
        _row = RowsTop + 80;

        if (_session.Retry is { } retry && (MenuItem("Retry") || Pressed(GlfwKey.Enter))) {

            Leave(() => _session.Restart(retry));

        } else if (_session.Flight.Other is { } other && MenuItem($"Continue with {StageName(other)}")) {

            Leave(() => {

                _session.Flight.SwitchVehicle();
                _session.Screen = GameScreen.Flight;

            }, GameScreen.Flight, default);

        } else if (MenuItem("Fly again")) {

            Leave(_session.NewFlight);

        } else if (MenuItem("Change flight")) {

            Leave(_session.OpenHangar);

        }

    }

    private void DrawSummary() {

        var records = _session.Simulation.Records;

        if (_session.Flight.Vehicle is not { } vehicle) {

            return;

        }

        var art = _art.For(vehicle);
        var deliveries = _session.Simulation.Deliveries;
        var lost = records.Count(r => r.Fate == VesselFate.Lost && !r.Spent);
        var home = records.Count(r => r.Fate != VesselFate.Lost);

        PageTitle(lost == 0 ? "Mission complete" : home + deliveries.Count > 0 ? "Mission partly complete" : "Mission failed");

        Span<char> text = stackalloc char[80];

        for (var i = 0; i < Math.Min(deliveries.Count, 3); i++) {

            var orbit = deliveries[i].Orbit;
            var radius = _system[deliveries[i].Body].Radius;

            text.TryWrite(CultureInfo.InvariantCulture, $"{deliveries[i].Name} released at {(orbit.Periapsis - radius) / 1000:N0} × {(orbit.Apoapsis - radius) / 1000:N0} km", out var length);
            _ui.Text(Edge, TitleBase + 36 + i * 26, 18, text[..length], UiColor.White.Fade(0.7));

        }

        // One that was never to reach an orbit is measured by how high it got.
        if (deliveries.Count == 0 && !vehicle.Data.Phases.Exists(p => p.Program == "insertion") && records.Count > 0) {

            text.TryWrite(CultureInfo.InvariantCulture, $"Reached {_session.Simulation.Vessels.Append(_session.Flight.Lost).Max(v => v?.Peak ?? 0) / 1000:N0} km", out var length);
            _ui.Text(Edge, TitleBase + 36, 18, text[..length], UiColor.White.Fade(0.7));

        }

        // All that came back or was lost stands on one line, to one scale.
        var foot = _ui.Height - 230;
        var step = Math.Min(400, (_ui.Width - Edge * 2) / Math.Max(records.Count, 1));
        var scale = records.Count == 0 ? 1 : records.Min(r => Math.Min(380 / vehicle.Stages[r.Stage].Data.Length, 110 / vehicle.Stages[r.Stage].Data.Diameter));

        _ui.Line(Edge, foot, _ui.Width - Edge, foot, 1.2, UiColor.White.Fade(0.22));

        for (var i = 0; i < records.Count; i++) {

            var record = records[i];
            var gone = record.Fate == VesselFate.Lost;
            var stage = vehicle.Stages[record.Stage].Data;
            var x = Middle + (i - (records.Count - 1) / 2.0) * step - 70;
            var beside = x + stage.Diameter * scale * 0.5 + 34;
            var y = foot - 62.0;

            DrawStage(art[record.Stage], x, foot, scale, 1.6, UiColor.White.Fade(gone ? 0.42 : 1), hangs: true, BodyFill);
            _ui.Text(beside, y, 20, Named(record.Name), UiColor.White.Fade(gone ? 0.62 : 1));
            _ui.Text(beside, y += 26, 16, gone && record.Spent ? "Expended" : record.Fate.ToString(), gone && !record.Spent ? UiColor.Accent : UiColor.White.Fade(0.62));

            if (gone) {

                continue;

            }

            if (record.Miss > 0) {

                text.TryWrite(CultureInfo.InvariantCulture, $"{record.Miss:N1} m from center", out var miss);
                _ui.Text(beside, y += 24, 16, text[..miss], UiColor.White.Fade(0.62));

            }

        }

        var line = Bottom - ButtonHeight / 2 + 6;

        if (Link(Edge, line, 18, "Change flight")) {

            Leave(_session.OpenHangar);

        } else if (Link(Edge + 160, line, 18, "Keep watching") || Pressed(GlfwKey.Escape)) {

            Leave(GameScreen.Flight);

        } else if (Primary("Fly again")) {

            Leave(_session.NewFlight);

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

            DrawPath(_session.Path.Flown, center, body.Radius, 0.75, dotted: true);
            DrawPath(_session.Path.Points, center, body.Radius, 0.9);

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

        if (vessel.Situation != VesselSituation.Held) {

            Reading(64, 853, "Apogee", (orbit.Apoapsis - body.Radius) / 1000, "km", OrbitRoom);

        }

        if (orbit.Periapsis > body.Radius && orbit.IsClosed) {

            Reading(184, 853, "Perigee", (orbit.Periapsis - body.Radius) / 1000, "km", OrbitRoom);

        }

        _ui.Text(_ui.Width - 64, 853, 16, Clock(text, SinceLiftoff(vessel)), UiColor.White.Fade(0.85), UiAlign.Right);
        DrawRate(_ui.Width - 64 - ClockReach * 2 - 14, 853, UiAlign.Right);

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

            _ui.Text(Middle, 822, 15, "Autopilot", UiColor.Accent, UiAlign.Middle);

        }

    }

    // Points nearer together on the screen than the eye can tell are passed over.
    private void DrawPath(ReadOnlySpan<double3> path, double3 center, double radius, double opacity, bool dotted = false) {

        const float Apart = 3;

        var (dot, gap) = dotted ? (2, 5) : (0, 0);
        var count = 0;

        for (var i = 0; i < path.Length; i++) {

            var seen = Seen(path[i], center, radius) && Project(path[i], out _points[count]);

            if (seen && count > 0 && i < path.Length - 1 && (_points[count] - _points[count - 1]).Length() < Apart) {

                continue;

            }

            if (seen && ++count < _points.Length) {

                continue;

            }

            _ui.Polyline(_points.AsSpan(0, count), 1.6, UiColor.White.Fade(opacity), dash: dot, gap: gap);

            // A full run goes on from where it stopped, one that went behind the body starts afresh.
            _points[0] = _points[Math.Max(count - 1, 0)];
            count = seen ? 1 : 0;

        }

        _ui.Polyline(_points.AsSpan(0, count), 1.6, UiColor.White.Fade(opacity), dash: dot, gap: gap);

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
