using System.Text.Json;
using Brutal.Numerics;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// Ways out for a winged craft whose climb goes wrong: which are open, and taking one.
public sealed partial class FlightSimulation {

    // Seconds from the loss of an engine until something is done about it, and between two looks at what is open (EST).
    private const double Reaction = 5;
    private const double AbortLook = 1;

    // Metres a second round the Earth past which there is no more turning for a runway across the ocean (PUB).
    private const double LastAcross = 7_010;

    // Of the speed still to gain, what may go into swinging its plane (EST).
    private const double MostSwing = 0.35;

    // Kilograms that must be left over at the end of the way for it to count: with these it opens where the cards of the Hubble flights have it (EST).
    private const double AbortSpare = 5_000;

    private readonly GuideContext _ahead = new();
    private readonly List<AbortMode> _open = [];

    private int _openFor = -1;
    private double _openAt = double.NegativeInfinity;

    // The ways out open to a craft now, best first.
    public IReadOnlyList<AbortMode> AbortModes(Vessel vessel) {

        if (_openFor == vessel.Id && Time >= _openAt && Time < _openAt + AbortLook) {

            return _open;

        }

        _openFor = vessel.Id;
        _openAt = Time;
        _open.Clear();

        foreach (var mode in (ReadOnlySpan<AbortMode>)[AbortMode.Orbit, AbortMode.Across, AbortMode.Return, AbortMode.Adrift]) {

            if (Opens(vessel, mode)) {

                _open.Add(mode);

            }

        }

        return _open;

    }

    // Takes a way out if it is open; one asked for under the boosters begins once they are gone.
    public bool Abort(Vessel vessel, AbortMode mode) {

        if (!AbortModes(vessel).Contains(mode)) {

            return false;

        }

        vessel.Guide.Abort = mode;
        _openFor = -1;
        Note($"{vessel.Name} aborts: {Leg(vessel, mode)!.Name}.");

        if (vessel.Phase!.Program != "ascent") {

            Divert(vessel, mode, Time);

        }

        return true;

    }

    // Sees to it that a craft that has lost engines takes the best way that is left to it.
    private void Watch(Vessel vessel, double time) {

        if (vessel.Phase is not { Program: "ascent" or "insertion" or "abort-return" or "abort-across" } phase || vessel.Situation != VesselSituation.Flying || !Aborts(vessel)) {

            return;

        }

        ref var state = ref vessel.Guide;

        // It was asked for on the way up under the boosters.
        if (phase.Program == "insertion" && state.Abort is AbortMode.Return or AbortMode.Across or AbortMode.Adrift && state.Step == 0) {

            Divert(vessel, state.Abort, time);

            return;

        }

        var lost = 0;

        foreach (var e in vessel.Vehicle.Stages[vessel.HighestStage].Engines) {

            lost += vessel.Engines[e].Failed ? 1 : 0;

        }

        if (lost > state.Lost) {

            state.Lost = lost;
            state.LostAt = time;
            state.LostSeen = false;

        }

        if (state.LostSeen || state.Lost == 0 || time < state.LostAt + Reaction || state.Step > 0 || phase.Program == "ascent") {

            return;

        }

        state.LostSeen = true;
        _openFor = -1;

        // Good as it is, or as good as it gets.
        if (Holds(vessel) || AbortModes(vessel) is not [var best, ..]) {

            return;

        }

        Abort(vessel, best);

    }

    // Whether it gets where it is going now with the engines it has left.
    private bool Holds(Vessel vessel) => vessel.Phase is { } phase && phase.Program switch {

        "abort-return" when vessel.Guide.Part > 0 => Left(vessel, phase) > -AbortReturnProgram.Kept(_ahead),
        "abort-return" => Left(vessel, phase) > 0,
        _ => Left(vessel, phase) > AbortSpare,

    };

    private static bool Aborts(Vessel vessel) => vessel.HighestStage >= 0 && vessel.Vehicle.Stages[vessel.HighestStage].Data.Wing is not null && Leg(vessel, AbortMode.Return) is not null;

    // The phase a way out begins with.
    private static PhaseData? Leg(Vessel vessel, AbortMode mode) => vessel.Vehicle.Data.Phases.Find(p => p.Get("abort", 0) == (double)mode);

    private bool Opens(Vessel vessel, AbortMode mode) {

        if (vessel.Phase is not { } phase || vessel.Situation != VesselSituation.Flying || vessel.Fate != VesselFate.Flying || !Aborts(vessel) || Leg(vessel, mode) is not { } leg || vessel.Guide.Step > 0) {

            return false;

        }

        // Under its boosters there is only the way back.
        if (phase.Program == "ascent") {

            return mode == AbortMode.Return && vessel.Guide.Abort == AbortMode.None;

        }

        if (phase.Program is not ("insertion" or "abort-return" or "abort-across") || phase == leg) {

            return false;

        }

        return mode switch {

            AbortMode.Return => vessel.Guide.Abort == AbortMode.None && Left(vessel, leg) > 0,
            AbortMode.Across => vessel.Velocity.Length() < LastAcross && Left(vessel, leg) > AbortSpare,
            AbortMode.Orbit => phase.Program == "insertion" && Left(vessel, leg) > AbortSpare,
            _ => true,

        };

    }

    // Kilograms it would have left over at the end of a powered phase flown from here.
    private double Left(Vessel vessel, PhaseData leg) {

        var spot = leg.Program is "abort-return" or "abort-across" ? Nearest(vessel, leg) : null;

        _ahead.Set(vessel, leg, _system, HomePad(vessel), spot ?? Target(vessel), null, Time, 0);

        var drive = AbortDrive.Of(_ahead, leg.Program == "abort-return" ? AbortReturnProgram.Full(_ahead) : 1);
        var turn = leg.Get("turnRate", 3) * Math.PI / 180;

        switch (leg.Program) {

            case "abort-return" when spot is not null && AbortReturnProgram.Early(_ahead) && AbortReturnProgram.Running(_ahead) > 1:
                return double.PositiveInfinity;

            case "abort-return" when spot is not null:
                return AbortReturnProgram.Course(_ahead).Left(AbortCraft.Point(_ahead, spot, AbortCraft.Toward(_ahead, spot)), drive, turn) - AbortReturnProgram.Kept(_ahead);

            case "abort-across" when spot is not null:
                var across = AbortAcrossProgram.Way(_ahead, spot);
                var there = AbortCraft.Point(_ahead, spot, across);
                var course = AbortAcrossProgram.Course(_ahead);
                var aside = Math.Abs(double3.Dot(_ahead.Velocity, double3.Cross(across, _ahead.Up)));

                // Its plane can only be swung so far with the speed still to gain.
                return aside > MostSwing * (course.Wanted(there.Range) - there.Speed) ? double.NegativeInfinity : course.Left(there, drive, turn);

            case "insertion":
                var way = double3.Normalize(GuideMath.Horizontal(_ahead.Velocity, _ahead.Up));
                var point = AbortCraft.Point(_ahead, HomePad(vessel)!, way);

                return AbortCraft.Insertion(_ahead, point.Spin).Left(point, drive, turn);

            default:
                return double.NegativeInfinity;

        }

    }

    private void Divert(Vessel vessel, AbortMode mode, double time) {

        if (Leg(vessel, mode) is not { } leg) {

            return;

        }

        if (Nearest(vessel, leg) is { } spot) {

            vessel.Spot = _spots.IndexOf(spot);

        }

        EnterPhase(vessel, leg.Id, time);
        vessel.Guide.Abort = mode;

    }

    // Of the runways a way out may end on, the one it has to turn least for.
    private LandingSpot? Nearest(Vessel vessel, PhaseData leg) {

        if (!leg.Settings.TryGetValue("sites", out var sites) || sites.ValueKind != JsonValueKind.Array) {

            return null;

        }

        var best = (LandingSpot?)null;
        var least = double.PositiveInfinity;

        foreach (var name in sites.EnumerateArray()) {

            if (_spots.Find(s => name.ValueEquals(s.Name)) is not { } spot) {

                continue;

            }

            _ahead.Set(vessel, leg, _system, HomePad(vessel), spot, null, Time, 0);

            var way = double3.Normalize(GuideMath.Horizontal(_ahead.Velocity, _ahead.Up));
            var place = double3.Normalize(_ahead.Body.RotationAt(Time) * spot.Center);

            // Across the ocean what counts is how far aside it lies, and otherwise how far away.
            var off = leg.Program == "abort-across" ? Math.Abs(double3.Dot(double3.Cross(way, _ahead.Up), place)) : GuideMath.Angle(place, _ahead.Up);

            // The first in the list where two are as good.
            if (off < least - 1e-3) {

                (best, least) = (spot, off);

            }

        }

        return best;

    }

    // Takes a strip from whichever end is the shorter way round, once the glide to it begins.
    private void PickEnd(Vessel vessel) {

        if (Target(vessel) is not Runway strip || _spots.Find(s => s is Runway other && other.Data == strip.Data && other.Reverse != strip.Reverse) is not Runway back) {

            return;

        }

        if (Around(vessel, back) < Around(vessel, strip)) {

            vessel.Spot = _spots.IndexOf(back);

        }

    }

    // Metres of cone it would fly to line up with a strip.
    private double Around(Vessel vessel, Runway strip) {

        var place = strip.Along(_system.WorldToBodyFixed(strip.Body, vessel.CenterOfMass, Time));
        var least = double.PositiveInfinity;

        foreach (var hand in (ReadOnlySpan<double>)[-1, 1]) {

            var cone = new GlideCone(-20_000, hand, GlideCone.Radius);

            cone.Tangent(place.X, place.Z, double.NaN, out var turn, out var distance);
            least = Math.Min(least, distance + cone.Arc(Math.Max(turn, 0)));

        }

        return least;

    }

}
