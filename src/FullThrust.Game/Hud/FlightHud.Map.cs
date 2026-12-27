using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight;
using FullThrust.Game.Platform;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The map: the way come and the way ahead, and what lies along it.
public sealed partial class FlightHud {

    private const int OrbitSteps = 180;

    // Where the choice of what to look at stands, under the top of the screen.
    private const double MapChoice = 58;

    // A body that would be drawn smaller than this gets a mark of this size, and a ring round where it will be is never closer.
    private const double LeastBody = 3;
    private const double LeastRing = 7;

    // Metres between low and high point under which an orbit is as good as round.
    private const double NearRound = 2_000;

    private const int TagSize = 14;
    private const double TagLine = 17;

    private readonly FlownWay _flown = new();
    private readonly List<double3> _way = [];

    private readonly List<(double Left, double Top, double Right, double Bottom)> _tags = [];

    // Where the body in the middle is on the screen: names stand on the side away from it.
    private double _tagsFrom;

    // What lines are drawn on the screen, as pairs of ends, for words to keep off.
    private readonly List<(float2 From, float2 To)> _lines = [];

    private readonly List<string> _mapNames = [];

    private VehicleDefinition? _siteOf;
    private double3? _site;

    private void DrawMap() {

        if (_session.Simulation.Focus is not { IsDebris: false } vessel) {

            return;

        }

        _ui.Down = _ui.Height - UiCanvas.DesignHeight;
        _tags.Clear();
        _lines.Clear();

        var view = _session.MapView;
        var body = _system[vessel.Environment.Body];
        var about = view switch { MapView.Moon => _session.Moon ?? body, MapView.Path => body, _ => _system.Root };
        var center = _system.StateAt(about.Index, _time).Position;
        var orbit = _session.Simulation.Orbit(vessel);
        var flying = vessel.Situation != VesselSituation.Held;

        _tagsFrom = Project(center, out var middle) ? middle.X : 0;

        if (view == MapView.Path) {

            DrawPath(_session.Path.Flown, center, body.Radius, 0.75, dotted: true);
            DrawPath(_session.Path.Points, center, body.Radius, 0.9);

        } else if (flying) {

            DrawWay(vessel, orbit, about, center);

        }

        if (_session.Simulation.Target(vessel) is { } pad) {

            Mark(_system.BodyFixedToWorld(pad.Body, pad.Center, _time).Position, center, about.Radius, 4, UiColor.White.Fade(0.8));

        }

        if (view == MapView.Path && vessel.Guide.HasImpact && _session.Path.Lands) {

            Mark(_session.Path.Points[^1], center, body.Radius, 4, UiColor.Accent);

        } else if (view != MapView.Path && vessel.Guide.HasImpact && Homing(vessel)) {

            Mark(_system.BodyFixedToWorld(body.Index, vessel.Guide.Impact, _time).Position, center, about.Radius, 4, UiColor.Accent);

        }

        // The vessel's own place is kept clear of names.
        if (Mark(vessel.CenterOfMass, center, about.Radius, 5.5, UiColor.White) is { } own) {

            _tags.Add((own.X - 6, own.Y - 6, own.X + 6, own.Y + 6));

        }

        DrawBurn(vessel, body, view, about, center);

        if (view == MapView.Both || view == MapView.Planet && _session.Track is not null) {

            DrawBodies(center);

        }

        if (view != MapView.Path) {

            DrawPasses(about, center);

        }

        if (view == MapView.Moon) {

            DrawMoon(vessel, orbit, about, center);

        }

        Span<char> text = stackalloc char[40];

        if (flying && orbit.IsClosed) {

            Reading(64, 853, body.IsRoot ? "Apogee" : "Apolune", (orbit.Apoapsis - body.Radius) / 1000, "km", OrbitRoom);

        }

        if (orbit.Periapsis > body.Radius) {

            Reading(184, 853, body.IsRoot ? "Perigee" : "Perilune", (orbit.Periapsis - body.Radius) / 1000, "km", OrbitRoom);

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

        if (!vessel.Guide.Engaged && vessel.Phase is { } phase && flying) {

            Prompt(actions.KeyName(GameAction.Assist), phase.Name);

        }

        Prompt(actions.KeyName(GameAction.Map), "Close");
        PlacePrompts(853);

        if (vessel.Guide.Engaged && vessel.Fate == VesselFate.Flying) {

            _ui.Text(Middle, 822, 15, "Autopilot", UiColor.Accent, UiAlign.Middle);

        }

        ChooseView(view);

    }

    private void ChooseView(MapView view) {

        var views = _session.MapViews;

        if (views.Count < 2) {

            return;

        }

        _mapNames.Clear();

        var now = -1;
        var width = 0.0;

        for (var i = 0; i < views.Count; i++) {

            _mapNames.Add(views[i] switch {

                MapView.Path => "Path",
                MapView.Planet => _system.Root.Name,
                MapView.Both => $"{_system.Root.Name} and {_session.Moon!.Name}",
                _ => _session.Moon!.Name,

            });

            now = views[i] == view ? i : now;
            width += _ui.Measure(16, Named(_mapNames[i])) + 32;

        }

        if (Pills("map", Middle - width / 2, MapChoice - _ui.Down, _mapNames, now) is { } next) {

            _session.ShowMap(views[next]);

        }

    }

    // Both seen from a body that does not turn, so that they meet at the vessel.
    private void DrawWay(Vessel vessel, OrbitalElements orbit, CelestialBody about, double3 center) {

        var body = _system[vessel.Environment.Body];
        var track = _session.Track;

        if (track is null) {

            DrawOrbitLine(orbit, body, center, about.Radius, 0.9);

            return;

        }

        _flown.Update(_system, vessel.Trail, about.Index);
        _way.Clear();

        foreach (var point in _flown.Points) {

            _way.Add(point);

        }

        _way.Add(vessel.CenterOfMass - center);
        DrawPath(CollectionsMarshal.AsSpan(_way), center, about.Radius, 0.75, dotted: true, from: center);

        _way.Clear();
        _way.Add(vessel.CenterOfMass - center);

        foreach (var point in track.From(about.Index)[track.After(_time)..]) {

            _way.Add(point);

        }

        DrawPath(CollectionsMarshal.AsSpan(_way), center, about.Radius, 0.9, from: center);

    }

    // Planet and moon by name, with a mark where they are too small to be seen.
    private void DrawBodies(double3 center) {

        Name(_system.Root);

        if (_session.Moon is { } moon) {

            Name(moon);

        }

        void Name(CelestialBody body) {

            var place = _system.StateAt(body.Index, _time).Position;

            if (!Project(place, out var seen)) {

                return;

            }

            var size = Pixels(place, body.Radius);

            if (size < LeastBody) {

                _ui.Circle(seen.X, seen.Y, LeastBody, UiColor.White.Fade(0.6));

            }

            Tag(seen, Math.Max(size, LeastBody), body.Name, "", UiColor.White.Fade(0.62));

        }

    }

    // Where it comes by the moon, and where it meets the air at home.
    private void DrawPasses(CelestialBody about, double3 center) {

        if (_session.Track is not { } track) {

            return;

        }

        Span<char> height = stackalloc char[24];
        Span<char> clock = stackalloc char[24];

        foreach (var body in _system.Bodies) {

            // From the moon only its own is of interest.
            if (!about.IsRoot && body != about || track.Pass(body.Index) is not { } pass || pass.Time < _time) {

                continue;

            }

            var point = center + track.At(pass.Time).Position - _system.StateAt(about.Index, pass.Time).Position;
            var middle = center + _system.StateAt(body.Index, pass.Time).Position - _system.StateAt(about.Index, pass.Time).Position;
            var ring = body == about ? 0 : Math.Max(Pixels(middle, body.Radius), LeastRing);

            // Seen from elsewhere the body itself will have moved on to there by then.
            if (ring > 0 && Project(middle, out var there)) {

                _ui.Ring(there.X, there.Y, ring, 1.2, UiColor.White.Fade(0.5));

            }

            if (!Seen(point, center, about.Radius) || !Project(point, out var place)) {

                continue;

            }

            if (ring <= LeastRing * 1.5 && ring > 0) {

                place = Project(middle, out var over) ? over : place;

            } else {

                _ui.Circle(place.X, place.Y, 4, UiColor.White);

            }

            Tag(place, Math.Max(ring <= LeastRing * 1.5 ? ring : 0, 4), pass.Meets ? body.HasAtmosphere ? "Entry" : "Impact" : Written(height, (pass.Distance - body.Radius) / 1000, "km", "N0"), Clock(clock, pass.Time - _time), UiColor.White);

        }

    }

    // What goes round the moon, and what stands on it.
    private void DrawMoon(Vessel vessel, OrbitalElements orbit, CelestialBody moon, double3 center) {

        Span<char> first = stackalloc char[24];
        Span<char> second = stackalloc char[24];

        if (vessel.Environment.Body == moon.Index && vessel.Situation != VesselSituation.Held && _session.Track is null && orbit.Periapsis > moon.Radius && orbit.Apoapsis - orbit.Periapsis > NearRound) {

            var period = orbit.Period(moon.GravitationalParameter);
            var since = Since(orbit) * period;

            End(orbit.Periapsis, 0, period - since, first, second);
            End(orbit.Apoapsis, Math.PI, since < period / 2 ? period / 2 - since : period * 1.5 - since, first, second);

        }

        var stands = false;

        foreach (var other in _session.Simulation.Vessels) {

            if (other == vessel || other.IsDebris || other.Phase is null || other.Spawn != vessel.Spawn || other.Fate == VesselFate.Lost || other.Situation == VesselSituation.Docked || other.Environment.Body != moon.Index) {

                continue;

            }

            var landed = other.Situation == VesselSituation.Held;

            stands |= landed;

            if (!landed) {

                DrawOrbitLine(_session.Simulation.Orbit(other), moon, center, moon.Radius, 0.35);

            }

            if (Mark(other.CenterOfMass, center, moon.Radius, 4, UiColor.White.Fade(0.7)) is { } place) {

                var distance = (other.CenterOfMass - vessel.CenterOfMass).Length();

                Tag(place, 4, Named(other.Vehicle.Stages[Math.Max(other.HighestStage, 0)].Data.Name), vessel.Environment.Body == moon.Index ? Written(first, distance / 1000, "km", distance < 100_000 ? "N1" : "N0") : "", UiColor.White.Fade(0.7));

            }

        }

        if (stands || vessel.Situation == VesselSituation.Held && vessel.Environment.Body == moon.Index || Site(vessel.Vehicle, moon) is not { } site) {

            return;

        }

        var ground = _system.BodyFixedToWorld(moon.Index, site, _time).Position;

        if (Seen(ground, center, moon.Radius) && Project(ground, out var spot)) {

            _ui.Ring(spot.X, spot.Y, 4.5, 1.4, UiColor.White.Fade(0.8));
            Tag(spot, 5, "Landing site", "", UiColor.White.Fade(0.8));

        }

        void End(double radius, double angle, double left, Span<char> first, Span<char> second) {

            var there = orbit;

            there.TrueAnomaly = angle;

            if (Mark(center + there.ToState(moon.GravitationalParameter).Position, center, moon.Radius, 3.5, UiColor.White.Fade(0.8)) is { } place) {

                Tag(place, 4, Written(first, (radius - moon.Radius) / 1000, "km", "N0"), Clock(second, left), UiColor.White.Fade(0.8));

            }

        }

    }

    // Share of its round since the lowest point.
    private static double Since(OrbitalElements orbit) {

        var e = orbit.Eccentricity;
        var half = 2 * Math.Atan2(Math.Sqrt(1 - e) * Math.Sin(orbit.TrueAnomaly / 2), Math.Sqrt(1 + e) * Math.Cos(orbit.TrueAnomaly / 2));
        var share = (half - e * Math.Sin(half)) / (2 * Math.PI);

        return share - Math.Floor(share);

    }

    private double3? Site(VehicleDefinition vehicle, CelestialBody moon) {

        if (_siteOf == vehicle) {

            return _site;

        }

        _siteOf = vehicle;
        _site = vehicle.Data.Phases.Find(p => p.Program == "moon-landing") is { } phase ? MoonLandingProgram.Place(moon, phase) : null;

        return _site;

    }

    // Where the next burn begins and what it changes, or else where the vessel next needs its pilot.
    private void DrawBurn(Vessel vessel, CelestialBody body, MapView view, CelestialBody about, double3 center) {

        var burn = vessel.Guide.Burn;
        var speed = burn.Speed.Length();
        var planned = vessel.Guide.Engaged && burn.Start > _time && speed > 0.01;

        if (view == MapView.Path || !planned && (_session.NextEvent is null || vessel.Phase?.Program is not ("orbit" or "deorbit" or "coast" or "transfer"))) {

            return;

        }

        var time = planned ? burn.Start : _session.NextEvent!.Value;

        if (Falling(vessel, body, time) is not { } there) {

            return;

        }

        var place = Mark(center + there - _system.StateAt(about.Index, _session.Track is null ? _time : time).Position, center, about.Radius, 5, UiColor.Accent);

        if (place is not { } spot) {

            return;

        }

        Span<char> clock = stackalloc char[24];
        Span<char> text = stackalloc char[24];

        if (planned) {

            Tag(spot, 5, Written(text, speed, "m/s", speed < 100 ? "N1" : "N0"), Clock(clock, time - _time), UiColor.White);

        } else {

            Tag(spot, 5, Clock(clock, time - _time), "", UiColor.White);

        }

    }

    // Where the vessel will be if it only falls: along its track, or on its orbit about where the body is now.
    private double3? Falling(Vessel vessel, CelestialBody body, double time) {

        if (_session.Track is { } track) {

            return time < track.End ? track.At(time).Position : null;

        }

        var frame = _system.StateAt(body.Index, _time);

        return frame.Position + _system.Propagator.Propagate(new StateVector(vessel.CenterOfMass - frame.Position, vessel.Velocity - frame.Velocity), body.GravitationalParameter, time - _time).Position;

    }

    private void Line(int count, double width, UiColor color, double dash = 0, double gap = 0) {

        _ui.Polyline(_points.AsSpan(0, count), width, color, dash: dash, gap: gap);

        for (var i = 1; i < count; i++) {

            _lines.Add((_points[i - 1], _points[i]));

        }

    }

    private bool Crossed((double Left, double Top, double Right, double Bottom) box) {

        foreach (var (from, to) in _lines) {

            if (Math.Max(from.X, to.X) > box.Left && Math.Min(from.X, to.X) < box.Right && Math.Max(from.Y, to.Y) > box.Top && Math.Min(from.Y, to.Y) < box.Bottom) {

                return true;

            }

        }

        return false;

    }

    // Up to two lines beside a place, on the first side of it where nothing is written yet, clear of lines if one is; left out where there is no room at all.
    private void Tag(float2 place, double size, ReadOnlySpan<char> first, ReadOnlySpan<char> second, UiColor color) {

        const double Gap = 7;

        var lines = second.IsEmpty ? 1 : 2;
        var width = Math.Max(_ui.Measure(TagSize, first), second.IsEmpty ? 0 : _ui.Measure(TagSize, second));

        for (var round = 0; round < 8; round++) {

            var side = round % 4;
            var left = side % 2 == 1 != place.X < _tagsFrom - 1;
            var under = side >= 2;
            var x = left ? place.X - size - Gap : place.X + size + Gap;
            var top = under ? place.Y + size * 0.4 : place.Y - size * 0.4 - lines * TagLine;
            var box = (Left: left ? x - width : x, Top: top, Right: left ? x : x + width, Bottom: top + lines * TagLine);

            if (_tags.Exists(t => t.Left < box.Right && t.Right > box.Left && t.Top < box.Bottom && t.Bottom > box.Top) || round < 4 && Crossed(box)) {

                continue;

            }

            _tags.Add(box);
            _ui.Text(x, top + 13, TagSize, first, color, left ? UiAlign.Right : UiAlign.Left);

            if (!second.IsEmpty) {

                _ui.Text(x, top + 13 + TagLine, TagSize, second, color.Fade(0.65), left ? UiAlign.Right : UiAlign.Left);

            }

            return;

        }

    }

    // A length across the line of sight, on the screen.
    private double Pixels(double3 point, double length) => length / Math.Max((point - _camera.Position).Length(), 1) * _ui.Height * 0.5 / Math.Tan(_camera.VerticalFov * 0.5);

    // Points nearer together on the screen than the eye can tell are passed over. `from` is where they are counted from.
    private void DrawPath(ReadOnlySpan<double3> path, double3 center, double radius, double opacity, bool dotted = false, double3 from = default) {

        const float Apart = 3;

        var (dot, gap) = dotted ? (2, 5) : (0, 0);
        var count = 0;

        for (var i = 0; i < path.Length; i++) {

            var point = from + path[i];
            var seen = Seen(point, center, radius) && Project(point, out _points[count]);

            if (seen && count > 0 && i < path.Length - 1 && (_points[count] - _points[count - 1]).Length() < Apart) {

                continue;

            }

            if (seen && ++count < _points.Length) {

                continue;

            }

            Line(count, 1.6, UiColor.White.Fade(opacity), dash: dot, gap: gap);

            // A full run goes on from where it stopped, one that went behind the body starts afresh.
            _points[0] = _points[Math.Max(count - 1, 0)];
            count = seen ? 1 : 0;

        }

        Line(count, 1.6, UiColor.White.Fade(opacity), dash: dot, gap: gap);

    }

    // Round a body, without the part behind the one looked at.
    private void DrawOrbitLine(OrbitalElements orbit, CelestialBody body, double3 center, double radius, double opacity) {

        if (!orbit.IsClosed) {

            return;

        }

        var middle = _system.StateAt(body.Index, _time).Position;
        var count = 0;

        for (var i = 0; i <= OrbitSteps; i++) {

            orbit.TrueAnomaly = Math.Tau * i / OrbitSteps;

            var position = orbit.ToState(body.GravitationalParameter).Position;
            var point = middle + position;

            if (position.Length() > body.Radius && Seen(point, center, radius) && Project(point, out var place)) {

                _points[count++] = place;

                continue;

            }

            Line(count, 1.4, UiColor.White.Fade(opacity));
            count = 0;

        }

        Line(count, 1.4, UiColor.White.Fade(opacity));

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
