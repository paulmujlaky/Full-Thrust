using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Beyond the first orbit of a flight to the Moon: the way there and back, and the ground there.
public sealed partial class FlightHud {

    private const double VoyageY = 800;
    private const double VoyageReach = 118;
    private const double EarthRadius = 14;
    private const double MoonRadius = 7;
    private const double EarthRound = 21;
    private const double MoonRound = 13;
    private const double DistantRound = 26;

    // Of an orbit, in metres: one that stays as close as this goes round, any other is on its way.
    private const double EarthNear = 1.2e8;
    private const double MoonNear = 2.0e7;

    // Metres up from which something that falls is still seen on the way.
    private const double VoyageLeast = 1_000_000;

    // Metres under which a capsule on its way back is shown as it meets the air.
    private const double EntryHeight = 150_000;

    // Radii up between which speed goes from that over the ground to that in orbit.
    private const double GroundSpeed = 0.3;
    private const double OrbitSpeed = 1.5;

    // From over the planet to behind the Moon, from the middle of the drawing; the way back is the same upside down.
    private static readonly float2[] Outbound = [new(-118, -21), new(-50, -44), new(60, -32), new(118, -13)];

    // Pixels of ground by the logarithm of what is still to go in metres, and those of height, so that the end has room.
    private const double SiteReach = 220;
    private const double SiteFar = 480_000;
    private const double SiteFine = 200;
    private const double GroundRise = 88;
    private const double GroundHigh = 16_000;
    private const double GroundFine = 20;
    private const double CraftTall = 28;

    private bool _lunar;

    // Where the phase shown lands, fixed to the body, as finding the ground there takes a while.
    private PhaseData? _placeOf;
    private double3 _landsAt;

    private static string Low(CelestialBody body) => body.IsRoot ? "Perigee" : "Perilune";

    private static string High(CelestialBody body) => body.IsRoot ? "Apogee" : "Apolune";

    // Whether it has the first orbit behind it, or is at least that far out.
    private bool Travels(Vessel vessel) {

        Plan(vessel.Vehicle);

        if (!_lunar || vessel.Phase?.Program is "hold" or "ascent" or "insertion") {

            return false;

        }

        return !_system[vessel.Environment.Body].IsRoot || vessel.Environment.Altitude > VoyageLeast || InOrbit(vessel);

    }

    private bool Entering(Vessel vessel) => vessel.Phase?.Program is "entry" or "glide-entry" || vessel.Phase?.Program == "reentry" && vessel.Environment.Altitude < EntryHeight;

    // Down to the Moon's ground, on it, or up from it.
    private static bool Alights(Vessel vessel) => vessel.Phase?.Program is "surface" or "moon-rise" || vessel.Phase?.Program == "moon-landing" && vessel.Guide.Part > 0;

    // Metres a second over the ground close by, and round the body from far off, where the ground's own turning says nothing.
    private double Speed(Vessel vessel) {

        var environment = vessel.Environment;
        var body = _system[environment.Body];
        var share = Smooth((environment.Altitude / body.Radius - GroundSpeed) / (OrbitSpeed - GroundSpeed));

        return share <= 0 ? environment.AirSpeed : (environment.AirVelocity + double3.Cross(body.AngularVelocity, vessel.CenterOfMass - _system.StateAt(body.Index, _time).Position) * share).Length();

    }

    private void DrawVoyage(Vessel vessel) {

        var earth = _system.Root;
        var moon = earth.Children[0];
        var body = _system[vessel.Environment.Body];
        var distant = Distant(vessel);
        var round = !distant && Rounds(vessel);

        _ui.Circle(Middle - VoyageReach, VoyageY, EarthRadius, UiColor.White);
        _ui.Circle(Middle + VoyageReach, VoyageY, MoonRadius, UiColor.White);

        Way(1, 1, UiColor.White.Fade(0.3));
        Way(-1, 1, UiColor.White.Fade(0.3));

        if (!body.IsRoot || !round) {

            var back = body.IsRoot && !distant && !Climbs(vessel);

            Way(1, back || distant || !body.IsRoot ? 1 : Away(vessel), UiColor.White);

            if (back) {

                Way(-1, 1 - Away(vessel), UiColor.White);

            }

        }

        if (round || distant) {

            _ui.Ring(Middle + (body.IsRoot && !distant ? -VoyageReach : VoyageReach), VoyageY, distant ? DistantRound : body.IsRoot ? EarthRound : MoonRound, 1.2, UiColor.White.Fade(0.45));

        }

        for (var i = 0; i < _session.Simulation.Vessels.Count; i++) {

            var other = _session.Simulation.Vessels[i];

            if (other != vessel && !other.IsDebris && other.Situation != VesselSituation.Docked && other.Fate != VesselFate.Lost && Travels(other)) {

                _ui.Circle(Sailing(other).X, Sailing(other).Y, 2.6, UiColor.White.Fade(0.8));

            }

        }

        var place = Sailing(vessel);

        _ui.Circle(place.X, place.Y, 6.5, UiColor.Black);
        _ui.Circle(place.X, place.Y, 5, UiColor.White);

        if (round) {

            DrawOrbit(vessel);

        } else {

            Reading(Middle - 178, 836, earth.Name, Off(vessel, earth) / 1000, "km", OrbitRoom + 1, align: UiAlign.Right);
            Reading(Middle + 178, 836, moon.Name, Off(vessel, moon) / 1000, "km", OrbitRoom + 1);

        }

        DrawNext(vessel, VoyageY + 11);

    }

    // Metres over a body's ground, whichever one it belongs to.
    private double Off(Vessel vessel, CelestialBody body) => body.Index == vessel.Environment.Body ? Math.Max(vessel.Environment.GroundAltitude, 0) : Math.Max((vessel.CenterOfMass - _system.StateAt(body.Index, _time).Position).Length() - body.Radius, 0);

    private bool Rounds(Vessel vessel) {

        var body = _system[vessel.Environment.Body];

        return vessel.Situation == VesselSituation.Held || vessel.Fate == VesselFate.Landed || _session.Simulation.Orbit(vessel) is { IsClosed: true } orbit && orbit.Apoapsis < (body.IsRoot ? EarthNear : MoonNear) && (!body.IsRoot || InOrbit(vessel));

    }

    // Going round the Moon so far out that the planet's pull counts as much.
    private static bool Distant(Vessel vessel) => vessel.Phase?.Program == "depart";

    private bool Climbs(Vessel vessel) => double3.Dot(vessel.CenterOfMass, vessel.Velocity) > 0;

    // Share of the way out to the Moon.
    private double Away(Vessel vessel) => Math.Clamp(vessel.CenterOfMass.Length() / _system.StateAt(_system.Root.Children[0].Index, _time).Position.Length(), 0, 1);

    // Where a craft is on the drawing: round what it circles as seen from the north with the Moon to the right, or along the way.
    private float2 Sailing(Vessel vessel) {

        var body = _system[vessel.Environment.Body];
        var moon = _system.Root.Children[0];
        var distant = Distant(vessel);

        if (distant || Rounds(vessel) || !body.IsRoot) {

            body = distant ? moon : body;

            var towards = double3.Normalize(_system.StateAt(moon.Index, _time).Position);
            var pole = double3.Normalize(body.AngularVelocity);
            var off = vessel.CenterOfMass - _system.StateAt(body.Index, _time).Position;
            var angle = Math.Atan2(double3.Dot(off, double3.Normalize(double3.Cross(pole, towards))), double3.Dot(off, towards));
            var down = vessel.Situation == VesselSituation.Held || vessel.Fate == VesselFate.Landed;
            var reach = distant ? DistantRound : body.IsRoot ? EarthRound : down ? MoonRadius : MoonRound;

            return new float2((float)(Middle + (body.IsRoot ? -VoyageReach : VoyageReach) + Math.Cos(angle) * reach), (float)(VoyageY - Math.Sin(angle) * reach));

        }

        return Way(Climbs(vessel) ? 1 : -1, Away(vessel));

    }

    // `side` is 1 for the way out, over the top, and -1 for the way back; `share` is always from the planet.
    private float2 Way(int side, double share) {

        var place = UiPath.Curve(Outbound[0], Outbound[1], Outbound[2], Outbound[3], (float)share);

        return new float2((float)Middle + place.X, (float)VoyageY + place.Y * side);

    }

    // The way back is drawn from the Moon's end.
    private void Way(int side, double share, UiColor color) {

        for (var i = 0; i <= RouteSteps; i++) {

            _leg[i] = Way(side, side > 0 ? share * i / RouteSteps : 1 - share * i / RouteSteps);

        }

        _ui.Polyline(_leg, 1.4, color);

    }

    // What the plan does next and how long that still is.
    private void DrawNext(Vessel vessel, double y) => DrawNext(vessel, y, Middle, UiAlign.Middle);

    private void DrawNext(Vessel vessel, double y, double x, UiAlign align) {

        // A flyby without a push has only its closest point to look out for.
        var time = vessel.Phase?.Program == "flyby" ? vessel.Guide.Arrive : vessel.Guide.EventTime;

        if (!vessel.Guide.Engaged || vessel.Fate != VesselFate.Flying || time <= _time || !double.IsFinite(time) || NextName(vessel) is not { } name) {

            return;

        }

        Span<char> text = stackalloc char[24];

        _ui.Text(x, y - 19, 14, name, UiColor.White.Fade(0.75), align);
        _ui.Text(x, y, 17, Clock(text, time - _time), UiColor.White, align);

    }

    private string? NextName(Vessel vessel) {

        var phase = vessel.Phase!;

        return phase.Program switch {

            "to-moon" or "correction" or "capture" or "lower" or "home" or "home-correction" or "transfer" or "high-orbit" or "free-return" or "to-flyby" or "flyby-correction" or "flyby-out" or "distant" or "depart" or "flyby-home" => vessel.UnderPower ? "Engine cutoff" : phase.Name,
            "moon-landing" or "reentry" or "rendezvous" or "flyby" => phase.Name,
            "abort-return" when vessel.Guide.Part == 0 => "Turn around",
            "abort-return" or "abort-across" => "Engine cutoff",
            "coast" or "attend" or "surface" => _session.Simulation.NextStepName(vessel) ?? Following(vessel, phase),
            _ => null,

        };

    }

    private static string? Following(Vessel vessel, PhaseData phase) => vessel.Vehicle.PhaseIndex(phase.Next) is >= 0 and var next ? vessel.Vehicle.Data.Phases[next].Name : null;

    // From its side: the ground, the craft over it, and the place it makes for.
    private void DrawGround(Vessel vessel) {

        var body = _system[vessel.Environment.Body];
        var guide = vessel.Guide;
        var up = double3.Normalize(vessel.CenterOfMass - _system.StateAt(body.Index, _time).Position);
        var held = vessel.Situation == VesselSituation.Held;
        var ahead = guide.PlaneNormal == double3.Zero ? double3.Zero : double3.NormalizeOrZero(double3.Cross(guide.PlaneNormal, up));
        var speed = vessel.Environment.AirVelocity;
        var climb = held ? 0 : double3.Dot(speed, up);
        var level = held ? 0 : GuideMath.Horizontal(speed, up).Length();
        var height = held ? 0 : Math.Max(vessel.Environment.GroundAltitude - vessel.Mass.CenterOfMass.Y + vessel.Sole, 0);
        var x = Middle;
        var rise = GroundRise * Math.Log(1 + height / GroundFine) / Math.Log(1 + GroundHigh / GroundFine);

        _ui.Line(Middle - 150, SideGround, Middle + 150, SideGround, 1.4, UiColor.White.Fade(0.55));

        if (vessel.Phase is { Program: "moon-landing" } phase) {

            if (_placeOf != phase) {

                (_placeOf, _landsAt) = (phase, MoonLandingProgram.Place(body, phase));

            }

            var off = body.RotationAt(_time) * _landsAt + _system.StateAt(body.Index, _time).Position - vessel.CenterOfMass;
            var left = double3.Dot(off, ahead);
            var site = Middle + 90;

            x = site - Math.Sign(left) * Math.Min(SiteReach * Math.Log(1 + Math.Abs(left) / SiteFine) / Math.Log(1 + SiteFar / SiteFine), left > 0 ? SiteReach : 50);

            if (Math.Abs(site - x) > 10) {

                var from = new float2((float)x, (float)(SideGround - rise - CraftTall / 2));
                var to = new float2((float)site, (float)SideGround);

                for (var i = 0; i <= RouteSteps; i++) {

                    _leg[i] = UiPath.Curve(from, from + new float2((to.X - from.X) * 0.45f, 0), to - new float2((to.X - from.X) * 0.1f, (to.Y - from.Y) * 0.6f), to, i / (float)RouteSteps);

                }

                _ui.Polyline(_leg, 1.6, UiColor.White.Fade(0.95), dash: 3, gap: 5);

            }

            _ui.Fill(Pointer, UiPlace.At(site, SideGround + 3), UiColor.Accent);

        }

        var nose = vessel.Rotation * double3.UnitY;
        var lean = held || ahead == double3.Zero ? 0 : Math.Atan2(double3.Dot(nose, ahead), double3.Dot(nose, up)) * 180 / Math.PI;
        var foot = vessel.Sole;
        var tall = vessel.Reach + vessel.Vehicle.Stages[vessel.LowestStage].Base - foot;
        var place = UiPlace.At(x, SideGround - rise - CraftTall / 2, CraftTall / tall, lean);

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s]) {

                var spot = place.Then(0, foot + tall / 2 - vessel.Vehicle.Stages[s].Base);
                var art = _art.For(vessel.Vehicle)[s];

                _ui.Fill(art.Front, spot, UiColor.White);
                _ui.Stroke(art.Front, spot, 0.9, UiColor.White);

            }

        }

        if (held) {

            DrawNext(vessel, 836, Middle + 178, UiAlign.Left);

            return;

        }

        Measured(Middle - 178, 836, "Horizontal", level, "m/s", true, UiAlign.Right);
        Measured(Middle + 178, 836, "Vertical", climb, "m/s", true, UiAlign.Left);

    }

}
