using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// At the top of the display: the mission's clock, what comes next with the time left until then, and what follows.
public sealed partial class FlightHud {

    private const int MostAhead = 3;
    private const double AheadPitch = 190;
    private const double AheadTop = 20;

    private readonly List<string> _next = [];

    private void DrawAhead(Vessel vessel) {

        const double Line = AheadTop + 50;

        var down = _ui.Down;
        var time = Foresee(vessel);

        Span<char> text = stackalloc char[24];

        _ui.Down = 0;

        var clock = Clock(text, SinceLiftoff(vessel));

        _ui.Text(Middle, AheadTop + 27, 20, clock, UiColor.White, UiAlign.Middle);
        DrawRate(Middle + ClockReach + 14, AheadTop + 27);

        double At(int i) => Middle + (i - (_next.Count - 1) / 2.0) * AheadPitch;

        for (var i = 0; i < _next.Count; i++) {

            if (i > 0) {

                _ui.Line(At(i - 1) + 10, Line, At(i) - 10, Line, 1.4, UiColor.White.Fade(0.35));

            }

            if (i == 0) {

                _ui.Circle(At(i), Line, 5, UiColor.Accent);

            } else {

                _ui.Ring(At(i), Line, 4.5, 1.4, UiColor.White.Fade(0.6));

            }

            _ui.Text(At(i), Line + 24, 14, Named(_next[i]), UiColor.White.Fade(i == 0 ? 1 : 0.62), UiAlign.Middle);

        }

        if (_next.Count > 0 && time > _time && double.IsFinite(time)) {

            _ui.Text(At(0), Line + 46, 17, Clock(text, time - _time), UiColor.White, UiAlign.Middle);

        }

        _ui.Down = down;

    }

    // Fills in what is still to come, and returns when the first of it is due as far as anyone knows.
    private double Foresee(Vessel vessel) {

        _next.Clear();

        if (vessel.Fate != VesselFate.Flying || vessel.Spent || vessel.Phase is not { } phase) {

            return double.NaN;

        }

        var guide = vessel.Guide;
        var time = double.NaN;

        if (Underway(vessel, phase) is { } name) {

            Add(name);

            // Meeting another craft goes by distance rather than by the clock.
            time = phase.Program switch {

                "dock" or "chase" or "match" or "approach" => double.NaN,
                "flyby" => guide.Arrive,
                "parachute" => guide.ImpactTime,
                _ => guide.EventTime,

            };

        } else if (guide.Step < phase.Steps.Count) {

            time = Due(vessel, phase, phase.Steps[guide.Step]);

        } else if (phase.Program is "coast" or "attend" or "orbit" or "runway-orbit") {

            time = guide.EventTime;

        }

        for (var i = guide.Step; i < phase.Steps.Count; i++) {

            Add(phase.Steps[i].Name);

        }

        for (var n = vessel.Vehicle.PhaseIndex(phase.Next); n >= 0 && _next.Count < MostAhead; n = vessel.Vehicle.PhaseIndex(phase.Next)) {

            phase = vessel.Vehicle.Data.Phases[n];
            Add(phase);

        }

        return time;

    }

    // Several of a kind in a row count as one.
    private void Add(string name) {

        if (_next.Count < MostAhead && (_next.Count == 0 || _next[^1] != name)) {

            _next.Add(name);

        }

    }

    private void Add(PhaseData phase) {

        // Those that only wait say nothing of their own.
        var waits = phase.Program is "coast" or "attend" or "orbit" or "runway-orbit" or "await" or "station" or "leave" or "descent" or "parachute";

        if (phase.Program == "reentry" || phase.Steps.Count == 0 && !waits) {

            Add(phase.Name);

        }

        foreach (var step in phase.Steps) {

            Add(step.Name);

        }

        if (phase.Program is "landing" or "glide-landing" or "moon-landing") {

            Add("Touchdown");

        } else if (phase.Program == "parachute" && phase.Steps.Count == 0) {

            Add("Landing");

        }

    }

    // What the phase it is in leads to before any of its steps, or null if that is the next phase.
    private string? Underway(Vessel vessel, PhaseData phase) => phase.Program switch {

        "to-moon" or "correction" or "capture" or "lower" or "home" or "home-correction" or "transfer" or "high-orbit" or "free-return" or "to-flyby" or "flyby-correction" or "flyby-out" or "distant" or "depart" or "flyby-home" or "deorbit" or "runway-deorbit" or "boostback" or "brake" => vessel.UnderPower ? "Engine cutoff" : phase.Name,
        "rendezvous" or "flyby" or "dock" or "chase" or "match" or "approach" => phase.Name,
        "moon-landing" => vessel.Guide.Part > 0 ? "Touchdown" : phase.Name,
        "landing" => vessel.Guide.Choice == CatchChoice.Catch && !vessel.Guide.Aborted && _session.Simulation.Target(vessel) is LaunchPad ? "Catch" : "Touchdown",
        "glide-landing" => "Touchdown",
        "parachute" when phase.Steps.Count == 0 => "Landing",
        "reentry" when !Entering(vessel) => phase.Name,
        "entry" or "glide-entry" when vessel.Guide.EventTime > _time => phase.Name,
        "abort-return" when vessel.Guide.Part == 0 => "Turn around",
        _ => null,

    };

    private double Due(Vessel vessel, PhaseData phase, SequenceStepData step) {

        var guide = vessel.Guide;

        if (phase.Program == "hold" && !guide.Engaged) {

            return double.NaN;

        }

        if (step.When is { } when) {

            return when is { Of: "propellant", Stage: { } id } ? Drained(vessel, vessel.Vehicle.StageIndex(id), when.Value) : double.NaN;

        }

        return Math.Max(guide.EventTime, guide.StepTime + step.After);

    }

    // When a stage is down to so much propellant at the rate it burns now.
    private double Drained(Vessel vessel, int stage, double left) {

        if (stage < 0 || !vessel.Stages[stage]) {

            return double.NaN;

        }

        var flow = 0.0;

        foreach (var e in vessel.Vehicle.Stages[stage].Engines) {

            flow += vessel.Vehicle.Engines[e].Engine.MassFlow * vessel.Engines[e].Level;

        }

        return flow > 0 ? _time + (vessel.Propellant(stage) - left) / flow : double.NaN;

    }

}
