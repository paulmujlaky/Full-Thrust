using System.Diagnostics;
using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight;
using FullThrust.Game.Controls;
using FullThrust.Game.Rendering;

namespace FullThrust.Game;

// Scripted runs: fly unseen to a moment, let the ground load with time stopped, then take pictures an even step apart.
public sealed partial class GameApp {

    // Seconds drawn before the first picture, so that smoke and fire have built up, and the longest step they are drawn at.
    private const double LeadIn = 2;
    private const double LongestStep = 1.0 / 30;

    // Frames without new ground after which all of it is there, and seconds waited at most: before the first picture, and before each later one.
    private const int StillFrames = 45;
    private const double LongestSettle = 20;
    private const double LongestPause = 0.5;

    private double _lead;
    private bool _settling;

    private void RunCapture() {

        var watch = Stopwatch.StartNew();
        var capture = _renderer.Capture;

        capture.BeginRun(_options.CaptureDirectory);
        ShowScreen();
        Settle(StillFrames, LongestSettle);

        var settled = watch.Elapsed.TotalSeconds;
        var from = _clock.UniversalTime + _lead;

        for (var i = 0; i < _options.Frames && !_window.ShouldClose; i++) {

            Advance(i == 0 ? _lead : _options.FrameStep, Path.Combine(_options.CaptureDirectory, $"frame-{i:D3}.png"));

            if (i == 0) {

                _scriptSeconds = 0;
                _renderer.Profiler.ResetAverages();

            }

        }

        capture.EndRun(Path.Combine(_options.CaptureDirectory, "sheet.png"));
        LogCapture(from, settled, watch.Elapsed.TotalSeconds - settled);
        _window.ShouldClose = true;

    }

    private bool Unsettled => _terrain is { JobsInFlight: > 0 } || _scatter is { PlantsSettled: false };

    // Moves time on and takes a picture of the last frame.
    private void Advance(double seconds, string picture) {

        var steps = Math.Max((int)Math.Ceiling(seconds / LongestStep - 1e-6), 1);

        for (var i = 0; i < steps && !_window.ShouldClose; i++) {

            if (i == steps - 1) {

                Settle(1, Unsettled ? LongestPause : 0);
                _renderer.Capture.Request(picture);

            }

            _scriptSeconds += seconds / steps;
            TakeCatch();
            Glfw.PollEvents();
            Frame(seconds / steps);

        }

        // A frame may be skipped as the window changes.
        Settle(1, _renderer.Capture.IsPending ? 1 : 0);

    }

    // Draws with time stopped until the ground in sight and the plants on it are there.
    private void Settle(int still, double longest) {

        var paused = _clock.Paused;
        var watch = Stopwatch.StartNew();
        var calm = 0;

        _clock.Paused = _settling = true;

        while (calm < still && watch.Elapsed.TotalSeconds < longest && !_window.ShouldClose) {

            Glfw.PollEvents();
            Frame(1 / 60.0);
            calm = Unsettled ? 0 : calm + 1;

        }

        _clock.Paused = paused;
        _settling = false;

    }

    private void ShowScreen() {

        if (Enum.TryParse<HangarPage>(_options.Screen, true, out var page)) {

            _session.Page = page;
            _session.EnterHangar();

            if (page == HangarPage.Build) {

                _session.EnterShop(RocketEditor.Copy(_hangar.Preset, "built", "Built", _hangar.Library));

            }

        } else if (Enum.TryParse<GameScreen>(_options.Screen, true, out var screen)) {

            if (screen == GameScreen.Hangar) {

                _session.EnterHangar();

            }

            _session.Screen = screen;

        }

    }

    // Brings a flight to the moment it is to be seen at.
    private void FlyAhead() {

        var simulation = _flight.Simulation;

        if (simulation.Focus is not { } vessel) {

            return;

        }

        if (_options.FlyAt is { } place) {

            simulation.Engage(vessel, true);
            FlyInto(simulation, vessel.Vehicle, place);

        }

        simulation.Blasts.Clear();
        _session.Settle();

        if (Enum.TryParse<FlightView>(_options.View, true, out var view)) {

            for (var i = 0; i < 3 && _session.Views.View != view; i++) {

                _session.Views.Cycle();

            }

        }

    }

    // Lets the plan fly itself, in long leaps where nothing happens, until a phase begins and so many seconds more.
    private void FlyInto(FlightSimulation simulation, VehicleDefinition vehicle, string place) {

        const double Step = 0.04;
        const double Margin = 15;
        const double Longest = 30 * 86_400;
        const double Patience = 60;

        // Seconds a leap takes at most, as the trail on the map is drawn from one to the next.
        const double Leap = 1_800;

        var parts = place.Split('+');
        var phase = vehicle.PhaseIndex(parts[0]);
        var more = parts.Length > 1 ? double.Parse(parts[1], CultureInfo.InvariantCulture) : 0;

        if (phase < 0) {

            throw new ArgumentException($"{vehicle.Id} has no phase '{parts[0]}'. It has {string.Join(", ", vehicle.Data.Phases.Select(p => p.Id))}.");

        }

        _lead = _options.Frames > 0 ? Math.Min(more, LeadIn) : 0;

        var watch = Stopwatch.StartNew();
        var until = double.PositiveInfinity;
        var last = simulation.Time + Longest;
        var told = new Dictionary<int, int>();

        while (simulation.Time < Math.Min(until, last) && watch.Elapsed.TotalSeconds < Patience && simulation.Vessels.Any(v => v.Fate == VesselFate.Flying && v.Phase is not null)) {

            var limit = Math.Min(simulation.WarpLimit - Margin, until);

            if (limit - simulation.Time > Margin && double.IsFinite(simulation.WarpLimit) && simulation.Allows(TimeWarpMode.Rails, 100, out _)) {

                simulation.Coast(Math.Min(simulation.Time + Math.Clamp((limit - simulation.Time) * 0.5, 10, Leap), limit));

            } else {

                simulation.Step(Step, simulation.Time + Step);

            }

            TakeCatch();

            foreach (var flying in simulation.Vessels) {

                if (flying.Phase is { } entered && told.GetValueOrDefault(flying.Id, -1) != flying.Guide.Phase) {

                    told[flying.Id] = flying.Guide.Phase;
                    Log.Info($"T{simulation.Time - (vehicle.Data.Start ?? 0):+0;-0} s: {entered.Id}");

                }

            }

            if (double.IsPositiveInfinity(until) && simulation.Vessels.FirstOrDefault(v => v.Guide.Phase == phase && v.Fate == VesselFate.Flying) is { } there) {

                simulation.Focus = there;
                until = simulation.Time + more - _lead;

            }

        }

        _clock.Set(simulation.Time);

        if (double.IsPositiveInfinity(until)) {

            throw new InvalidOperationException($"The flight never got to {parts[0]}.");

        }

    }

    // With nobody to ask, a stage goes for the tower's arms whenever it can.
    private void TakeCatch() {

        var simulation = _flight.Simulation;

        if (simulation.Focus is { } vessel && simulation.CanChoose(vessel) && simulation.Checks(vessel).All) {

            simulation.Choose(vessel, CatchChoice.Catch);

        }

    }

    // Taps the keys given by --press, counting seconds from the first picture.
    private void TapKeys() {

        if (double.IsNaN(_scriptSeconds)) {

            return;

        }

        _input.Release();

        while (_tapped < _options.Presses.Length && _scriptSeconds >= _options.Presses[_tapped].Seconds) {

            var press = _options.Presses[_tapped++];

            if (press.Point is { } point) {

                _input.Point(point, press.Click);

                continue;

            }

            _input.Tap(press.Key);

        }

    }

    private void LogCapture(double from, double settled, double drawn) {

        var start = _flight.Vehicle?.Data.Start ?? 0;
        var profiler = _renderer.Profiler;
        var passes = Enumerable.Range(0, Math.Min(_renderer.Passes.Count, GpuProfiler.MaxScopes)).Where(i => profiler.AverageScopeMs(i) >= 0.1).OrderByDescending(profiler.AverageScopeMs);

        Log.Info($"{_options.Frames} pictures {_options.FrameStep} s apart from T{from - start:+0.0;-0.0} s, and sheet.png with {FrameCapture.Across} to a row, in {_options.CaptureDirectory}. Loading {settled:F1} s, drawing {drawn:F1} s.");

        foreach (var vessel in _flight.Simulation.Vessels.Where(v => !v.IsDebris)) {

            Log.Info($"{vessel.Name}: {vessel.Situation}, altitude {vessel.Environment.GroundAltitude:F0} m, speed {vessel.Environment.AirSpeed:F1} m/s, thrust {vessel.Thrust / 1000:F0} kN");

        }

        Log.Info($"GPU {profiler.AverageFrameMs:F2} ms at {_renderer.Hdr.Extent.Width}x{_renderer.Hdr.Extent.Height}: {string.Join(", ", passes.Select(i => $"{_renderer.Passes[i].Name} {profiler.AverageScopeMs(i):F2}"))}");

    }

}
