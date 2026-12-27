using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The way to another craft: how far off it is, and from close by its collar as the pilot has it before them.
public sealed partial class FlightHud {

    private const double SightY = 784;
    private const double SightRadius = 54;

    // Metres from which there is something to aim at, and at which the drawing of what is further off begins.
    private const double SightRange = 200;
    private const double SightFar = 1_000_000;

    // Pixels to a metre at the collar, metres off at which that is half as many, and how wide a collar is.
    private const double SightScale = 60;
    private const double SightEye = 4;
    private const double CollarRadius = 0.4;
    private const double CollarLeast = 6;

    // Pixels to a radian that the other leans, and the furthest that is shown.
    private const double LeanScale = 130;
    private const double LeanReach = 24;

    // The buttons a pilot moves the craft with: how large, and how far from the middle the two groups of them are.
    private const double PushSize = 26;
    private const double PushReach = 232;

    private static readonly UiPath PushArrow = new("M-5 2.5L0 -2.5L5 2.5");

    private DockSight? _sight;

    private bool Aiming => _sight is { } sight && sight.Range < SightRange;

    private void DrawDock(Vessel vessel, in DockSight sight) {

        if (sight.Range >= SightRange) {

            DrawMeeting(vessel, sight);

            return;

        }

        var scale = SightScale * SightEye / (Math.Max(sight.Along, 0) + SightEye);
        var collar = Math.Max(CollarRadius * scale, CollarLeast);
        var ring = sight.Centred ? UiColor.White : UiColor.Accent;
        var cross = sight.Aligned ? UiColor.White : UiColor.Accent;

        _ui.Ring(Middle, SightY, SightRadius, 1.2, UiColor.White.Fade(0.35));
        _ui.Ring(Middle, SightY, CollarRadius * SightScale, 1.2, UiColor.White.Fade(0.35));

        for (var i = 0; i < 4; i++) {

            var way = Turned(i * Math.PI / 2);

            _ui.Line(Middle + way.X * (SightRadius - 9), SightY + way.Y * (SightRadius - 9), Middle + way.X * SightRadius, SightY + way.Y * SightRadius, 1.2, UiColor.White.Fade(0.35));

        }

        var place = On(sight.Offset, scale, SightRadius - CollarLeast);
        var drift = On(sight.Drift, scale * 3, 30);

        if (drift.Length() > 1.5f) {

            _ui.Line(place.X + Middle, place.Y + SightY, place.X + drift.X + Middle, place.Y + drift.Y + SightY, 1.6, UiColor.White.Fade(0.8));

        }

        _ui.Ring(place.X + Middle, place.Y + SightY, collar, 1.8, ring);

        // Stands out from the collar, so it moves off the middle as that leans and turns with it.
        var stand = place + On(sight.Lean, LeanScale, LeanReach);

        for (var i = 0; i < 4; i++) {

            var way = Turned(sight.Roll + i * Math.PI / 2);
            var reach = i == 0 ? 11 : 6;

            _ui.Line(stand.X + Middle, stand.Y + SightY, stand.X + Middle + way.X * reach, stand.Y + SightY + way.Y * reach, 1.8, cross);

        }

        Measured(Middle - 78, 774, "Range", sight.Range, "m", true, UiAlign.Right);
        Measured(Middle - 78, 822, "Closing", sight.Coming, "m/s", sight.Slow, UiAlign.Right);
        Measured(Middle + 78, 774, "Off by", sight.Miss, "m", sight.Centred, UiAlign.Left);
        Measured(Middle + 78, 822, "Drift", sight.Slip, "m/s", sight.Steady, UiAlign.Left);

        if (!vessel.Guide.Engaged) {

            DrawPushes();

        }

        // Up is the top of the screen, and an angle runs clockwise from there.
        static float2 Turned(double angle) => new((float)Math.Sin(angle), (float)-Math.Cos(angle));

    }

    // Held down each pushes the craft its way: across on the left, and along on the right.
    private void DrawPushes() {

        var across = Middle - PushReach;
        var along = Middle + PushReach;
        var push = double3.Zero;

        // The belly faces +X and is down.
        push.X += Push(across, SightY - PushSize - 2, 0) ? -1 : 0;
        push.X += Push(across, SightY + PushSize + 2, 180) ? 1 : 0;
        push.Z += Push(across + PushSize + 2, SightY, 90) ? 1 : 0;
        push.Z += Push(across - PushSize - 2, SightY, 270) ? -1 : 0;
        push.Y += Push(along, SightY - 18, 0, "Closer") ? 1 : 0;
        push.Y += Push(along, SightY + 18, 180, "Away") ? -1 : 0;

        _session.Flight.Push = push;

    }

    private bool Push(double x, double y, double degrees, string? name = null) {

        var (left, top) = (x - PushSize / 2, y - PushSize / 2);
        var over = Over(left, top, PushSize, PushSize);
        var held = over && !_session.Fresh && _input.IsDown(GlfwMouseButton.Left);

        if (held) {

            _ui.Rect(left, top, PushSize, PushSize, UiColor.White, KeyRadius);

        } else {

            _ui.Frame(left, top, PushSize, PushSize, KeyRadius, 1.1, UiColor.White.Fade(over ? 1 : 0.7));

        }

        _ui.Stroke(PushArrow, UiPlace.At(x, y, 1, degrees), 1.8, held ? UiColor.Black : UiColor.White);

        if (name is not null) {

            _ui.Text(x + PushSize / 2 + 9, y + 5, 14, name, UiColor.White.Fade(over ? 1 : 0.7));

        }

        return held;

    }

    // A place right and up of the middle in pixels, bent towards a limit.
    private static float2 On(double2 seen, double scale, double limit) {

        var length = seen.Length();

        return length < 1e-9 ? default : new float2((float)seen.X, (float)-seen.Y) * (float)(Squeeze(length * scale, limit) / length);

    }

    // From far off: the other at the end of a line, and how much of the way there is done.
    private void DrawMeeting(Vessel vessel, in DockSight sight) {

        const double Y = 780;
        const double Reach = 130;

        var share = 1 - Math.Clamp(Math.Log(sight.Range / SightRange) / Math.Log(SightFar / SightRange), 0, 1);
        var x = Middle - Reach + (Reach * 2 - 16) * share;

        _ui.Line(Middle - Reach, Y, x, Y, 1.4, UiColor.White);
        _ui.Line(x, Y, Middle + Reach - 7, Y, 1.4, UiColor.White.Fade(0.3));
        _ui.Circle(x, Y, 5, UiColor.White);
        _ui.Ring(Middle + Reach, Y, 7, 1.8, UiColor.White);

        var far = sight.Range >= 10_000;

        Measured(Middle - 178, 836, "Range", far ? sight.Range / 1000 : sight.Range, far ? "km" : "m", true, UiAlign.Right);
        Measured(Middle + 178, 836, "Closing", sight.Closing, "m/s", true, UiAlign.Left);
        DrawNext(vessel, 834);

    }

    // As Reading, with as many decimals as a small number needs, and lit up where it is too much.
    private void Measured(double x, double y, string name, double value, string unit, bool fair, UiAlign align) {

        Span<char> text = stackalloc char[24];

        var size = Math.Abs(value);
        var written = Written(text, size < 0.005 ? 0 : value, unit, size < 10 ? "0.00" : size < 100 ? "0.0" : "N0");

        // As long as a digit, unlike a hyphen.
        if (written[0] == '-') {

            text[0] = '−';

        }

        _ui.Text(x, y - 19, 14, name, UiColor.White.Fade(0.6), align);
        _ui.Text(x, y, 17, written, fair ? UiColor.White : UiColor.Accent, align);

    }

}
