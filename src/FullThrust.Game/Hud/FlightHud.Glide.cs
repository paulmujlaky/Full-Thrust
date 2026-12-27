using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Flight.Guidance;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// A winged craft on its way to a runway: the way round to it from above, how it flies against how it should, and the roll at the end.
public sealed partial class FlightHud {

    private const double Radian = 180 / Math.PI;

    private const double AheadY = 777;

    // Pixels to a degree of the view ahead, and those the cue moves for a degree of bank and of angle to the air.
    private const double AheadScale = 1.9;
    private const double CueBank = 0.8;
    private const double CueAlpha = 5;
    private const double CueReach = 36;
    private const double CueNear = 4;

    // Metres off its path that are halfway to the end of the scale beside the view.
    private const double PathHigh = 120;
    private const double PathWide = 60;

    // Pixels of the map either way, and across the craft on it.
    private const double MapWide = 92;
    private const double MapTall = 52;
    private const double MapCraft = 17;
    private const double MapY = 784;

    // Pixels from one end of the strip to the other, and across it.
    private const double StripLong = 300;
    private const double StripWide = 13;
    private const double StripY = 800;

    // Pixels from the middle to the words on either side.
    private const double PathSide = 112;

    private const int ConeSteps = 40;

    private static readonly UiPath Cue = new("M0 -6L6 0L0 6L-6 0Z");

    private readonly float2[] _cone = new float2[ConeSteps + 2];

    private static bool Glides(Vessel vessel) => vessel.Phase?.Program is "glide-energy" or "glide-landing";

    private void DrawGlide(Vessel vessel, Runway strip) {

        var glide = vessel.Guide.Glide;

        if (glide.Down || vessel.Fate == VesselFate.Landed) {

            DrawRollout(vessel, strip, glide);

        } else if (vessel.Phase?.Program == "glide-energy" && vessel.Guide.Engaged) {

            DrawCircuit(vessel, strip, glide);

        } else {

            DrawAhead(vessel, strip, glide);

        }

    }

    // From above with the strip running up: what is left of the way round to it.
    private void DrawCircuit(Vessel vessel, Runway strip, in GlideState glide) {

        var (place, way) = Over(vessel, strip);
        var cone = new GlideCone(glide.ConeEnd, glide.Hand, glide.ConeRadius);
        var count = 0;

        // Pixels are along the strip upwards and to its right.
        var points = _cone.AsSpan();
        var turn = glide.Coned ? Math.Max(glide.Turn, 0) : 0;

        points[count++] = new float2((float)place.Z, (float)-place.X);

        for (var i = 0; glide.Coned && i < ConeSteps; i++) {

            var (x, z) = cone.Point(turn * (1 - i / (ConeSteps - 1.0)));

            points[count++] = new float2((float)z, (float)-x);

        }

        points[count++] = float2.Zero;

        var least = new float2(0, (float)-strip.Length);
        var most = float2.Zero;

        foreach (var point in points[..count]) {

            least = new float2(Math.Min(least.X, point.X), Math.Min(least.Y, point.Y));
            most = new float2(Math.Max(most.X, point.X), Math.Max(most.Y, point.Y));

        }

        var middle = (least + most) / 2;
        var scale = Math.Min(MapWide * 2 / Math.Max(most.X - least.X, 1), MapTall * 2 / Math.Max(most.Y - least.Y, 1));

        float2 At(float2 point) => new((float)(Middle + (point.X - middle.X) * scale), (float)(MapY + (point.Y - middle.Y) * scale));

        for (var i = 0; i < count; i++) {

            points[i] = At(points[i]);

        }

        var near = points[count - 1];
        var length = Math.Max(strip.Length * scale, 12);

        _ui.Polyline(points[..count], 1.6, UiColor.White.Fade(0.9), dash: 3, gap: 5);
        _ui.Line(near.X, near.Y, near.X, near.Y - length, 4, UiColor.White);

        DrawCraft(vessel, points[0], MapCraft, Math.Atan2(way.Z, way.X) * Radian);

        ReadPath(vessel, glide);

    }

    // Ahead along the way it flies: the horizon, the strip, and the cue to steer after. Beside and under it, where its path lies.
    private void DrawAhead(Vessel vessel, Runway strip, in GlideState glide) {

        var (place, way) = Over(vessel, strip);
        var bank = glide.Bank;
        var climb = Math.Atan2(way.Y, Math.Sqrt(way.X * way.X + way.Z * way.Z));
        var course = Math.Atan2(way.Z, way.X);
        var (sine, cosine) = Math.SinCos(-bank);

        // Radians right of the way it flies and over it, to pixels in the ring.
        float2 At(double right, double over) {

            var (x, y) = (right * Radian * AheadScale, -over * Radian * AheadScale);

            return new float2((float)(Middle + x * cosine - y * sine), (float)(AheadY + x * sine + y * cosine));

        }

        _ui.Ring(Middle, AheadY, SightRadius, 1.2, UiColor.White.Fade(0.35));

        Within(At(-2, -climb), At(2, -climb), 1.4, UiColor.White.Fade(0.75));

        // The strip's corners, short of what already lies behind.
        var first = Math.Max(place.X + 60, 0);

        if (first < strip.Length && glide.Leg >= GlideLeg.Prefinal) {

            float2 Corner(double x, double z) {

                var (dx, dz) = (x - place.X, z - place.Z);

                return At(Math.IEEERemainder(Math.Atan2(dz, dx) - course, Math.Tau), Math.Atan2(-place.Y, Math.Sqrt(dx * dx + dz * dz)) - climb);

            }

            var half = strip.Width / 2;
            var (a, b, c, d) = (Corner(first, -half), Corner(first, half), Corner(strip.Length, half), Corner(strip.Length, -half));

            Within(a, b, 1.4, UiColor.White);
            Within(b, c, 1.4, UiColor.White);
            Within(c, d, 1.4, UiColor.White);
            Within(d, a, 1.4, UiColor.White);

        }

        // The way it flies, with its wings.
        _ui.Ring(Middle, AheadY, 4.5, 1.8, UiColor.White);
        _ui.Line(Middle - 16, AheadY, Middle - 4.5, AheadY, 1.8, UiColor.White);
        _ui.Line(Middle + 4.5, AheadY, Middle + 16, AheadY, 1.8, UiColor.White);
        _ui.Line(Middle, AheadY - 11, Middle, AheadY - 4.5, 1.8, UiColor.White);

        var cue = new double2(Math.IEEERemainder(glide.BankWanted - bank, Math.Tau) * Radian * CueBank, (glide.Alpha - glide.AlphaWanted) * Radian * CueAlpha);
        var off = cue.Length();

        cue *= off > CueReach ? CueReach / off : 1;

        _ui.Fill(Cue, UiPlace.At(Middle + cue.X, AheadY + cue.Y, 1), off < CueNear ? UiColor.White : UiColor.Accent);

        DrawScales(glide);
        ReadPath(vessel, glide);

    }

    // Marks beside and under the ring stand where the path is, as seen from the craft.
    private void DrawScales(in GlideState glide) {

        const double Reach = 40;
        const double Fair = 5;

        var side = Middle + SightRadius + 9;
        var foot = AheadY + SightRadius + 9;
        var over = Middle + SightRadius + 4;
        var high = Reach * Math.Tanh((glide.Height - glide.HeightWanted) / PathHigh);
        var wide = Reach * Math.Tanh(-glide.Side / PathWide);

        _ui.Line(over, AheadY, over + 9, AheadY, 1.4, UiColor.White.Fade(0.5));
        _ui.Fill(Pointer, UiPlace.At(side - 4, AheadY + high, 1, -90), Math.Abs(high) < Fair ? UiColor.White : UiColor.Accent);

        if (glide.Leg < GlideLeg.Prefinal) {

            return;

        }

        _ui.Line(Middle, foot - 5, Middle, foot + 4, 1.4, UiColor.White.Fade(0.5));
        _ui.Fill(Pointer, UiPlace.At(Middle + wide, foot - 4, 1), Math.Abs(wide) < Fair ? UiColor.White : UiColor.Accent);

    }

    // Along the strip from above, the end it came in over on the left.
    private void DrawRollout(Vessel vessel, Runway strip, in GlideState glide) {

        var left = Middle - StripLong / 2;
        var scale = StripLong / strip.Length;
        var (place, way) = Over(vessel, strip);
        var nose = Way(strip, vessel.Rotation * double3.UnitY);

        _ui.Frame(left, StripY - StripWide, StripLong, StripWide * 2, 1, 1.3, UiColor.White.Fade(0.6));

        Span<float2> middle = [new((float)left + 8, (float)StripY), new((float)(left + StripLong) - 8, (float)StripY)];

        _ui.Polyline(middle, 1, UiColor.White.Fade(0.4), dash: 8, gap: 8);

        var spot = new float2((float)(left + Math.Clamp(place.X, 0, strip.Length) * scale), (float)(StripY + Math.Clamp(place.Z / (strip.Width / 2), -1, 1) * StripWide));

        DrawCraft(vessel, spot, MapCraft + 5, 90 + Math.Atan2(nose.Z, nose.X) * Radian);

        if (vessel.Fate != VesselFate.Landed && way.X > 1) {

            Reading(Middle + StripLong / 2 + 18, StripY + 11, "Runway left", Math.Max(strip.Length - place.X, 0), "m", 4);

        }

    }

    private void ReadPath(Vessel vessel, in GlideState glide) {

        var over = glide.Height - glide.HeightWanted;
        var sink = double3.Dot(vessel.Environment.AirVelocity + vessel.Environment.Wind, double3.NormalizeOrZero(vessel.Environment.Gravity));

        Measured(Middle - PathSide, 774, "Runway", glide.Range / 1000, "km", true, UiAlign.Right);
        Measured(Middle - PathSide, 822, "Sinking", sink, "m/s", true, UiAlign.Right);

        if (glide.HeightWanted > 0) {

            Reading(Middle + PathSide, 774, over < 0 ? "Low by" : "High by", Math.Abs(over), "m", 1);

        }

        if (glide.Leg >= GlideLeg.Prefinal) {

            Reading(Middle + PathSide, 822, glide.Side < 0 ? "Left by" : "Right by", Math.Abs(glide.Side), "m", 1);

        } else if (glide.Coned) {

            Reading(Middle + PathSide, 822, glide.Hand < 0 ? "Turn left" : "Turn right", Math.Max(glide.Turn, 0) * Radian, "°", 1);

        }

    }

    // From above, its nose so many degrees to the right of up, with a dark rim to stand out from the lines it lies on.
    private void DrawCraft(Vessel vessel, float2 spot, double size, double turn) {

        var stage = vessel.HighestStage;
        var length = vessel.Vehicle.Stages[stage].Data.Length;
        var place = UiPlace.At(spot.X, spot.Y, size / length, turn).Then(0, length / 2);
        var shape = _art.For(vessel.Vehicle)[stage].Front;

        _ui.Stroke(shape, place, 3, UiColor.Black);
        _ui.Fill(shape, place, UiColor.White);

    }

    // Where the craft is and which way it goes, along the strip, up, and to its right.
    private (double3 Place, double3 Way) Over(Vessel vessel, Runway strip) {

        var place = strip.ToPad(_system.WorldToBodyFixed(strip.Body, vessel.CenterOfMass, _time));

        return (place with { Y = Math.Max(vessel.Guide.Glide.Height, 0) }, Way(strip, vessel.Environment.AirVelocity + vessel.Environment.Wind));

    }

    private double3 Way(Runway strip, double3 world) => doubleQuat.Conjugate(doubleQuat.Normalize(_system[strip.Body].RotationAt(_time) * strip.Frame)) * world;

    // What of a line lies inside the ring.
    private void Within(float2 from, float2 to, double width, UiColor color) {

        const double Room = SightRadius - 1.5;

        var start = new double2(from.X - Middle, from.Y - AheadY);
        var along = new double2(to.X - from.X, to.Y - from.Y);
        var square = along.LengthSquared();

        if (square < 1e-6) {

            return;

        }

        var half = double2.Dot(start, along) / square;
        var root = half * half - (start.LengthSquared() - Room * Room) / square;

        if (root <= 0) {

            return;

        }

        var first = Math.Max(-half - Math.Sqrt(root), 0);
        var last = Math.Min(-half + Math.Sqrt(root), 1);

        if (first < last) {

            _ui.Line(from.X + along.X * first, from.Y + along.Y * first, from.X + along.X * last, from.Y + along.Y * last, width, color);

        }

    }

}
