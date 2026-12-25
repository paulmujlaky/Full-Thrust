using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Numbers and choices that are changed on a drawing of what they stand for.
public sealed partial class FlightHud {

    private const double DialRadius = 36;

    private const double TileSize = 92;
    private const double TileGap = 14;

    private const int CurveSteps = 24;

    // How far a dial is turned by the mouse, which may be anywhere round it.
    private double Turned(double x, double y) {

        var angle = (Math.Atan2(Cursor.Y - y, Cursor.X - x) * 180 / Math.PI - 135 + 720) % 360;

        return angle > 315 ? 0 : Math.Min(angle / 270, 1);

    }

    // The arrow keys' change to a number, if it is the chosen one.
    private double? Nudged(bool chosen, double now, in Limits limits) => chosen && _nudge != 0 ? limits.From(now, limits.Next(now, _nudge)) : null;

    // Whether the mouse takes hold of something, and whether it has it.
    private bool Grab(int index, double x, double y, double width, double height, double at = 0, double now = 0) {

        if (Clicked(x, y, width, height)) {

            (_grabbed, _grabbedAt, _grabbedFrom) = (index, at, now);

        }

        return _grabbed == index;

    }

    // Like the throttle's arc in flight, with the value inside and its unit under it.
    private double? Dial(double x, double y, string label, double now, in Limits limits, string unit, string format = "N0", string? zero = null) {

        var (left, top, wide, high) = (x - DialRadius - 10, y - DialRadius - 8, DialRadius * 2 + 20, DialRadius * 2 + 36);
        var (index, chosen) = Item(left, top, wide, high);
        var color = Tint(chosen);
        var share = limits.Share(now);

        Arc(x, y, DialRadius, 135, 405, 2.4, UiColor.White.Fade(0.25));
        Arc(x, y, DialRadius, 135, 135 + 270 * share, 2.4, color);

        var angle = (135 + 270 * share) * Math.PI / 180;

        _ui.Circle(x + Math.Cos(angle) * DialRadius, y + Math.Sin(angle) * DialRadius, chosen ? 5.5 : 4, chosen ? UiColor.Accent : UiColor.White);

        Span<char> text = stackalloc char[24];

        var word = now <= 0 && zero is not null;

        _ui.Text(x, y + 6, word ? 15 : 18, Written(text, now, "", format, zero), color, UiAlign.Middle);

        if (!word) {

            _ui.Text(x, y + 23, 13, unit, UiColor.White.Fade(0.6), UiAlign.Middle);

        }

        _ui.Text(x, y + DialRadius + 17, 14, label, UiColor.White.Fade(chosen ? 0.85 : 0.5), UiAlign.Middle);

        // By its rim: a click on the number or the name only picks it.
        var rim = Math.Sqrt((Cursor.X - x) * (Cursor.X - x) + (Cursor.Y - y) * (Cursor.Y - y)) > DialRadius * 0.6 || _grabbed == index;

        return rim && Grab(index, left, top, wide, DialRadius * 1.8 + 8) ? limits.From(now, limits.At(Turned(x, y))) : Nudged(chosen, now, limits);

    }

    // A width with a line under it, pulled wider or narrower by either end. `half` is as drawn; what it says stands under it, or to the right of a drawing in the way.
    private double? Width(double x, double y, double half, double now, in Limits limits, string text, double beside = 0) {

        var reach = Math.Max(half, 20) + 14;
        var wide = beside > 0 ? reach + beside + 80 : reach * 2;
        var (index, chosen) = Item(x - reach, y - 14, wide, beside > 0 ? 28 : 42);
        var color = UiColor.White.Fade(chosen ? 1 : 0.5);

        _ui.Line(x - half, y, x + half, y, 1.2, color);

        foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

            _ui.Line(x + side * half, y - 5, x + side * half, y + 5, 1.2, color);

            if (chosen) {

                _ui.Circle(x + side * half, y, 4.5, UiColor.Accent);

            }

        }

        if (beside > 0) {

            _ui.Line(x + half + 6, y, x + beside, y, 1, color.Fade(0.5));
            _ui.Text(x + beside + 8, y + 6, 16, text, Tint(chosen));

        } else {

            _ui.Text(x, y + 22, 16, text, Tint(chosen), UiAlign.Middle);

        }

        var off = Math.Max(Math.Abs(Cursor.X - x), 1);

        return Grab(index, x - reach, y - 14, wide, beside > 0 ? 28 : 42, Math.Max(off, 6), now) ? limits.From(now, limits.Settle(_grabbedFrom * off / _grabbedAt)) : Nudged(chosen, now, limits);

    }

    // A tank that is filled further or less far.
    private double? Level(double x, double y, double width, double height, double now, in Limits limits, string unit, string format) {

        var (index, chosen) = Item(x - 10, y - 10, width + 100, height + 20);
        var level = y + height - 4 - (height - 8) * limits.Share(now);

        _ui.Frame(x, y, width, height, 12, 1.4, Tint(chosen));
        _ui.Rect(x + 5, level, width - 10, y + height - 5 - level, UiColor.White.Fade(chosen ? 0.9 : 0.55), 4);
        _ui.Line(x - 4, level, x + width + 12, level, 1.6, chosen ? UiColor.Accent : UiColor.White.Fade(0.6));

        if (chosen) {

            _ui.Circle(x + width + 12, level, 4.5, UiColor.Accent);

        }

        Span<char> text = stackalloc char[16];

        _ui.Text(x + width + 14, level + 6, 17, Written(text, now, unit, format, null, limits.Room("N0")), Tint(chosen));

        return Grab(index, x - 10, y - 10, width + 34, height + 20) ? limits.From(now, limits.At(Math.Clamp((y + height - 4 - Cursor.Y) / (height - 8), 0, 1))) : Nudged(chosen, now, limits);

    }

    // One whole shared out between two, by how much more there is of the first.
    private double? Split(double x, double y, double width, string first, string second, double now, in Limits limits) {

        const double High = 14;

        var (index, chosen) = Item(x - 8, y - 12, width + 16, High + 42);
        var at = x + width * now / (1 + now);

        _ui.Rect(x, y, at - x - 2, High, UiColor.White.Fade(chosen ? 0.9 : 0.6), 3);
        _ui.Rect(at + 2, y, x + width - at - 2, High, UiColor.White.Fade(chosen ? 0.4 : 0.25), 3);
        _ui.Line(at, y - 5, at, y + High + 5, 2, chosen ? UiColor.Accent : UiColor.White);

        Span<char> text = stackalloc char[16];

        _ui.Text(x, y + High + 20, 14, first, UiColor.White.Fade(0.6));
        _ui.Text(x + width, y + High + 20, 14, second, UiColor.White.Fade(0.6), UiAlign.Right);
        _ui.Text(x + width / 2, y + High + 20, 16, Written(text, now, ": 1", "0.00", null), Tint(chosen), UiAlign.Middle);

        var share = Math.Clamp((Cursor.X - x) / width, 0.01, 0.99);

        return Grab(index, x - 8, y - 10, width + 16, High + 18) ? limits.From(now, limits.Settle(share / (1 - share))) : Nudged(chosen, now, limits);

    }

    // A height over the ground on a drawing, pulled away from `x` by a side of the orbit it belongs to.
    private double? Point(double x, double y, int side, string label, double now, in Limits limits) {

        const double Room = 120;

        var left = side < 0 ? x - Room : x - 14;
        var (index, chosen) = Item(left, y - 26, Room + 14, 52);

        _ui.Circle(x, y, chosen ? 6 : 4.5, chosen ? UiColor.Accent : UiColor.White);

        Span<char> text = stackalloc char[16];

        var align = side < 0 ? UiAlign.Right : UiAlign.Left;

        _ui.Text(x + side * 16, y - 3, 14, label, UiColor.White.Fade(chosen ? 0.85 : 0.5), align);
        _ui.Text(x + side * 16, y + 15, 16, Written(text, now, "km", "N0", null, limits.Room("N0")), Tint(chosen), align);

        if (!Grab(index, left, y - 26, Room + 14, 52, Cursor.X, now)) {

            return Nudged(chosen, now, limits);

        }

        // A few hundred pixels go all the way.
        return limits.From(now, limits.At(limits.Share(_grabbedFrom) + (Cursor.X - _grabbedAt) * side / 300));

    }

    // Pictures side by side, of which one holds. Returns the one it was changed to.
    private int? Tiles(double x, double y, IReadOnlyList<(string Picture, string Name)> tiles, int now) {

        var (_, chosen) = Item(x, y, tiles.Count * (TileSize + TileGap) - TileGap, TileSize + 26);
        int? next = chosen && _nudge != 0 && now + Math.Sign(_nudge) is var beside && beside >= 0 && beside < tiles.Count ? beside : null;

        for (var i = 0; i < tiles.Count; i++) {

            var left = x + i * (TileSize + TileGap);
            var color = UiColor.White.Fade(i == now ? 1 : chosen ? 0.5 : 0.4);

            _ui.Frame(left, y, TileSize, TileSize, 8, i == now ? 1.8 : 1.1, i == now && chosen ? UiColor.Accent : color.Fade(0.7));
            Picture(tiles[i].Picture, left + TileSize / 2, y + TileSize / 2, color);
            _ui.Text(left + TileSize / 2, y + TileSize + 20, 14, tiles[i].Name, color, UiAlign.Middle);

            if (i != now && Clicked(left - TileGap / 2, y, TileSize + TileGap, TileSize + 26)) {

                next = i;

            }

        }

        return next;

    }

    // How a stage ends, in a few lines about a middle.
    private void Picture(string ending, double x, double y, UiColor color) {

        const double Line = 1.5;

        void Rocket(double middle, double foot, bool legs) {

            _ui.Frame(middle - 4, foot - 34, 8, 32, 3, Line, color);

            foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

                if (legs) {

                    _ui.Line(middle + side * 4, foot - 10, middle + side * 12, foot, Line, color);

                }

            }

        }

        void Waves(double height, double from, double to) {

            for (var i = 0; i <= CurveSteps; i++) {

                var share = i / (double)CurveSteps;

                _points[i] = new float2((float)(x + from + (to - from) * share), (float)(y + height + Math.Sin(share * (to - from) / 5.5) * 2));

            }

            _ui.Polyline(_points.AsSpan(0, CurveSteps + 1), Line, color);

        }

        void Bow(double centerY, double radius, double from, double to, double dash = 0) {

            for (var i = 0; i <= CurveSteps; i++) {

                var angle = (from + (to - from) * i / CurveSteps) * Math.PI / 180;

                _points[i] = new float2((float)(x + Math.Cos(angle) * radius), (float)(y + centerY + Math.Sin(angle) * radius));

            }

            _ui.Polyline(_points.AsSpan(0, CurveSteps + 1), Line, color, dash: dash, gap: dash);

        }

        switch (ending) {

            case Endings.Tower:

                _ui.Frame(x - 24, y - 32, 9, 60, 1, Line, color);
                _ui.Line(x - 15, y - 13, x + 16, y - 13, 2.6, color);
                Rocket(x + 7, y + 14, legs: false);
                _ui.Line(x - 32, y + 28, x + 32, y + 28, Line, color);

                break;

            case Endings.Pad:

                Rocket(x, y + 22, legs: true);
                _ui.Line(x - 30, y + 24, x + 30, y + 24, Line, color);

                break;

            case Endings.Ship:

                Rocket(x, y + 12, legs: true);
                _ui.Polyline([At(-30, 14), At(30, 14), At(24, 24), At(-24, 24)], Line, color, closed: true);
                Waves(29, -36, 36);

                break;

            case Endings.Sea:

                Rocket(x, y + 14, legs: false);
                Waves(16, -36, 36);
                Waves(24, -28, 28);

                break;

            case Endings.Stay:

                Bow(62, 44, 215, 325);
                Bow(62, 74, 230, 310, 5);
                _ui.Circle(x, y - 12, 4, color);

                break;

            // Down through the air in a streak.
            default:

                Bow(62, 44, 215, 325);
                _ui.Line(x - 26, y - 26, x + 4, y + 4, Line, color, 7, 4);
                _ui.Line(x - 14, y - 30, x + 8, y - 6, Line, color.Fade(0.6), 5, 5);
                _ui.Line(x - 30, y - 12, x - 6, y + 8, Line, color.Fade(0.6), 5, 5);
                _ui.Circle(x + 7, y + 7, 3.4, color);

                break;

        }

        float2 At(double across, double down) => new((float)(x + across), (float)(y + down));

    }

}
