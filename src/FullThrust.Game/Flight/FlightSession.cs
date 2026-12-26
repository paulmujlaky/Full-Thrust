using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Controls;
using FullThrust.Game.Platform;
using FullThrust.Game.Scene;

namespace FullThrust.Game.Flight;

public enum GameScreen {

    Flight,
    Map,
    Hangar,
    Pause,
    Settings,
    Keys,
    Lost,
    Summary,
    Loading,

}

// The way to a flight, in order; the plan is a step aside from the last.
public enum HangarPage {

    Home,
    Rocket,
    Mission,
    Ready,
    Plan,

}

// One flight from the pad to its end, and the screens round it: what is shown, what stops the clock and where a retry starts.
public sealed class FlightSession {

    // Real seconds an ending is left to be watched before its screen comes up.
    private const double LostDelay = 3.5;
    private const double SummaryDelay = 7;

    private const double NoticeTime = 6;

    // Seconds the hangar's camera takes to get most of the way to what it looks at next.
    private const double LookEase = 0.25;

    // Real seconds the picture takes to go dark for another launch site and to come back, and the least and the most it waits for the ground there.
    private const double DipTime = 0.2;
    private const double UndipTime = 0.4;
    private const double LeastDark = 0.5;
    private const double MostDark = 5;

    // Real seconds the light takes to go over between the film and the pad.
    private const double FilmTime = 1.2;

    // Metres to another site that the camera goes in plain sight.
    private const double SeenWay = 40_000;

    // Radii of the body the map is seen from.
    private const double MapDistance = 3.1;

    // The close map: reaches of the path it is seen from, nearest and at first, and radians above level.
    private const double PathNearest = 0.2;
    private const double PathDistance = 2;
    private const double PathPitch = 0.35;

    // Real seconds the loading screen takes to close over what was shown and to lift again, the least it then stays, and the most it waits for the ground.
    private const double CoverTime = 0.2;
    private const double LiftTime = 0.4;
    private const double LeastWait = 0.5;
    private const double MostWait = 12;

    // How long the ground usually takes, and how much of the filling its rehearsal and the game's own start get.
    private const double GroundTime = 2;
    private const double RehearsalShare = 0.75;
    private const double StartShare = 0.85;
    private const double FillEase = 0.15;

    private readonly CelestialSystem _system;
    private readonly CelestialBody _home;
    private readonly SimulationClock _clock;
    private readonly TimeWarpController _warp;
    private readonly CameraController _camera;
    private readonly int _vesselTarget;

    private GameScreen _screen;
    private bool _changed;
    private double _wait;
    private bool _summarized;
    private int _records;
    private double _noticeLeft;

    private (double Distance, double Yaw, double Pitch) _chase;

    // What the hangar's camera is easing towards has the player's own turn and zoom on top.
    private double _middle;
    private double _zoom = 1;

    // How far the picture has gone dark, and for how long the ground has been waited for.
    private double _dip;
    private double _dark;
    private bool _away;

    private double _film;

    // What the loading screen leads to, what is done once it has closed, how full it was before the ground's turn, and for how long it has waited.
    private GameScreen _next;
    private Action? _then;
    private double _filled;
    private double _waited;

    // The mission is still being flown through for a launch, and its player has seen what is wrong with it.
    private bool _launching;
    private bool _warned;

    public FlightSession(FlightController flight, Hangar hangar, CelestialSystem system, CelestialBody home, SimulationClock clock, TimeWarpController warp, CameraController camera, int vesselTarget, ActionMap actions, GameSettings settings) {

        Flight = flight;
        Hangar = hangar;
        Actions = actions;
        Settings = settings;
        Views = new FlightCameras(flight.Simulation, system);
        Film = new ArrivalFilm(system, home, BodyScene.HomeSite.X, BodyScene.HomeSite.Y, settings.Scripted ? new Random(1) : Random.Shared);

        _system = system;
        _home = home;
        _clock = clock;
        _warp = warp;
        _camera = camera;
        _vesselTarget = vesselTarget;

        ApplySettings();

    }

    public FlightController Flight { get; }

    public Hangar Hangar { get; }

    public FlightSimulation Simulation => Flight.Simulation;

    public FlightCameras Views { get; }

    public ArrivalFilm Film { get; }

    // The home page has the film behind it.
    public bool Filming => InHangar && Page == HangarPage.Home;

    // How much of the film's light there is, from 0 to 1, while the camera is on its way into it or out.
    public double FilmShare => _film * _film * (3 - 2 * _film);

    public ActionMap Actions { get; }

    public GameSettings Settings { get; }

    public bool HudVisible { get; private set; } = true;

    public bool Quit { get; set; }

    public double Rate => _warp.Rate;

    // How far the loading screen has closed, how much of its drawing is to be seen, and how full that is; from 0 to 1.
    public double Cover { get; private set; }

    public double Shown { get; private set; }

    public double Loaded { get; private set; }

    // Whether the ground in sight has all been made.
    public Func<bool>? Grounded { get; set; }

    public bool InHangar => (_screen == GameScreen.Loading ? _next : _screen is GameScreen.Settings or GameScreen.Keys ? Behind : _screen) == GameScreen.Hangar;

    // How dark the picture behind the interface is, from 0 to 1.
    public double Dip => _dip * _dip * (3 - 2 * _dip);

    // Nothing is to be seen of the picture.
    public bool Hidden => Cover >= 1 || _dip >= 1;

    public MapPath Path { get; } = new();

    // The map shows the path ahead from its side rather than the whole body.
    public bool MapClose { get; private set; } = true;

    // How the other vehicle's flight has just ended, or null.
    public string? Notice { get; private set; }

    // The screen is drawn for the first time, so the key that raised it may still be down.
    public bool Fresh { get; private set; }

    public GameScreen Screen {

        get => _screen;

        set {

            if (value == _screen) {

                return;

            }

            var mapped = _screen == GameScreen.Map;

            if (value == GameScreen.Settings && _screen != GameScreen.Keys) {

                Behind = _screen;

            }

            _screen = value;
            _clock.Paused = value is GameScreen.Pause or GameScreen.Loading || value is GameScreen.Settings or GameScreen.Keys && Behind != GameScreen.Hangar;
            _changed = true;

            if (value == GameScreen.Map) {

                _chase = (_camera.Rig.Distance, _camera.Rig.Yaw, _camera.Rig.Pitch);
                ShowMap();

            } else if (mapped) {

                _camera.Middle = null;
                _camera.Focus(_vesselTarget);
                (_camera.Rig.Distance, _camera.Rig.Yaw, _camera.Rig.Pitch) = _chase;

            }

        }

    }

    public HangarPage Page { get; set; }

    // Where the settings go back to.
    public GameScreen Behind { get; private set; } = GameScreen.Pause;

    // Heights over the vehicle's base that the hangar looks at, or null for all of it.
    public (double Foot, double Top)? Look { get; set; }

    private bool Following => _camera.TargetIndex == _vesselTarget;

    // The last checkpoint from which what was lost can be flown again.
    public Checkpoint? Retry {

        get {

            var checkpoints = Simulation.Checkpoints;

            for (var i = checkpoints.Count - 1; i >= 0; i--) {

                if (Flight.Lost is not { } lost || checkpoints[i].Vessels[Math.Max(checkpoints[i].Focus, 0)] is { Fate: VesselFate.Flying } vessel && vessel.Stages[Math.Max(lost.LowestStage, 0)]) {

                    return checkpoints[i];

                }

            }

            return null;

        }

    }

    public void HandleKeys(InputState input, double realSeconds) {

        if (_screen == GameScreen.Loading && _launching && input.WasPressed(GlfwKey.Escape)) {

            _launching = false;
            _then = null;
            Screen = GameScreen.Hangar;

            return;

        }

        if (_screen is GameScreen.Flight or GameScreen.Map) {

            if (input.WasPressed(GlfwKey.Escape)) {

                Screen = _screen == GameScreen.Map ? GameScreen.Flight : GameScreen.Pause;

                return;

            }

            if (Following || _screen == GameScreen.Map) {

                Flight.HandleInput(Actions, realSeconds);

            }

            if (Actions.WasPressed(GameAction.Map)) {

                Screen = _screen == GameScreen.Map ? GameScreen.Flight : GameScreen.Map;

            }

            if (Actions.WasPressed(GameAction.SwitchVehicle)) {

                Flight.SwitchVehicle();
                _wait = 0;

            }

            HandleView();
            HandleTime();

        }

    }

    private void HandleView() {

        if (Actions.WasPressed(GameAction.HideHud)) {

            HudVisible = !HudVisible;

        }

        if (!Actions.WasPressed(GameAction.Camera)) {

            return;

        }

        if (_screen == GameScreen.Map) {

            MapClose = !MapClose;
            ShowMap();

            return;

        }

        // After the last of the vessel's own views comes the free camera, then back to the first.
        if (_camera.IsFree) {

            _camera.Focus(_vesselTarget);
            _camera.Rig.Distance = Views.FitDistance;

            return;

        }

        Views.Cycle();

        if (Views.View == FlightView.Chase) {

            _camera.Fly.Take(_camera.Camera, _system.DominantBodyAt(_camera.Camera.Position, _clock.UniversalTime), _clock.UniversalTime);
            _camera.Focus(_camera.TargetCount - 1);

        }

    }

    private void HandleTime() {

        if (Actions.WasPressed(GameAction.FasterTime)) {

            _warp.Step(1);

        }

        if (Actions.WasPressed(GameAction.SlowerTime)) {

            _warp.Step(-1);

        }

        if (Actions.WasPressed(GameAction.WarpToEvent)) {

            if (_warp.Level > 0) {

                _warp.Cancel();

            } else if (NextEvent is { } next) {

                _warp.WarpTo(next);

            }

        }

    }

    // When the vessel in focus next needs its pilot.
    public double? NextEvent {

        get {

            if (Simulation.Focus is not { Fate: VesselFate.Flying } vessel || vessel.Phase is not { } phase) {

                return null;

            }

            var next = vessel.Guide.EventTime - phase.Get("lead", 0);

            return next > _clock.UniversalTime + 5 ? next : null;

        }

    }

    // Once a frame, after the simulation has moved on.
    public void Update(double realSeconds) {

        Watch(realSeconds);
        Swap(realSeconds);

        _film = Hidden ? Filming ? 1 : 0 : Math.Clamp(_film + (Filming ? 1 : -1) * realSeconds / FilmTime, 0, 1);

        if (_screen == GameScreen.Loading) {

            Wait(realSeconds);

            return;

        }

        Cover = Math.Max(Cover - realSeconds / LiftTime, 0);

        if (InHangar) {

            Hangar.Update(realSeconds);
            Frame(realSeconds);

            if (Filming && !Hidden) {

                Film.Advance(realSeconds);

            }

            return;

        }

        if (_screen == GameScreen.Map && MapClose) {

            FollowPath();

        }

        if (_screen is not (GameScreen.Flight or GameScreen.Map)) {

            return;

        }

        if (Flight.Lost is { } lost && !_summarized) {

            if (_screen == GameScreen.Map) {

                Screen = GameScreen.Flight;

            }

            _warp.Cancel();
            _wait += realSeconds;

            if (_wait > LostDelay) {

                _wait = 0;

                // One that was done with its flight was never to come back.
                if (!lost.Spent) {

                    Screen = GameScreen.Lost;

                } else if (Flight.Other is not null) {

                    Flight.SwitchVehicle();

                } else {

                    _summarized = true;
                    Screen = GameScreen.Summary;

                }

            }

            return;

        }

        if (_summarized || Simulation.Records.Count + Simulation.Deliveries.Count == 0 || Simulation.Focus is { Fate: VesselFate.Flying, IsDebris: false } focus && !Delivered(focus) || Flight.Other is not null) {

            _wait = 0;

            return;

        }

        _wait += realSeconds;

        if (_wait > SummaryDelay) {

            _wait = 0;
            _summarized = true;
            Screen = GameScreen.Summary;

        }

    }

    // Puts the vehicle that waits on the pad; one on another site first has the picture go dark, as the way there is too long to be seen.
    private void Swap(double realSeconds) {

        var next = InHangar ? Hangar.Waiting : null;
        var leaves = !Filming && next is not null && Flight.WayTo(next, _home) > SeenWay;

        if (leaves && !Hidden) {

            _dip = Math.Min(_dip + realSeconds / DipTime, 1);

            return;

        }

        if (next is not null) {

            Hangar.Swap();
            (_away, _dark) = (_away || leaves, 0);

        }

        _dark += realSeconds;
        _away &= _dark < LeastDark || _dark < MostDark && Grounded?.Invoke() == false;

        if (!_away) {

            _dip = Math.Max(_dip - realSeconds / UndipTime, 0);

        }

    }

    // Whether a vessel has done all it was to do, and is in orbit or on its way out of one: nothing much happens to it any more.
    private bool Delivered(Vessel vessel) => vessel.Spent && Simulation.Orbit(vessel) is { IsClosed: true } orbit && orbit.Apoapsis + orbit.Periapsis > _system[vessel.Environment.Body].Radius * 2;

    // The game itself is loading, and is this far; a player goes on to the hangar.
    public void Start(double loaded) {

        Screen = GameScreen.Loading;
        (_next, _then) = (GameScreen.Hangar, EnterHangar);
        (Cover, Shown, Loaded, _filled) = (1, 1, loaded * StartShare, StartShare);

    }

    // Closes the loading screen, does something behind it, and lifts it from the screen that leads to.
    private void Load(Action then) {

        if (_screen == GameScreen.Loading) {

            return;

        }

        (_next, _then, _waited, _filled, _launching) = (_screen, then, 0, 0, false);
        (Shown, Loaded) = (0, 0);
        Screen = GameScreen.Loading;

    }

    private void Wait(double realSeconds) {

        Cover = Math.Min(Cover + realSeconds / CoverTime, 1);

        if (Cover < 1) {

            return;

        }

        Shown = Math.Min(Shown + realSeconds / LiftTime, 1);

        if (_launching) {

            Hangar.Update(realSeconds);
            Fill(Hangar.Progress * RehearsalShare, realSeconds);

            if (!Hangar.Ready) {

                return;

            }

            _launching = false;
            _filled = RehearsalShare;

            // Only the rehearsal could tell, so the player decides again.
            if (Hangar.Problems.Count > 0 && !_warned) {

                _then = null;
                Screen = GameScreen.Hangar;

                return;

            }

        }

        if (_then is { } then) {

            _then = null;
            then();
            _next = _screen == GameScreen.Loading ? _next : _screen;
            _waited = 0;
            Screen = GameScreen.Loading;

        }

        if (InHangar) {

            Frame(realSeconds);

        }

        _waited += realSeconds;

        var ready = _waited > MostWait || _waited > LeastWait && Grounded?.Invoke() != false;

        Fill(ready ? 1 : _filled + (0.95 - _filled) * (1 - Math.Exp(-_waited / GroundTime)), realSeconds);

        if (ready && Loaded > 0.99) {

            Screen = _next;

        }

    }

    // It never goes back.
    private void Fill(double share, double realSeconds) => Loaded += Math.Max(share - Loaded, 0) * (1 - Math.Exp(-realSeconds / FillEase));

    // Moves the hangar's camera to the part of the vehicle that is being worked on.
    private void Frame(double realSeconds) {

        if (Simulation.Focus is not { } vessel) {

            return;

        }

        var (foot, top) = Look is { } look && look.Top > look.Foot ? look : (0, vessel.Reach);
        var ease = 1 - Math.Exp(-realSeconds / LookEase);
        var zoom = _zoom + (Math.Clamp((top - foot) / vessel.Reach * 1.25, 0.12, 1) - _zoom) * ease;

        _middle += ((foot + top) / 2 - _middle) * ease;
        _camera.Rig.Distance *= zoom / _zoom;
        _zoom = zoom;

        Flight.FocusLift = _middle - vessel.Mass.CenterOfMass.Y;

    }

    private void Watch(double realSeconds) {

        var records = Simulation.Records;

        if (_records > records.Count) {

            _records = records.Count;

        }

        for (; _records < records.Count; _records++) {

            var record = records[_records];

            if (record.Vessel != Simulation.Focus?.Id && record.Vessel != Flight.Lost?.Id) {

                Notice = $"{record.Name} {(record.Fate == VesselFate.Lost && !record.Spent ? "lost" : record.Reason)}";
                _noticeLeft = NoticeTime;

            }

        }

        _noticeLeft -= realSeconds;

        if (_noticeLeft <= 0) {

            Notice = null;

        }

    }

    // Right before the screens are drawn and answer their keys.
    public void BeginDraw() {

        Fresh = _changed;
        _changed = false;

    }

    // Takes what has happened so far as known.
    public void Settle() => _records = Simulation.Records.Count;

    public void Restart(Checkpoint checkpoint) => Load(() => {

        Flight.Restore(checkpoint);
        _clock.Set(checkpoint.Time);
        Begin();

    });

    // Back on the pad with the same vehicle and flight plan.
    public void NewFlight() => Load(() => {

        if (Flight.Vehicle is { } vehicle) {

            Flight.Spawn(vehicle, Flight.Register(vehicle), _home, _clock.UniversalTime);
            Simulation.Failures.State = (ulong)Random.Shared.NextInt64();
            Begin();

        }

    });

    // Flies the hangar's mission once it has been rehearsed.
    public void Launch() {

        Load(Fly);
        (_launching, _warned) = (true, Hangar.Problems.Count > 0);

    }

    // The vehicle stands on the pad already and only takes over the rehearsed plan.
    private void Fly() {

        if (Hangar.Plan is { } plan) {

            Hangar.Equip();

            var vehicle = VehicleDefinition.Build(plan.Data);

            Flight.Spawn(vehicle, Flight.Register(vehicle), _home, _clock.UniversalTime);
            Simulation.Failures.State = (ulong)Random.Shared.NextInt64();
            Settings.Save(Actions);
            Begin();

        }

    }

    // A vehicle for the hangar to look at.
    public void Stand(VehicleDefinition vehicle, VehicleModels models) {

        Flight.Spawn(vehicle, models, _home, _clock.UniversalTime);
        Simulation.Engage(Simulation.Focus!, false);
        Views.Fit(_camera.Rig);
        _middle = Simulation.Focus!.Reach / 2;
        Started?.Invoke();
        _records = Simulation.Records.Count;

    }

    // From a flight, to change it.
    public void OpenHangar() => Load(() => {

        Page = HangarPage.Ready;
        EnterHangar();

    });

    public void EnterHangar() {

        _warp.Cancel();

        if (Flight.Vehicle is { } vehicle) {

            Stand(vehicle, Flight.Register(vehicle));

        }

        Hangar.Open();
        Film.Restart(Settings.Scripted ? new Random(1) : Random.Shared);
        Views.Reset();
        Views.Fit(_camera.Rig);
        Look = null;
        _zoom = 1;
        _middle = Simulation.Focus?.Reach / 2 ?? 0;
        _camera.Focus(_vesselTarget);
        _camera.Rig.Distance = Views.FitDistance;
        Screen = GameScreen.Hangar;

    }

    // A flight has begun, or gone back to a checkpoint.
    public event Action? Started;

    private void Begin() {

        Started?.Invoke();

        _warp.Cancel();
        _summarized = false;
        _wait = 0;
        _records = Simulation.Records.Count;
        Notice = null;
        Views.Fit(_camera.Rig);

        if (_next == GameScreen.Hangar) {

            Flight.FocusLift = 0;
            _camera.Rig.Distance = Views.FitDistance;

        }

        Screen = GameScreen.Flight;

    }

    public void ApplySettings() {

        Simulation.Failures.Rate = Settings.Failures;
        _camera.MouseSensitivity = (float)(0.0035 * Settings.MouseSpeed);
        _camera.Fly.LookSensitivity = 0.0035 * Settings.MouseSpeed;

    }

    // Beside the path ahead, or over the body the vessel goes round, turned so the vessel is on this side of it.
    private void ShowMap() {

        _camera.Middle = null;

        if (Simulation.Focus is not { } vessel) {

            return;

        }

        var rig = _camera.Rig;
        var body = _system[vessel.Environment.Body];

        _camera.Focus(body.Index);

        if (MapClose) {

            Path.Update(_system, vessel, _clock.UniversalTime);

            rig.Distance = Path.Reach * PathDistance;
            rig.Yaw = Path.Heading - Math.PI / 2;
            rig.Pitch = PathPitch;

            return;

        }

        var way = double3.Normalize(vessel.CenterOfMass - _system.StateAt(body.Index, _clock.UniversalTime).Position);

        rig.Distance = body.Radius * MapDistance;
        rig.Yaw = Math.Atan2(way.X, way.Z) - 0.5;
        rig.Pitch = Math.Clamp(Math.Asin(Math.Clamp(way.Y, -1, 1)) + 0.35, -1.2, 1.2);

    }

    // Keeps the path framed as it grows and turns, with whatever turn and zoom the player has given the view.
    private void FollowPath() {

        if (Simulation.Focus is not { } vessel) {

            return;

        }

        var rig = _camera.Rig;
        var (reach, heading) = (Path.Reach, Path.Heading);

        Path.Update(_system, vessel, _clock.UniversalTime);

        rig.Distance *= Path.Reach / reach;
        rig.MinDistance = Path.Reach * PathNearest;
        rig.Yaw += Path.Heading - heading;

        _camera.Middle = Path.Middle;

    }

}
