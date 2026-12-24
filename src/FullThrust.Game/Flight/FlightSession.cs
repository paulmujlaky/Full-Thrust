using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Controls;
using FullThrust.Game.Platform;

namespace FullThrust.Game.Flight;

public enum GameScreen {

    Flight,
    Map,
    Pause,
    Settings,
    Keys,
    Lost,
    Summary,

}

// One flight from the pad to its end, and the screens round it: what is shown, what stops the clock and where a retry starts.
public sealed class FlightSession {

    // Real seconds an ending is left to be watched before its screen comes up.
    private const double LostDelay = 3.5;
    private const double SummaryDelay = 7;

    private const double NoticeTime = 6;

    // Radii of the body the map is seen from.
    private const double MapDistance = 3.1;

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

    public FlightSession(FlightController flight, CelestialSystem system, CelestialBody home, SimulationClock clock, TimeWarpController warp, CameraController camera, int vesselTarget, ActionMap actions, GameSettings settings) {

        Flight = flight;
        Actions = actions;
        Settings = settings;
        Views = new FlightCameras(flight.Simulation, system);

        _system = system;
        _home = home;
        _clock = clock;
        _warp = warp;
        _camera = camera;
        _vesselTarget = vesselTarget;

        ApplySettings();

    }

    public FlightController Flight { get; }

    public FlightSimulation Simulation => Flight.Simulation;

    public FlightCameras Views { get; }

    public ActionMap Actions { get; }

    public GameSettings Settings { get; }

    public bool HudVisible { get; private set; } = true;

    public bool Quit { get; set; }

    public double Rate => _warp.Rate;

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

            _screen = value;
            _clock.Paused = value is GameScreen.Pause or GameScreen.Settings or GameScreen.Keys;
            _changed = true;

            if (value == GameScreen.Map) {

                OpenMap();

            } else if (mapped) {

                _camera.Focus(_vesselTarget);
                (_camera.Rig.Distance, _camera.Rig.Yaw, _camera.Rig.Pitch) = _chase;

            }

        }

    }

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

        if (_screen != GameScreen.Flight || !Actions.WasPressed(GameAction.Camera)) {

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

        if (_screen is not (GameScreen.Flight or GameScreen.Map)) {

            return;

        }

        if (Flight.Lost is not null) {

            if (_screen == GameScreen.Map) {

                Screen = GameScreen.Flight;

            }

            _warp.Cancel();
            _wait += realSeconds;

            if (_wait > LostDelay) {

                _wait = 0;
                Screen = GameScreen.Lost;

            }

            return;

        }

        if (_summarized || Simulation.Records.Count == 0 || Simulation.Focus is { Fate: VesselFate.Flying, IsDebris: false } || Flight.Other is not null) {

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

    private void Watch(double realSeconds) {

        var records = Simulation.Records;

        if (_records > records.Count) {

            _records = records.Count;

        }

        for (; _records < records.Count; _records++) {

            var record = records[_records];

            if (record.Vessel != Simulation.Focus?.Id && record.Vessel != Flight.Lost?.Id) {

                Notice = $"{record.Name} {(record.Fate == VesselFate.Lost ? "lost" : record.Reason)}";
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

    public void Restart(Checkpoint checkpoint) {

        Flight.Restore(checkpoint);
        _clock.Set(checkpoint.Time);
        Begin();

    }

    public void NewFlight() {

        if (Flight.Vehicle is { } vehicle) {

            Launch(vehicle);

        }

    }

    public void Launch(VehicleDefinition vehicle) {

        Flight.Spawn(vehicle, _home, _clock.UniversalTime);
        Simulation.Failures.State = (ulong)Random.Shared.NextInt64();
        Begin();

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

        Screen = GameScreen.Flight;

    }

    public void ApplySettings() {

        Simulation.Failures.Rate = Settings.Failures;
        _camera.MouseSensitivity = (float)(0.0035 * Settings.MouseSpeed);
        _camera.Fly.LookSensitivity = 0.0035 * Settings.MouseSpeed;

    }

    // Over the body the vessel goes round, turned so the vessel is on this side of it.
    private void OpenMap() {

        var rig = _camera.Rig;

        _chase = (rig.Distance, rig.Yaw, rig.Pitch);

        if (Simulation.Focus is not { } vessel) {

            return;

        }

        var body = _system[vessel.Environment.Body];
        var way = double3.Normalize(vessel.CenterOfMass - _system.StateAt(body.Index, _clock.UniversalTime).Position);

        _camera.Focus(body.Index);

        rig.Distance = body.Radius * MapDistance;
        rig.Yaw = Math.Atan2(way.X, way.Z) - 0.5;
        rig.Pitch = Math.Clamp(Math.Asin(Math.Clamp(way.Y, -1, 1)) + 0.35, -1.2, 1.2);

    }

}
