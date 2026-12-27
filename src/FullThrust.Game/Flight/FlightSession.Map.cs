using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;

namespace FullThrust.Game.Flight;

// What the map is centred on: the path ahead from its side, the planet, its moon, or both of them.
public enum MapView {

    Path,
    Planet,
    Both,
    Moon,

}

// The map: what it can look at, and how it is framed.
public sealed partial class FlightSession {

    // Radii of the body the map is seen from.
    private const double MapDistance = 3.1;

    // How far from a body it is seen from for what goes round or past it to fit, by its distance.
    private const double MapRoom = 2.4;

    // The close map: reaches of the path it is seen from, nearest and at first, and radians above level.
    private const double PathNearest = 0.2;
    private const double PathDistance = 2;
    private const double PathPitch = 0.35;

    // The same for planet and moon together, and real seconds most of a change of its framing takes.
    private const double BothNearest = 0.05;
    private const double BothDistance = 1.75;
    private const double BothPitch = 1;
    private const double BothEase = 0.4;

    // Real seconds before the way ahead is worked out again.
    private const double TrackPause = 0.25;

    private readonly List<MapView> _views = [];

    private MapView _usual;

    private int _tracked = -1;
    private double _trackAge;

    // Of planet and moon together, from the planet.
    private double3 _bothMiddle;
    private double _bothReach;

    public MapPath Path { get; } = new();

    public MapView MapView { get; private set; }

    // Those there are to choose from.
    public IReadOnlyList<MapView> MapViews => _views;

    // The way ahead where one body alone does not decide it, or null.
    public SpaceTrack? Track { get; private set; }

    public CelestialBody? Moon => _system.Root.Children.Count > 0 ? _system.Root.Children[0] : null;

    public void ShowMap(MapView view) {

        MapView = view;
        _camera.Middle = null;
        _camera.Upright = false;

        if (Simulation.Focus is not { } vessel) {

            return;

        }

        switch (view) {

            case MapView.Path:

                ShowPath(vessel);

                break;

            case MapView.Both:

                ShowBoth(vessel);

                break;

            default:

                ShowBody(vessel, view == MapView.Moon && Moon is { } moon ? moon : _system.Root);

                break;

        }

    }

    private void ShowMap() {

        if (Simulation.Focus is { } vessel) {

            _trackAge = TrackPause;
            Settle(vessel, 0);

        }

        ShowMap(MapView);

    }

    private void UpdateMap(double realSeconds) {

        if (Simulation.Focus is not { } vessel) {

            return;

        }

        if (Settle(vessel, realSeconds)) {

            ShowMap(MapView);

        } else if (MapView == MapView.Path) {

            FollowPath(vessel);

        } else if (MapView == MapView.Both) {

            FollowBoth(vessel, realSeconds);

        }

    }

    // Keeps up with where the vessel is; returns whether the map has something else to look at than before.
    private bool Settle(Vessel vessel, double realSeconds) {

        var body = _system[vessel.Environment.Body];
        var state = new StateVector(vessel.CenterOfMass, vessel.Velocity);
        var time = _clock.UniversalTime;
        var deep = vessel.Situation != VesselSituation.Held && !SpacePath.Plain(body, Simulation.Orbit(vessel));

        _trackAge += realSeconds;

        if (!deep) {

            Track = null;

        } else if (Track is null || _tracked != vessel.Id || _trackAge >= TrackPause && !Track.Holds(state, time)) {

            Track = new SpaceTrack(_system, state, time);
            (_tracked, _trackAge) = (vessel.Id, 0);

        }

        _views.Clear();

        if (!deep) {

            _views.Add(MapView.Path);

        }

        _views.Add(MapView.Planet);

        if (Moon is not null && (deep || !body.IsRoot || vessel.Vehicle.Data.Lunar)) {

            _views.Add(MapView.Both);
            _views.Add(MapView.Moon);

        }

        var usual = !body.IsRoot ? MapView.Moon : deep ? MapView.Both : MapView.Path;

        // A choice of the player's lasts until the flight has come somewhere else.
        var view = usual == _usual && _views.Contains(MapView) ? MapView : _views.Contains(usual) ? usual : _views[0];
        var changed = view != MapView;

        (_usual, MapView) = (usual, view);

        return changed;

    }

    private void ShowPath(Vessel vessel) {

        var rig = _camera.Rig;

        _camera.Focus(vessel.Environment.Body);
        Path.Update(_system, vessel, _clock.UniversalTime);

        rig.Distance = Path.Reach * PathDistance;
        rig.Yaw = Path.Heading - Math.PI / 2;
        rig.Pitch = PathPitch;
        _camera.Middle = Path.Middle;

    }

    // Keeps the path framed as it grows and turns, with whatever turn and zoom the player has given the view.
    private void FollowPath(Vessel vessel) {

        var rig = _camera.Rig;
        var (reach, heading) = (Path.Reach, Path.Heading);

        Path.Update(_system, vessel, _clock.UniversalTime);

        rig.Distance *= Path.Reach / reach;
        rig.MinDistance = Path.Reach * PathNearest;
        rig.Yaw += Path.Heading - heading;

        _camera.Middle = Path.Middle;

    }

    // Over a body, turned so that the vessel, or where it will come by, is on this side of it.
    private void ShowBody(Vessel vessel, CelestialBody body) {

        var rig = _camera.Rig;
        var time = _clock.UniversalTime;
        var seen = vessel.CenterOfMass - _system.StateAt(body.Index, time).Position;
        var room = 0.0;

        if (vessel.Environment.Body != body.Index && Track?.Pass(body.Index) is { } pass) {

            seen = Track.At(pass.Time).Position - _system.StateAt(body.Index, pass.Time).Position;
            room = pass.Distance;

        } else if (vessel.Environment.Body == body.Index && (Track is not null || !body.IsRoot)) {

            room = seen.Length();

        }

        var way = double3.Normalize(seen);

        _camera.Focus(body.Index);

        rig.Distance = Math.Max(body.Radius * MapDistance, room * MapRoom);
        rig.Yaw = Math.Atan2(way.X, way.Z) - 0.5;
        rig.Pitch = Math.Clamp(Math.Asin(Math.Clamp(way.Y, -1, 1)) + 0.35, -1.2, 1.2);

    }

    // From above, with the moon to the right of the planet.
    private void ShowBoth(Vessel vessel) {

        var rig = _camera.Rig;

        _camera.Focus(_system.Root.Index);

        var moon = FrameBoth(vessel);

        rig.Distance = _bothReach * BothDistance;
        rig.MinDistance = _bothReach * BothNearest;
        rig.Yaw = Math.Atan2(-moon.Z, moon.X);
        rig.Pitch = BothPitch;

        _camera.Middle = _system.StateAt(_system.Root.Index, _clock.UniversalTime).Position + _bothMiddle;
        _camera.Upright = true;

    }

    private void FollowBoth(Vessel vessel, double realSeconds) {

        var (middle, reach) = (_bothMiddle, _bothReach);
        var share = 1 - Math.Exp(-realSeconds / BothEase);

        FrameBoth(vessel);

        _bothMiddle = double3.Lerp(middle, _bothMiddle, share);
        _bothReach = double.Lerp(reach, _bothReach, share);

        _camera.Rig.Distance *= _bothReach / reach;
        _camera.Rig.MinDistance = _bothReach * BothNearest;
        _camera.Middle = _system.StateAt(_system.Root.Index, _clock.UniversalTime).Position + _bothMiddle;

    }

    // Takes in the planet, the vessel and the moon, now and when it is come by; returns where that is last.
    private double3 FrameBoth(Vessel vessel) {

        var time = _clock.UniversalTime;
        var center = _system.StateAt(_system.Root.Index, time).Position;
        var here = vessel.CenterOfMass - center;
        var now = _system.StateAt(Moon!.Index, time).Position - center;
        var then = Track?.Pass(Moon.Index) is { } pass ? _system.StateAt(Moon.Index, pass.Time).Position - _system.StateAt(_system.Root.Index, pass.Time).Position : now;

        var least = double3.Min(double3.Min(double3.Zero, here), double3.Min(now, then));
        var most = double3.Max(double3.Max(double3.Zero, here), double3.Max(now, then));

        _bothMiddle = (least + most) * 0.5;
        _bothReach = (most - least).Length() * 0.5;

        return then;

    }

}
