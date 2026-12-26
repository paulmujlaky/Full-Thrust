using Brutal.Numerics;
using FullThrust.Core.Audio;
using FullThrust.Core.Flight;
using FullThrust.Game.Flight;
using FullThrust.Game.Platform;

namespace FullThrust.Game.Audio;

// Tells the score what is going on, and keeps the music out of the engines' way.
public sealed partial class AudioSystem {

    // Seconds the music takes to get louder or quieter with the moment and the engines.
    private const double LevelEase = 2;

    // What is left of it and of its treble while the game is paused.
    private const double PausedVolume = 0.6;
    private const double PausedTreble = 0.12;

    // Seconds something else has to go on for before the music takes it for a new moment.
    private const double Patience = 1.2;

    // Seconds before a stage is dropped, and before a landing, at which the music for it may begin.
    private const double StagingLead = 50;
    private const double LandingLead = 60;

    // Metres up and metres a second down from which a fall without guidance leads to a landing.
    private const double FallHeight = 50_000;
    private const double FallSpeed = 25;

    // Metres up below which a landing does not turn into anything else.
    private const double NearGround = 15_000;

    // Watts a square metre from which it is an entry.
    private const double EntryFlux = 3e4;

    private static readonly string HeardPath = Path.Combine(GameSettings.Folder, "music.json");

    private string _moment = "";
    private string _next = "";
    private double _held;
    private double _musicLevel;

    private void UpdateMusic(double seconds, bool paused) {

        var settings = _session.Settings;
        var (moment, until) = Now();

        _held = moment == _next ? _held + seconds : 0;
        _next = moment;

        if (_moment.Length == 0 || _held > Patience || moment is "lost" or "down") {

            _moment = moment;

        }

        // Real seconds: what comes comes sooner in warp.
        var pace = moment == _moment ? 1 / Math.Max(_warp.Rate, 1) : double.NaN;

        if (_score.Update(_moment, until * pace, Ends(_moment) * pace, seconds) is { } cue) {

            _player.Take(cue);
            Remember();

        }

        _musicLevel += (_score.Level(_session.InHangar ? 0 : _mixer.Ear.Strain) - _musicLevel) * (1 - Math.Exp(-seconds / LevelEase));

        _player.Volume = settings.Volume * settings.MusicVolume * Acoustics.Ratio(_musicLevel) * (paused && !_session.InHangar ? PausedVolume : 1);
        _player.Treble = paused && !_session.InHangar ? PausedTreble : 1;
        _player.Update(seconds);

    }

    // A scripted run leaves the player's file alone.
    private void Remember() {

        if (!_session.Settings.Scripted) {

            _heard.SaveFile(HeardPath);

        }

    }

    // What kind of moment it is, and the seconds to what it leads up to.
    private (string Moment, double Until) Now() {

        if (_session.InHangar) {

            return (_session.Page == HangarPage.Home ? "menu" : "planning", double.NaN);

        }

        if (_session.Screen == GameScreen.Loading) {

            return (_moment, double.NaN);

        }

        // One that was done with its flight is no loss.
        if (_session.Screen == GameScreen.Lost || _session.Flight.Lost is { Spent: false }) {

            return ("lost", double.NaN);

        }

        if (_session.Simulation.Focus is not { } vessel || _session.Flight.Lost is not null) {

            return ("space", double.NaN);

        }

        if (vessel.Fate != VesselFate.Flying) {

            return ("down", double.NaN);

        }

        if (vessel.Situation == VesselSituation.Held && !vessel.Flown) {

            var liftoff = Liftoff(vessel);

            return (double.IsNaN(liftoff) ? "pad" : "countdown", liftoff);

        }

        return Flying(vessel);

    }

    private (string, double) Flying(Vessel vessel) {

        var program = vessel.Phase?.Program;

        if (Staging(vessel, program) is < StagingLead and var staging) {

            return ("staging", staging);

        }

        // It stays with the climb until there is no more of it.
        if (program is "ascent" or "insertion") {

            return ("ascent", double.NaN);

        }

        if (program == "landing") {

            return ("touchdown", double.NaN);

        }

        if (Landing(vessel, program) is < LandingLead and var landing) {

            return ("landing", landing);

        }

        // A landing under way stays one while nobody knows when it ends.
        if (_moment is "landing" or "touchdown" && vessel.Environment.GroundAltitude < NearGround) {

            return (_moment, double.NaN);

        }

        if (vessel.HeatFlux > EntryFlux || program == "entry" && vessel.Environment.DynamicPressure > 1) {

            return ("entry", double.NaN);

        }

        if (program is "boostback" or "descent" or "landing" or "brake" or "parachute") {

            return ("return", double.NaN);

        }

        if (vessel.UnderPower) {

            return ("burn", double.NaN);

        }

        return ("space", double.NaN);

    }

    // Seconds until a moment is over, where the guidance knows that ahead: the engines stop or light, or it is down.
    private double Ends(string moment) {

        if (_session.InHangar || _session.Simulation.Focus is not { } vessel || vessel.Guide.EventTime <= _time) {

            return double.NaN;

        }

        // The climb goes on past its first stage.
        var known = moment is "space" or "burn" or "touchdown" || moment == "ascent" && vessel.Phase?.Program == "insertion";

        return known ? vessel.Guide.EventTime - _time : double.NaN;

    }

    // Seconds until the clamps let go, once the count is on.
    private double Liftoff(Vessel vessel) {

        foreach (var (time, action) in vessel.Pending) {

            if (action.Do == "release") {

                return time - _time;

            }

        }

        if (vessel.Phase is not { } phase || vessel.Guide.Step == 0 || !vessel.Guide.Engaged) {

            return double.NaN;

        }

        var due = vessel.Guide.StepTime;

        for (var s = vessel.Guide.Step; s < phase.Steps.Count; s++) {

            due += phase.Steps[s].After;

            foreach (var action in phase.Steps[s].Actions) {

                if (action.Do == "release") {

                    return Math.Max(due + action.Delay - _time, 0.1);

                }

            }

        }

        return double.NaN;

    }

    // Seconds until the next stage lights, or until the last one is dropped if nothing lights.
    private double Staging(Vessel vessel, string? program) {

        foreach (var (time, action) in vessel.Pending) {

            if (action.Do == "ignite") {

                return time - _time;

            }

        }

        if (program != "ascent" || vessel.Phase is not { } phase || vessel.Guide.EventTime <= _time) {

            return double.PositiveInfinity;

        }

        foreach (var name in (ReadOnlySpan<string>)["ignite", "separate"]) {

            foreach (var action in phase.Steps.SelectMany(s => s.Actions)) {

                if (action.Do == name) {

                    return vessel.Guide.EventTime - _time + action.Delay;

                }

            }

        }

        return double.PositiveInfinity;

    }

    // Seconds until it lights its engines to land, or until it is down if it has none to light.
    private double Landing(Vessel vessel, string? program) {

        var guide = vessel.Guide;

        if (program == "entry" && guide.EventTime > _time) {

            return guide.EventTime - _time;

        }

        if (program == "descent") {

            return guide.BurnTime > _time ? guide.BurnTime - _time : double.PositiveInfinity;

        }

        if (program is not (null or "parachute")) {

            return double.PositiveInfinity;

        }

        if (guide.HasImpact && guide.ImpactTime > _time) {

            return guide.ImpactTime - _time;

        }

        var environment = vessel.Environment;
        var up = double3.Normalize(vessel.CenterOfMass - _bodies.StateAt(environment.Body, _time).Position);
        var sink = -double3.Dot(environment.AirVelocity, up);

        return environment.GroundAltitude < FallHeight && sink > FallSpeed ? environment.GroundAltitude / sink : double.PositiveInfinity;

    }

}
