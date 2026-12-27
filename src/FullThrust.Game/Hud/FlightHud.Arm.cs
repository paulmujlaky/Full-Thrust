using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The robot arm from its side: the hold, what it lifts, and how it is bent.
public sealed partial class FlightHud {

    // The sill of the hold, pixels to a metre, and where the words beside it begin.
    private const double LiftY = 790;
    private const double LiftScale = 10;
    private const double LiftSide = 118;

    // Pixels across the booms at the shoulder, the elbow and the wrist, wider than they are so that they can be told from lines.
    private const double Shoulder = 8.4;
    private const double Elbow = 6.8;
    private const double Wrist = 5.2;

    // The hand: how long and wide, how long its fingers are, and degrees they open to.
    private const double HandLength = 6;
    private const double HandWidth = 8;
    private const double Finger = 7;
    private const double FingerOpen = 38;
    private const double FingerShut = 6;

    // Pixels between the names of what it does, one after the other.
    private const double WorkGap = 18;
    private const double WorkY = 838;

    // From one end to the other along x, one across.
    private static readonly UiPath Boom = new("M0 -0.5L1 -0.5L1 0.5L0 0.5Z");

    private static readonly string[] Works = ["Grapple", "Lift", "Release", "Stow"];

    private ArmView? _arm;

    private void DrawArm(ArmView arm) {

        var left = Middle - arm.Hold * LiftScale / 2;

        double2 At(double2 point) => new(left + point.X * LiftScale, LiftY - point.Y * LiftScale);

        DrawHold(left, arm);

        if (arm.Loaded) {

            Slab(At(arm.Foot), At(arm.Head), arm.Width * LiftScale, arm.Width * LiftScale, UiColor.White.Fade(arm.Holds ? 0.2 : 0.12), UiColor.White.Fade(arm.Holds ? 0.6 : 0.4), 1.2);

        }

        // Shoulder, elbow and wrist; the first of these joints is the pillar the arm turns on.
        var shoulder = At(arm.Joints[1]);
        var elbow = At(arm.Joints[2]);
        var wrist = At(arm.Joints[3]);
        var grip = At(arm.Joints[^1]);

        Slab(shoulder, elbow, Shoulder, Elbow, UiColor.Black, UiColor.White, 1.3);
        Slab(elbow, wrist, Elbow, Wrist, UiColor.Black, UiColor.White, 1.3);
        DrawHand(wrist, grip, arm.Grasp);

        Hinge(shoulder, 7);
        Hinge(elbow, 6);
        Hinge(wrist, 4.6);

        Measured(Middle + LiftSide, 795, "Height", arm.Height, "m", true, UiAlign.Left);
        DrawWorks((int)arm.Work);

    }

    // Open at the top, with the doors' hinges at its rims.
    private void DrawHold(double left, ArmView arm) {

        const double Rim = 5;

        var line = UiColor.White.Fade(0.4);
        var right = left + arm.Hold * LiftScale;
        var foot = LiftY + arm.Depth * LiftScale;

        Span<float2> hold = [

            new((float)(left - Rim), (float)LiftY),
            new((float)left, (float)LiftY),
            new((float)left, (float)(foot - Rim)),
            new((float)(left + Rim), (float)foot),
            new((float)(right - Rim), (float)foot),
            new((float)right, (float)(foot - Rim)),
            new((float)right, (float)LiftY),
            new((float)(right + Rim), (float)LiftY),

        ];

        _ui.Polyline(hold, 1.2, line);

    }

    // The last joints and the hand as one, with its fingers round the pin it takes hold of.
    private void DrawHand(double2 wrist, double2 grip, double grasp) {

        var way = grip - wrist;
        var length = way.Length();

        if (length < 1) {

            return;

        }

        way /= length;

        var side = new double2(-way.Y, way.X);
        var palm = grip - way * Finger;
        var heel = palm - way * Math.Min(HandLength, Math.Max(length - Finger, 1));
        var spread = double.Lerp(FingerOpen, FingerShut, grasp) * Math.PI / 180;

        Slab(wrist, heel, Wrist, Wrist, UiColor.Black, UiColor.White, 1.3);
        Slab(heel, palm, HandWidth, HandWidth, UiColor.Black, UiColor.White, 1.3);

        foreach (var sign in (ReadOnlySpan<int>)[-1, 1]) {

            var root = palm + side * (sign * HandWidth * 0.35);
            var tip = root + (way * Math.Cos(spread) + side * (sign * Math.Sin(spread))) * Finger;

            _ui.Line(root.X, root.Y, tip.X, tip.Y, 1.8, UiColor.Accent);

        }

    }

    private void Hinge(double2 place, double radius) {

        _ui.Circle(place.X, place.Y, radius, UiColor.Black);
        _ui.Ring(place.X, place.Y, radius, 1.3, UiColor.White);
        _ui.Circle(place.X, place.Y, radius * 0.32, UiColor.White);

    }

    // From one point to another, so wide at either end; what lies behind does not show through a black one.
    private void Slab(double2 from, double2 to, double first, double last, UiColor fill, UiColor line, double width) {

        var along = to - from;
        var length = along.Length();

        if (length < 0.5) {

            return;

        }

        var side = new double2(-along.Y, along.X) / length;

        Span<float2> corners = [

            Pixel(from + side * (first / 2)),
            Pixel(to + side * (last / 2)),
            Pixel(to - side * (last / 2)),
            Pixel(from - side * (first / 2)),

        ];

        _ui.Fill(Boom, new UiPlace(Pixel(from), Pixel(along), Pixel(side * Math.Min(first, last))), fill);
        _ui.Polyline(corners, width, line, true);

        static float2 Pixel(double2 point) => new((float)point.X, (float)point.Y);

    }

    private void DrawWorks(int now) {

        var width = WorkGap * (Works.Length - 1);

        foreach (var work in Works) {

            width += _ui.Measure(14, work);

        }

        var x = Middle - width / 2;

        for (var w = 0; w < Works.Length; w++) {

            _ui.Text(x, WorkY, 14, Works[w], UiColor.White.Fade(w == now ? 1 : 0.4));
            x += _ui.Measure(14, Works[w]) + WorkGap;

        }

    }

}
