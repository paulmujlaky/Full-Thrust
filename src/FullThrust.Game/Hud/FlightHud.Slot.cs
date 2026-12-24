using System.Globalization;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The middle of the display: the route, the orbit, where a stage will come down, the tower's arms, or how the ship meets the air.
public sealed partial class FlightHud {

    // Legs of the whole flight as curves about the middle of the screen: up, booster back, booster down, ship round, ship down.
    private static readonly float2[][] Route = [.. new float[][] {

        [300, 850, 330, 800, 440, 775, 540, 765],
        [540, 765, 630, 750, 610, 728, 520, 738],
        [520, 738, 420, 750, 335, 790, 318, 850],
        [540, 765, 640, 742, 760, 728, 1080, 728],
        [1080, 728, 1200, 728, 1285, 770, 1300, 850],

    }.Select(leg => Enumerable.Range(0, 4).Select(i => new float2((leg[i * 2] - 300) * 0.32f - 160, 782 + (leg[i * 2 + 1] - 728) * 0.42f)).ToArray())];

    private const int Up = 0;
    private const int Back = 1;
    private const int Down = 2;
    private const int Round = 3;
    private const int Home = 4;

    private const int RouteSteps = 24;

    // Pixels to a metre near the tower, and pixels nothing is drawn further out than.
    private const double SideScale = 0.45;
    private const double SideReach = 105;
    private const double SideGround = 838;

    private const double ArmScale = 3.4;
    private const double ArmReach = 13.5;

    // Metres off the middle of the arms within which they are shown.
    private const double ArmSight = 60;

    // The route's curves are drawn once and kept: nothing in them moves.
    private readonly float2[] _leg = new float2[RouteSteps + 1];

    private int _boostVessel = -1;
    private double _boostGoal;

    private void DrawSlot(Vessel vessel) {

        var pad = _session.Simulation.HomePad(vessel);
        var guide = vessel.Guide;
        var program = vessel.Phase?.Program;

        if (vessel.Fate is not (VesselFate.Flying or VesselFate.Caught)) {

            DrawRoute(vessel);

        } else if (guide.Choice == CatchChoice.Catch && pad is not null && (guide.HasOffset && Math.Abs(guide.Offset.X) + Math.Abs(guide.Offset.Z) < ArmSight || vessel.Fate == VesselFate.Caught) && program is "landing" &&_art.Pad(pad.Data.Outline) is { } arms) {

            DrawArms(vessel, pad, arms);

        } else if (program is "descent" or "landing" && pad is not null) {

            DrawFall(vessel, pad, _art.Pad(pad.Data.Outline));

        } else if (program == "entry") {

            DrawEntry(vessel);

        } else {

            DrawRoute(vessel);

            if (program is "insertion" or "orbit" or "deorbit") {

                DrawOrbit(vessel);

            }

        }

    }

    private void DrawRoute(Vessel vessel) {

        for (var leg = 0; leg < Route.Length; leg++) {

            Leg(leg, 1, UiColor.White.Fade(0.3));

        }

        for (var i = 0; i < _session.Simulation.Vessels.Count; i++) {

            var other = _session.Simulation.Vessels[i];

            if (other.IsDebris || other.Fate == VesselFate.Lost) {

                continue;

            }

            var (leg, share) = Progress(other);

            if (leg is Back or Down or Round or Home) {

                Leg(Up, 1, UiColor.White);

            }

            if (leg is Down or Home) {

                Leg(leg - 1, 1, UiColor.White);

            }

            Leg(leg, share, UiColor.White);

            var place = UiPath.Curve(Route[leg][0], Route[leg][1], Route[leg][2], Route[leg][3], (float)share);

            _ui.Circle(Middle + place.X, place.Y, other == vessel ? 5 : 3.2, UiColor.White);

        }

    }

    private void Leg(int leg, double share, UiColor color) {

        for (var i = 0; i <= RouteSteps; i++) {

            _leg[i] = UiPath.Curve(Route[leg][0], Route[leg][1], Route[leg][2], Route[leg][3], (float)(share * i / RouteSteps)) + new float2((float)Middle, 0);

        }

        _ui.Polyline(_leg, 1.4, color);

    }

    private (int Leg, double Share) Progress(Vessel vessel) {

        var guide = vessel.Guide;
        var phase = vessel.Phase;

        double Elapsed(double end) => end > guide.PhaseStart ? Math.Clamp((_time - guide.PhaseStart) / (end - guide.PhaseStart), 0, 1) : 0;

        switch (phase?.Program) {

            case "hold":

                return (Up, 0);

            case "ascent":

                return (Up, Math.Clamp(vessel.Environment.GroundAltitude / 70_000, 0, 1));

            case "boostback":

                if (_boostVessel != vessel.Id || guide.ToGo > _boostGoal) {

                    _boostVessel = vessel.Id;
                    _boostGoal = Math.Max(guide.ToGo, 1);

                }

                return (Back, guide.ToGo > 0 ? Math.Clamp(1 - guide.ToGo / _boostGoal, 0, 1) : 0);

            case "descent":

                return (Down, Elapsed(guide.ImpactTime) * 0.97);

            case "insertion":

                return (Round, Math.Clamp((vessel.Environment.AirSpeed - 1200) / 6200, 0, 1) * 0.4);

            case "orbit":

                return (Round, 0.4 + 0.6 * Elapsed(guide.EventTime));

            case "deorbit":

                return (Round, 1);

            case "entry":

                return (Home, Elapsed(guide.ImpactTime) * 0.95);

            default:

                return (vessel.LowestStage > 0 ? Home : Down, vessel.Fate == VesselFate.Flying ? 0.98 : 1);

        }

    }

    private void DrawOrbit(Vessel vessel) {

        var orbit = _session.Simulation.Orbit(vessel);
        var radius = _system[vessel.Environment.Body].Radius;

        Span<char> text = stackalloc char[40];

        if (orbit.Periapsis > radius) {

            _ui.Text(Middle - 178, 834, 16, Distance(text, "Perigee ", orbit.Periapsis - radius), UiColor.White.Fade(0.85), UiAlign.Right);

        }

        _ui.Text(Middle + 178, 834, 16, Distance(text, "Apogee ", orbit.Apoapsis - radius), UiColor.White.Fade(0.85));

    }

    private static ReadOnlySpan<char> Distance(Span<char> buffer, string name, double metres) {

        if (double.IsInfinity(metres)) {

            buffer.TryWrite($"{name}open", out var open);

            return buffer[..open];

        }

        buffer.TryWrite(CultureInfo.InvariantCulture, $"{name}{metres / 1000:N0} km", out var length);

        return buffer[..length];

    }

    // From the south: the tower to scale, the stage, and the fall from it to where it would hit.
    private void DrawFall(Vessel vessel, LaunchPad pad, PadArt? art) {

        var guide = vessel.Guide;
        var place = pad.ToPad(_system.WorldToBodyFixed(pad.Body, vessel.CenterOfMass, _time));
        var toPad = doubleQuat.Conjugate(doubleQuat.Normalize(_system[pad.Body].RotationAt(_time) * pad.Frame));
        var flow = toPad * vessel.Environment.AirVelocity;
        var middle = Middle + 18;
        var away = guide.Away || guide.Choice == CatchChoice.Divert;
        var hit = guide.HasImpact ? pad.ToPad(guide.Impact) : new double3(place.X, 0, place.Z);

        // Under power it is where the present course leads.
        if (vessel.Phase?.Program == "landing") {

            hit = place + flow * (Math.Max(place.Y - 60, 0) / Math.Max(-flow.Y, 5));

        }

        // The sea lies east; the drawing follows the stage out there.
        var aim = away && pad.Data.Catch is { } tower ? LaunchPad.Vector(tower.Divert) : double3.Zero;

        _ui.Line(middle - 170, SideGround, middle + 130, SideGround, 1.4, UiColor.White.Fade(0.55));

        if (!away && art is not null) {

            var side = UiPlace.At(middle, SideGround, SideScale);

            _ui.Stroke(art.Tower, side, 1.4, UiColor.White);
            _ui.Stroke(art.Bracing, side, 1, UiColor.White.Fade(0.75));
            _ui.Fill(art.Arms, side, UiColor.White);
            _ui.Fill(art.Mount, side, UiColor.White);

        }

        var x = middle + Squeeze((hit.X - aim.X) * SideScale, SideReach);
        var from = new float2((float)(middle + Squeeze((place.X - aim.X) * SideScale, SideReach * 1.35)), (float)(SideGround - 20 - Squeeze(Math.Max(place.Y - 60, 0) * SideScale * 0.5, 58)));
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

        if (!away && Math.Abs(x - middle) > 3) {

            _ui.Line(Math.Min(x, middle), SideGround, Math.Max(x, middle), SideGround, 2.6, UiColor.Accent);

        }

        _ui.Line(x - 6, SideGround - 6, x + 6, SideGround + 6, 2.6, UiColor.Accent);
        _ui.Line(x - 6, SideGround + 6, x + 6, SideGround - 6, 2.6, UiColor.Accent);

        var nose = toPad * (vessel.Rotation * double3.UnitY);
        var lean = Math.Atan2(nose.X, nose.Y) * 180 / Math.PI;
        var stage = _art.For(vessel.Vehicle)[vessel.LowestStage];
        var half = vessel.Vehicle.Stages[vessel.LowestStage].Data.Length * 0.5;

        _ui.Fill(stage.Front, UiPlace.At(from.X, from.Y, 0.55, lean).Then(0, half), UiColor.White);

        Span<char> text = stackalloc char[40];
        int length;

        if (away) {

            "Offshore".CopyTo(text);
            length = 8;

        } else {

            // Short or long along the line to the pad.
            var along = hit.X * (hit.X - place.X) + hit.Z * (hit.Z - place.Z);
            var side = off < 15 ? "" : along < 0 ? " short" : " long";

            if (off < 10_000) {

                text.TryWrite(CultureInfo.InvariantCulture, $"{off:N0} m{side}", out length);

            } else {

                text.TryWrite(CultureInfo.InvariantCulture, $"{off / 1000:N0} km{side}", out length);

            }

        }

        _ui.Text(middle + 144, SideGround + 5, 17, text[..length], UiColor.White);

    }

    // Close by it is to scale; further out it bends towards a limit.
    private static double Squeeze(double pixels, double limit) => Math.Sign(pixels) * limit * (1 - Math.Exp(-Math.Abs(pixels) / limit));

    // From above, north up: the arms as they stand and a dot for the vessel.
    private void DrawArms(Vessel vessel, LaunchPad pad, PadArt art) {

        var tower = pad.Data.Catch!;
        var offset = vessel.Fate == VesselFate.Caught ? vessel.HangOffset : vessel.Guide.Offset;
        var off = Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z);
        var turn = art.CloseDeg * LaunchPad.Ease(pad.Value(tower.Close));
        var place = UiPlace.At(Middle + 18, 800, ArmScale);
        var fair = off < FlightSimulation.CatchRadius;
        var shown = off > ArmReach ? ArmReach / off : 1;
        var dot = place.Apply(new float2((float)(offset.X * shown), (float)(offset.Z * shown)));

        _ui.Fill(art.Arm, place.Then(art.HingeX, art.HingeY, -turn), UiColor.White);
        _ui.Fill(art.Arm, place.Then(art.HingeX, art.HingeY, -turn, flipped: true), UiColor.White);
        _ui.Line(place.Apply(new float2((float)art.Back, 0)).X, 800, place.Apply(new float2((float)art.HingeX, 0)).X, 800, 7, UiColor.White);
        _ui.Line(place.Apply(new float2((float)art.Back, 0)).X, 780, place.Apply(new float2((float)art.Back, 0)).X, 820, 5, UiColor.White);

        _ui.Ring(place.Origin.X, place.Origin.Y, FlightSimulation.CatchRadius * ArmScale + 6, 1.8, UiColor.Accent.Fade(fair ? 1 : 0.6));

        // Where it will be a second from now.
        if (vessel.Fate == VesselFate.Flying) {

            var toPad = doubleQuat.Conjugate(doubleQuat.Normalize(_system[pad.Body].RotationAt(_time) * pad.Frame));
            var drift = toPad * vessel.Environment.AirVelocity * ArmScale;

            _ui.Line(dot.X, dot.Y, dot.X + Math.Clamp(drift.X, -40, 40), dot.Y + Math.Clamp(drift.Z, -40, 40), 1.6, UiColor.White.Fade(0.8));

        }

        _ui.Circle(dot.X, dot.Y, 7.5, UiColor.Black);
        _ui.Circle(dot.X, dot.Y, 6, UiColor.White);

        Span<char> text = stackalloc char[24];

        text.TryWrite(CultureInfo.InvariantCulture, $"{off:N0} m", out var length);
        _ui.Text(Middle + 76, 806, 17, text[..length], UiColor.White);

    }

    // The ship from its side as it meets the air: which way it goes, at what angle, how hot and how heavy.
    private void DrawEntry(Vessel vessel) {

        var stage = vessel.LowestStage;
        var art = _art.For(vessel.Vehicle)[stage];
        var flow = doubleQuat.Conjugate(vessel.Rotation) * double3.NormalizeOrZero(vessel.Environment.AirVelocity);
        var angle = Math.Acos(Math.Clamp(flow.Y, -1, 1)) * 180 / Math.PI;
        var fall = Math.Asin(Math.Clamp(double3.Dot(double3.NormalizeOrZero(vessel.Environment.AirVelocity), double3.NormalizeOrZero(vessel.Environment.Gravity)), -1, 1));
        var sunk = fall * 180 / Math.PI;
        var place = UiPlace.At(Middle, 790, 1.72, 90 - angle + sunk, mirrored: flow.X < 0).Then(0, vessel.Vehicle.Stages[stage].Data.Length * 0.5);
        var limits = vessel.Vehicle.Stages[stage].Data.Limits;

        if (art.Belly is { } belly) {

            _ui.Stroke(belly, place, 3.4, UiColor.Accent.Fade(Math.Sqrt(vessel.HeatFlux / Math.Max(limits.BareHeat * 2, 1))));

        }

        _ui.Fill(art.Side ?? art.Front, place, UiColor.White);

        if (art.SideParts is { } parts) {

            _ui.Fill(parts, place, UiColor.White);
            _ui.Stroke(parts, place, 1, UiColor.Black);

        }

        var x = Math.Cos(fall);
        var y = Math.Sin(fall);
        var tip = new float2((float)(Middle + x * 88), (float)(790 + y * 88));

        _ui.Line(Middle + x * 34, 790 + y * 34, tip.X, tip.Y, 1.7, UiColor.White.Fade(0.9));
        _ui.Line(tip.X, tip.Y, tip.X - x * 8 + y * 6, tip.Y - y * 8 - x * 6, 1.7, UiColor.White.Fade(0.9));
        _ui.Line(tip.X, tip.Y, tip.X - x * 8 - y * 6, tip.Y - y * 8 + x * 6, 1.7, UiColor.White.Fade(0.9));

        // From the way it goes round to the nose.
        var side = flow.X < 0 ? 1 : -1;

        Arc(Middle, 790, 60, sunk, sunk + side * Math.Min(angle, 170), 1.4, UiColor.White.Fade(0.6));

        Span<char> text = stackalloc char[24];

        text.TryWrite(CultureInfo.InvariantCulture, $"{angle:N0}°", out var length);
        _ui.Text(Middle + 82, 762, 17, text[..length], UiColor.White);

        text.TryWrite(CultureInfo.InvariantCulture, $"{vessel.Load / 9.81:N1} g", out length);
        _ui.Text(Middle - 62, 796, 17, text[..length], UiColor.White, UiAlign.Right);

    }

}
