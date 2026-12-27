using System.Globalization;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The middle of the display: the route, the orbit, where a stage will come down, the tower's arms, or how the ship meets the air.
public sealed partial class FlightHud {

    // Pixels to a metre near the tower, and pixels nothing is drawn further out than.
    private const double SideScale = 0.52;
    private const double StageScale = 0.72;
    private const double StageLeast = 30;
    private const double SideReach = 105;
    private const double SideGround = 838;

    private static readonly UiPath Pointer = new("M0 0L6 8.5L-6 8.5Z");

    // A canopy a metre across over where its lines are tied, and a capsule a metre wide standing on the ground.
    private static readonly UiPath Canopy = new("M-0.5 0C-0.5 -0.62 0.5 -0.62 0.5 0C0.38 -0.07 0.28 -0.07 0.17 0C0.06 -0.07 -0.06 -0.07 -0.17 0C-0.28 -0.07 -0.38 -0.07 -0.5 0Z");
    private static readonly UiPath Pod = new("M-0.5 0C-0.48 -0.45 -0.3 -0.8 0 -0.82C0.3 -0.8 0.48 -0.45 0.5 0Z");

    // A drone ship on the water.
    private static readonly UiPath Hull = new("M-20 -4L20 -4L16 1L-16 1Z");

    // Metres up to which heights are to scale too, and the pixels left for all above.
    private const double SideTrue = 120;
    private const double SideRoom = 40;

    // Digits there are of an orbit's heights.
    private const int OrbitRoom = 6;

    // The arms from above, between the keys over them and the clock under them even when they are wide open.
    private const double ArmY = 782;
    private const double ArmScale = 3;
    private const double ArmReach = 13.5;

    // Pixels to a metre of a pad or a deck seen from above, and the ring to come down in.
    private const double DeckScale = 0.92;
    private const double DeckRing = 13;
    private const double DeckReach = 48;

    // Metres off the middle of the arms and over them within which they are shown.
    private const double ArmSight = 60;
    private const double ArmHeight = 100;

    // Where the stage is shown coming down, eased towards where it is worked out to.
    private const double FallEase = 0.5;

    private int _fallVessel = -1;
    private double _fallTime;
    private double3 _fall;

    private void DrawSlot(Vessel vessel) {

        var spot = _session.Simulation.Target(vessel);
        var guide = vessel.Guide;
        var program = vessel.Phase?.Program;
        var over = vessel.Fate is VesselFate.Caught or VesselFate.Landed;
        var close = program == "landing" && !guide.Aborted && guide.Choice == CatchChoice.Catch && (over || guide.HasOffset && guide.Offset.Y < ArmHeight && Math.Abs(guide.Offset.X) + Math.Abs(guide.Offset.Z) < ArmSight);

        DrawAbortName(vessel);

        if (_arm is { } arm) {

            DrawArm(arm);

        } else if (Aborting(vessel)) {

            DrawAbort(vessel);

        } else if (_sight is { } sight) {

            DrawDock(vessel, sight);

        } else if (Glides(vessel) && spot is Runway strip) {

            DrawGlide(vessel, strip);

        } else if (Alights(vessel)) {

            DrawGround(vessel);

        } else if (!Entering(vessel) && Travels(vessel)) {

            DrawVoyage(vessel);

        } else if (vessel.Fate != VesselFate.Flying && !over) {

            DrawRoute(vessel);

        } else if (close && spot is LaunchPad { Data.Catch: not null } pad && _art.Pad(pad.Data.Outline) is { } arms) {

            DrawArms(vessel, pad, arms);

        } else if (close && spot is LandingDeck { Kind: not DeckKind.Water } deck) {

            DrawDeck(vessel, deck);

        } else if (program is "descent" or "brake" or "landing" && spot is not null) {

            DrawFall(vessel, spot);

        } else if (Entering(vessel)) {

            DrawEntry(vessel);

        } else if (program == "parachute" && (over || Array.Exists(vessel.Canopies, c => c.Phase != CanopyPhase.Packed))) {

            DrawCanopies(vessel);

        } else {

            DrawRoute(vessel);

            if (program is "insertion" or "orbit" or "deorbit" or "coast" or "transfer" || vessel.Spent && InOrbit(vessel)) {

                DrawOrbit(vessel);

            } else if (!_legs[Round] && program is "ascent" or "parachute" && vessel.Situation == VesselSituation.Flying) {

                Reading(Middle + 120, 836, "Apogee", (_session.Simulation.Orbit(vessel).Apoapsis - _system[vessel.Environment.Body].Radius) / 1000, "km", OrbitRoom);

            }

        }

    }

    private void DrawOrbit(Vessel vessel) {

        var orbit = _session.Simulation.Orbit(vessel);
        var body = _system[vessel.Environment.Body];
        var radius = body.Radius;

        if (orbit.Periapsis > radius) {

            Reading(Middle - 178, 836, Low(body), (orbit.Periapsis - radius) / 1000, "km", OrbitRoom, align: UiAlign.Right);

        }

        Reading(Middle + 178, 836, High(body), (orbit.Apoapsis - radius) / 1000, "km", OrbitRoom);

    }

    // What it hangs under as far as each has opened, and how long it still falls.
    private void DrawCanopies(Vessel vessel) {

        const double LoadWide = 32;
        const double Widest = 34;
        const double Reach = 72;

        var foot = SideGround - 4;
        var count = 0;
        var place = 0;
        var widest = 1.0;

        for (var p = 0; p < vessel.Canopies.Length; p++) {

            widest = vessel.Vehicle.Parts[p].Data.Parachute is { } data ? Math.Max(widest, data.Width) : widest;
            count += vessel.Canopies[p].Phase == CanopyPhase.Out ? 1 : 0;

        }

        for (var p = 0; p < vessel.Canopies.Length; p++) {

            if (vessel.Canopies[p].Phase != CanopyPhase.Out) {

                continue;

            }

            var data = vessel.Vehicle.Parts[p].Data.Parachute!;
            var share = Math.Sqrt(data.Width / widest);
            var width = Math.Max(Widest * share * vessel.Canopies[p].Spread, 3);
            var turn = (place++ - (count - 1) / 2.0) * 0.44;
            var length = Reach * share * Parachutes.Drawn(vessel, p);
            var top = foot - LoadWide * 0.8;
            var (x, y) = (Middle + Math.Sin(turn) * length, top - Math.Cos(turn) * length);
            var across = new float2((float)Math.Cos(turn), (float)Math.Sin(turn)) * (float)(width / 2);

            _ui.Line(x - across.X, y - across.Y, Middle, top, 1, UiColor.White.Fade(0.6));
            _ui.Line(x + across.X, y + across.Y, Middle, top, 1, UiColor.White.Fade(0.6));
            _ui.Line(x, y, Middle, top, 1, UiColor.White.Fade(0.6));
            _ui.Fill(Canopy, UiPlace.At(x, y, width, turn * 180 / Math.PI), UiColor.White);

        }

        DrawLoad(vessel, foot, LoadWide);

        if (vessel.Fate == VesselFate.Landed) {

            _ui.Line(Middle - 90, foot + 1, Middle + 90, foot + 1, 1.4, UiColor.White.Fade(0.55));
            return;

        }

        // The plan throws the next ones out first, until then this would be when it hits.
        if (vessel.Phase is { } phase && vessel.Vehicle.PhaseIndex(phase.Next) < 0 && vessel.Guide.HasImpact) {

            Span<char> text = stackalloc char[24];

            _ui.Text(Middle + 76, SideGround - 24, 14, "Lands in", UiColor.White.Fade(0.6));
            _ui.Text(Middle + 76, SideGround - 5, 17, Clock(text, Math.Max(vessel.Guide.ImpactTime - _time, 0)), UiColor.White);

        }

    }

    // What hangs there: a capsule, or a long stage as it is, with the end up that its lines hold.
    private void DrawLoad(Vessel vessel, double foot, double wide) {

        const double Tall = 26;

        var stage = Math.Max(vessel.LowestStage, 0);
        var length = vessel.Vehicle.Stages[stage].Data.Length;

        if (length < vessel.Vehicle.Stages[stage].Radius * 5) {

            _ui.Fill(Pod, UiPlace.At(Middle, foot, wide), UiColor.White);
            return;

        }

        var place = UiPlace.At(Middle, foot, Tall / length);
        var shape = _art.For(vessel.Vehicle)[stage].Front;

        _ui.Fill(shape, place, UiColor.White);
        _ui.Stroke(shape, place, 1.6, UiColor.White);

    }

    // From its side: where it is to land to scale, the stage, and the fall from it to where it would hit.
    private void DrawFall(Vessel vessel, LandingSpot pad) {

        var art = pad is LaunchPad { Data: var mount } ? _art.Pad(mount.Outline) : null;
        var water = pad is LandingDeck { Kind: DeckKind.Water };
        var guide = vessel.Guide;
        var place = pad.ToPad(_system.WorldToBodyFixed(pad.Body, vessel.CenterOfMass, _time));
        var toPad = doubleQuat.Conjugate(doubleQuat.Normalize(_system[pad.Body].RotationAt(_time) * pad.Frame));
        var flow = toPad * vessel.Environment.AirVelocity;
        var middle = Middle + 18;
        var away = !guide.Aborted && (guide.Away || guide.Choice == CatchChoice.Divert);
        var hit = guide.HasImpact ? pad.ToPad(guide.Impact) : new double3(place.X, 0, place.Z);

        // Under power it is where braking against the present course leads, which gravity bends upright on the way.
        if (vessel.Phase?.Program == "landing") {

            var height = Math.Max(place.Y - 60, 0);
            var down = Math.Max(-flow.Y, 5);

            hit = place + flow * (height / down * down * down / (down * down + vessel.Environment.Gravity.Length() * height));

        } else if (!away) {

            // The guidance falls short on purpose, for the burn to make up; that is no miss.
            hit.X -= vessel.Phase?.Get("standoff", 0) ?? 0;

        }

        var passed = _time - _fallTime;

        _fall = _fallVessel == vessel.Id && passed is >= 0 and < 1 ? _fall + (hit - _fall) * (1 - Math.Exp(-passed / FallEase)) : hit;
        _fallVessel = vessel.Id;
        _fallTime = _time;
        hit = _fall;

        // The sea lies east; the drawing follows the stage out there.
        var aim = away ? pad.Divert : double3.Zero;

        _ui.Line(middle - 170, SideGround, middle + 130, SideGround, 1.4, UiColor.White.Fade(0.55));

        if (!away && art is not null) {

            var side = UiPlace.At(middle, SideGround, SideScale);

            _ui.Stroke(art.Tower, side, 1.4, UiColor.White);
            _ui.Stroke(art.Bracing, side, 1, UiColor.White.Fade(0.75));
            _ui.Fill(art.Arms, side, UiColor.White);
            _ui.Fill(art.Mount, side, UiColor.White);

        } else if (!away && pad is LandingDeck { Kind: DeckKind.Pad } ground) {

            _ui.Rect(middle - ground.Radius * SideScale, SideGround - 2, ground.Radius * 2 * SideScale, 4, UiColor.White);

        } else if (!away && pad is LandingDeck { Kind: DeckKind.Ship }) {

            _ui.Fill(Hull, UiPlace.At(middle, SideGround, 1), UiColor.White);

        }

        var x = middle + Squeeze((hit.X - aim.X) * SideScale, SideReach);
        var from = new float2((float)(middle + Squeeze((place.X - aim.X) * SideScale, SideReach * 1.35)), (float)(SideGround - Math.Clamp(place.Y, 0, SideTrue) * SideScale - Squeeze(Math.Max(place.Y - SideTrue, 0) * SideScale * 0.6, SideRoom)));
        var off = Math.Sqrt((hit.X - aim.X) * (hit.X - aim.X) + (hit.Z - aim.Z) * (hit.Z - aim.Z));

        if (Math.Abs(x - from.X) + Math.Abs(SideGround - from.Y) > 14) {

            // Leaves the way it is moving and arrives where it is falling to.
            var speed = Math.Max(flow.Length(), 1);
            var pull = 0.45f * (new float2((float)x, (float)SideGround) - from).Length();
            var leave = from + new float2((float)(flow.X / speed), (float)(-flow.Y / speed)) * pull;

            for (var i = 0; i <= RouteSteps; i++) {

                _leg[i] = UiPath.Curve(from, leave, new float2((float)x, (float)SideGround - pull * 0.6f), new float2((float)x, (float)SideGround), i / (float)RouteSteps);

            }

            _ui.Polyline(_leg, 1.6, UiColor.White.Fade(0.95), dash: 3, gap: 5);

        }

        // From below, so it never hides the mount.
        _ui.Fill(Pointer, UiPlace.At(x, SideGround + 3), UiColor.Accent);

        var nose = toPad * (vessel.Rotation * double3.UnitY);
        var belly = toPad * (vessel.Rotation * double3.UnitX);
        var lean = Math.Atan2(nose.X, nose.Y) * 180 / Math.PI;
        var stage = _art.For(vessel.Vehicle)[vessel.LowestStage];
        var half = vessel.Vehicle.Stages[vessel.LowestStage].Data.Length * 0.5;
        var spot = UiPlace.At(from.X, from.Y, Math.Max(StageScale, StageLeast / (half * 2)), lean, mirrored: belly.X * nose.Y - belly.Y * nose.X < 0).Then(0, half);

        // A line round it keeps fins and flaps from thinning away to nothing.
        _ui.Fill(stage.Side ?? stage.Front, spot, UiColor.White);
        _ui.Stroke(stage.Side ?? stage.Front, spot, 0.9, UiColor.White);

        if (stage.SideParts is { } parts) {

            _ui.Stroke(parts, spot, 1, UiColor.Black);

        }

        if (guide.Aborted) {

            _ui.Text(middle + 144, SideGround + 5, 17, "Aborted", UiColor.White);

        } else if (away) {

            _ui.Text(middle + 144, SideGround + 5, 17, pad is LandingDeck ? "Diverted" : "Offshore", UiColor.White);

        } else if (!water) {

            // Short or long along the line to the pad; the open sea is as good anywhere.
            var along = hit.X * (hit.X - place.X) + hit.Z * (hit.Z - place.Z);
            var far = off >= 10_000;

            Reading(middle + 144, SideGround + 5, off < 15 ? "Off by" : along < 0 ? "Short by" : "Long by", far ? off / 1000 : off, far ? "km" : "m", 5);

        }

    }

    // Close by it is to scale; further out it bends towards a limit.
    private static double Squeeze(double pixels, double limit) => Math.Sign(pixels) * limit * (1 - Math.Exp(-Math.Abs(pixels) / limit));

    // From above, north up: the arms as they stand and a dot for the vessel.
    private void DrawArms(Vessel vessel, LaunchPad pad, PadArt art) {

        var tower = pad.Data.Catch!;
        var offset = vessel.Fate == VesselFate.Caught ? vessel.HangOffset : vessel.Guide.Offset;
        var off = Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z);
        var turn = art.CloseDeg * LaunchPad.Ease(pad.Value(tower.Close));
        var place = UiPlace.At(Middle + 18, ArmY, ArmScale);
        var fair = off < FlightSimulation.CatchRadius;
        var shown = off > ArmReach ? ArmReach / off : 1;
        var dot = place.Apply(new float2((float)(offset.X * shown), (float)(offset.Z * shown)));

        _ui.Fill(art.Arm, place.Then(art.HingeX, art.HingeY, -turn), UiColor.White);
        _ui.Fill(art.Arm, place.Then(art.HingeX, art.HingeY, -turn, flipped: true), UiColor.White);
        _ui.Line(place.Apply(new float2((float)art.Back, 0)).X, ArmY, place.Apply(new float2((float)art.HingeX, 0)).X, ArmY, 7, UiColor.White);
        _ui.Line(place.Apply(new float2((float)art.Back, 0)).X, ArmY - 18, place.Apply(new float2((float)art.Back, 0)).X, ArmY + 18, 5, UiColor.White);

        _ui.Ring(place.Origin.X, place.Origin.Y, FlightSimulation.CatchRadius * ArmScale + 6, 1.8, UiColor.Accent.Fade(fair ? 1 : 0.6));

        // Where it will be a second from now.
        if (vessel.Fate == VesselFate.Flying) {

            var toPad = doubleQuat.Conjugate(doubleQuat.Normalize(_system[pad.Body].RotationAt(_time) * pad.Frame));
            var drift = toPad * vessel.Environment.AirVelocity * ArmScale;

            _ui.Line(dot.X, dot.Y, dot.X + Math.Clamp(drift.X, -40, 40), dot.Y + Math.Clamp(drift.Z, -40, 40), 1.6, UiColor.White.Fade(0.8));

        }

        _ui.Circle(dot.X, dot.Y, 7.5, UiColor.Black);
        _ui.Circle(dot.X, dot.Y, 6, UiColor.White);

        Reading(Middle + 76, ArmY + 10, "Off by", off, "m", 2);

    }

    // From above: the pad or the deck, and a dot for the stage.
    private void DrawDeck(Vessel vessel, LandingDeck deck) {

        const double Y = 800;

        var offset = vessel.Guide.Offset;
        var off = Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z);
        var x = Middle + 18;
        var shown = Math.Min(DeckReach / Math.Max(off * DeckScale, 1e-3), 1) * DeckScale;
        var (dotX, dotY) = (x + offset.X * shown, Y + offset.Z * shown);

        if (deck.Kind == DeckKind.Ship) {

            _ui.Frame(x - deck.ShipDeck.HalfWidth * DeckScale, Y - deck.ShipDeck.HalfLength * DeckScale, deck.ShipDeck.HalfWidth * 2 * DeckScale, deck.ShipDeck.HalfLength * 2 * DeckScale, 2, 1.6, UiColor.White);

        } else {

            _ui.Ring(x, Y, deck.Radius * DeckScale, 1.6, UiColor.White);

        }

        _ui.Ring(x, Y, DeckRing, 1.8, UiColor.Accent.Fade(off < deck.Reach ? 1 : 0.6));

        // Where it will be a second from now.
        if (vessel.Fate == VesselFate.Flying) {

            var drift = doubleQuat.Conjugate(doubleQuat.Normalize(_system[deck.Body].RotationAt(_time) * deck.Frame)) * vessel.Environment.AirVelocity * DeckScale;

            _ui.Line(dotX, dotY, dotX + Math.Clamp(drift.X, -40, 40), dotY + Math.Clamp(drift.Z, -40, 40), 1.6, UiColor.White.Fade(0.8));

        }

        _ui.Circle(dotX, dotY, 6.5, UiColor.Black);
        _ui.Circle(dotX, dotY, 5, UiColor.White);

        Reading(Middle + 76, 810, "Off by", off, "m", 2);

    }

    // The ship from its side as it meets the air: which way it goes, at what angle and how heavy.
    private void DrawEntry(Vessel vessel) {

        var stage = vessel.LowestStage;
        var art = _art.For(vessel.Vehicle)[stage];
        var flow = doubleQuat.Conjugate(vessel.Rotation) * double3.NormalizeOrZero(vessel.Environment.AirVelocity);
        var angle = Math.Acos(Math.Clamp(flow.Y, -1, 1)) * 180 / Math.PI;
        var fall = Math.Asin(Math.Clamp(double3.Dot(double3.NormalizeOrZero(vessel.Environment.AirVelocity), double3.NormalizeOrZero(vessel.Environment.Gravity)), -1, 1));
        var sunk = fall * 180 / Math.PI;
        var place = UiPlace.At(Middle, 790, Math.Max(1.72, 40 / vessel.Vehicle.Stages[stage].Data.Length), 90 - angle + sunk, mirrored: flow.X < 0).Then(0, vessel.Vehicle.Stages[stage].Data.Length * 0.5);

        _ui.Fill(art.Side ?? art.Front, place, UiColor.White);

        if (art.SideParts is { } parts) {

            _ui.Fill(parts, place, UiColor.White);
            _ui.Stroke(parts, place, 1, UiColor.Black);

        }

        var x = Math.Cos(fall);
        var y = Math.Sin(fall);
        var tip = new float2((float)(Middle + x * 88), (float)(790 + y * 88));

        Span<char> text = stackalloc char[24];

        text.TryWrite(CultureInfo.InvariantCulture, $"{vessel.Load / 9.81:N1} g", out var length);

        var load = text[..length];
        var loadWidth = _ui.Measure(17, load);

        // Dimmer the closer it runs to the words it passes behind.
        void Dimmed(double x0, double y0, double x1, double y1, int parts) {

            for (var i = 0; i < parts; i++) {

                var fromX = x0 + (x1 - x0) * i / parts;
                var fromY = y0 + (y1 - y0) * i / parts;
                var toX = x0 + (x1 - x0) * (i + 1) / parts;
                var toY = y0 + (y1 - y0) * (i + 1) / parts;
                var midX = (fromX + toX) / 2 - Middle;
                var midY = (fromY + toY) / 2;
                var near = Math.Min(Apart(midX, midY, 82, 112, 749, 763), Math.Min(Apart(midX, midY, -62 - loadWidth, -62, 783, 797), Apart(midX, midY, -72, 72, 854, 868)));

                _ui.Line(fromX, fromY, toX, toY, 1.7, UiColor.White.Fade(0.25 + 0.65 * Math.Clamp(near / 8, 0, 1)));

            }

        }

        Dimmed(Middle + x * 34, 790 + y * 34, tip.X, tip.Y, 18);
        Dimmed(tip.X, tip.Y, tip.X - x * 8 + y * 6, tip.Y - y * 8 - x * 6, 3);
        Dimmed(tip.X, tip.Y, tip.X - x * 8 - y * 6, tip.Y - y * 8 + x * 6, 3);

        _ui.Text(Middle - 62, 796, 17, load, UiColor.White, UiAlign.Right);

        // From the way it goes round to the nose.
        var side = flow.X < 0 ? 1 : -1;

        Arc(Middle, 790, 60, sunk, sunk + side * Math.Min(angle, 170), 1.4, UiColor.White.Fade(0.6));

        _ui.Text(Middle + 72, 762, 17, Written(text, angle, "°", "N0", 3), UiColor.White);

    }

    // Pixels from a point to a box, 0 inside it.
    private static double Apart(double x, double y, double left, double right, double top, double bottom) {

        var across = Math.Max(Math.Max(left - x, x - right), 0);
        var down = Math.Max(Math.Max(top - y, y - bottom), 0);

        return Math.Sqrt(across * across + down * down);

    }

}
