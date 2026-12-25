using System.Diagnostics;
using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The things on a page that can be changed. Up and down go from one to the next in the order they are drawn, left and right change them, and the mouse does either.
public sealed partial class FlightHud {

    // Pixels between names side by side, the most they may take up together, and between a word and its arrows.
    private const double TabGap = 26;
    private const double TabsWidth = 460;
    private const double ArrowGap = 14;

    // Real seconds an arrow is held until it repeats, from one repeat to the next, and until it hurries.
    private const double RepeatAfter = 0.35;
    private const double RepeatEvery = 0.06;
    private const double RushAfter = 1.6;
    private const int Rush = 5;

    private const int LongestName = 28;

    // The numbers something can be set to. By ratio, its scale spreads by how many times bigger rather than by how much, and its steps grow along.
    private readonly record struct Limits(double Least, double Most, double Step, bool Ratio = false) {

        public double Share(double value) => Math.Clamp(Ratio ? Math.Log(Math.Max(value, Least) / Least) / Math.Log(Most / Least) : (value - Least) / (Most - Least), 0, 1);

        public double At(double share) => Settle(Ratio ? Least * Math.Pow(Most / Least, share) : Least + (Most - Least) * share);

        public double Settle(double value) {

            var by = Ratio ? Fine(value) : Step;

            return Math.Clamp(Math.Round(value / by) * by, Least, Most);

        }

        // So many steps on, from wherever it is.
        public double Next(double value, int steps) {

            var by = Ratio ? Fine(steps > 0 ? value : value * 0.999) : Step;

            return Math.Clamp(steps > 0 ? Math.Floor(value / by + 1e-6) * by + by * steps : Math.Ceiling(value / by - 1e-6) * by + by * steps, Least, Most);

        }

        // Characters its longest number takes.
        public int Room(string format) => Most.ToString(format, CultureInfo.InvariantCulture).Length;

        // What it was changed to, or null for as good as nothing.
        public double? From(double now, double next) => Math.Abs(next - now) < Step * 1e-6 ? null : next;

        // A round step of a few hundredths of a value.
        private static double Fine(double value) => Math.Pow(10, Math.Floor(Math.Log10(Math.Max(value, 1e-9)))) / 20;

    }

    // Drawn so far this frame, how many there were in the last, and the one chosen.
    private int _items;
    private int _itemCount;
    private int _item;

    // Whether the arrow keys work these rather than the places beside them.
    private bool _inside;

    // How far the arrow keys change the chosen one this frame.
    private int _nudge;

    // The one the mouse has hold of, or -1, with where it was taken and what it was then; and what is held down, for how long.
    private int _grabbed = -1;
    private double _grabbedAt;
    private double _grabbedFrom;
    private int _held;
    private double _heldFor;
    private double _repeatAt;

    // Real seconds since the last frame.
    private double _seconds;
    private long _stamp;

    // The name being written, or null.
    private string? _typing;

    // A name was being written when the frame began, so its keys mean nothing else.
    private bool _wrote;

    private void Tick() {

        var now = Stopwatch.GetTimestamp();

        _seconds = _stamp == 0 ? 0 : Math.Min(Stopwatch.GetElapsedTime(_stamp, now).TotalSeconds, 0.1);
        _stamp = now;
        _wrote = _typing is not null;

    }

    private void BeginItems() {

        _itemCount = _items;
        _items = 0;

        if (!_input.IsDown(GlfwMouseButton.Left)) {

            _grabbed = -1;

        }

        if (_inside && _itemCount > 0) {

            _item = Math.Clamp(_item + (Pressed(GlfwKey.Down) ? 1 : 0) - (Pressed(GlfwKey.Up) ? 1 : 0), 0, _itemCount - 1);

        }

        _nudge = _inside ? Repeated((int)GlfwKey.Right, Pressed(GlfwKey.Right), _input.IsDown(GlfwKey.Right)) - Repeated((int)GlfwKey.Left, Pressed(GlfwKey.Left), _input.IsDown(GlfwKey.Left)) : 0;

    }

    // How often something held down counts this frame.
    private int Repeated(int id, bool struck, bool down) {

        if (struck) {

            (_held, _heldFor, _repeatAt) = (id, 0, RepeatAfter);

            return 1;

        }

        if (_held != id) {

            return 0;

        }

        if (!down) {

            _held = 0;

            return 0;

        }

        _heldFor += _seconds;

        if (_heldFor < _repeatAt) {

            return 0;

        }

        _repeatAt += RepeatEvery;

        return _heldFor > RushAfter ? Rush : 1;

    }

    // The next thing that can be changed, and where the mouse finds it.
    private (int Index, bool Chosen) Item(double x, double y, double width, double height) {

        var index = _items++;

        if (_grabbed < 0 && (Over(x, y, width, height) && _input.MouseDelta != double2.Zero || Clicked(x, y, width, height))) {

            (_inside, _item) = (true, index);

        }

        return (index, _inside && _item == index);

    }

    private static UiColor Tint(bool chosen) => UiColor.White.Fade(chosen ? 1 : 0.7);

    private void Caption(double x, double y, string text, UiAlign align = UiAlign.Left) => _ui.Text(x, y, 14, Named(text), UiColor.White.Fade(0.5), align);

    // Digits in a name stay part of it rather than being set as a number.
    private static string Named(string name) => name.Replace(' ', GlyphAtlas.Joint);

    // One out of a few side by side, or one at a time if they would take up too much. Returns the one it was changed to.
    private int? Tabs(double x, double y, IReadOnlyList<string> names, int now) {

        var width = names.Sum(n => _ui.Measure(17, n) + TabGap) - TabGap;

        if (names.Count < 2) {

            _ui.Text(x, y, 17, names.Count > 0 ? Named(names[0]) : "", Tint(false));

            return null;

        }

        if (width > TabsWidth) {

            var pen = x - ArrowGap;

            return Word(ref pen, y, names, now);

        }

        var (_, chosen) = Item(x - 10, y - 22, width + 20, 34);
        int? next = chosen && _nudge != 0 && now + Math.Sign(_nudge) is var beside && beside >= 0 && beside < names.Count ? beside : null;

        for (var i = 0; i < names.Count; i++) {

            var length = _ui.Measure(17, names[i]);

            _ui.Text(x, y, 17, Named(names[i]), i == now ? Tint(chosen) : UiColor.White.Fade(chosen ? 0.55 : 0.4));

            if (i == now) {

                _ui.Line(x, y + 8, x + length, y + 8, 2, chosen ? UiColor.Accent : UiColor.White.Fade(0.7));

            }

            if (Clicked(x - TabGap / 2, y - 22, length + TabGap, 34) && i != now) {

                next = i;

            }

            x += length + TabGap;

        }

        return next;

    }

    // Words of a sentence that stay as they are; `x` moves on past them, as past those that can be changed.
    private void Say(ref double x, double y, string text) => x += _ui.Text(x, y, 17, text, UiColor.White.Fade(0.5)) + 5;

    // A word that stands for one out of a few, which come round again.
    private int? Word(ref double x, double y, IReadOnlyList<string> names, int now) {

        var change = Word(ref x, y, now >= 0 && now < names.Count ? Named(names[now]) : "");

        return change == 0 || names.Count < 2 ? null : ((now + Math.Sign(change)) % names.Count + names.Count) % names.Count;

    }

    private double? Word(ref double x, double y, double now, in Limits limits, string unit = "", string format = "N0", string? zero = null) {

        Span<char> text = stackalloc char[32];

        var change = Word(ref x, y, Written(text, now, unit, format, zero, limits.Room(format)));

        return change == 0 ? null : limits.From(now, limits.Next(now, change));

    }

    // Underlined, and between arrows once chosen. Returns how many steps it is changed by.
    private int Word(ref double x, double y, ReadOnlySpan<char> text) {

        var width = _ui.Measure(17, text) + ArrowGap * 2;
        var (index, chosen) = Item(x, y - 22, width, 34);
        var left = x;

        _ui.Text(x + ArrowGap, y, 17, text, Tint(chosen));
        _ui.Line(x + ArrowGap, y + 7, x + width - ArrowGap, y + 7, chosen ? 1.8 : 1.2, chosen ? UiColor.Accent : UiColor.White.Fade(0.3));

        if (chosen) {

            Chevron(x + 4, y - 6, -1, UiColor.White);
            Chevron(x + width - 4, y - 6, 1, UiColor.White);

        }

        x += width;

        return (chosen ? _nudge : 0) + Push(index * 2, left + width / 2, y, width / 2) - Push(index * 2 + 1, left, y, width / 2);

    }

    // Whether the mouse works an arrow, at first and for as long as it stays on it.
    private int Push(int id, double x, double y, double width) => Repeated(1000 + id, Clicked(x, y - 22, width, 34), _input.IsDown(GlfwMouseButton.Left) && Over(x, y - 22, width, 34));

    // Something that is there or is not. Returns whether it is to be, once that changes.
    private bool? Chip(ref double x, double y, string name, bool on) {

        var width = _ui.Measure(16, name) + 44;
        var (_, chosen) = Item(x, y - 22, width, 32);
        var struck = chosen && (Pressed(GlfwKey.Left) || Pressed(GlfwKey.Right) || Pressed(GlfwKey.Enter)) || Clicked(x, y - 22, width, 32);

        _ui.Frame(x, y - 22, width, 32, 16, chosen ? 1.8 : 1.2, chosen ? UiColor.Accent : UiColor.White.Fade(on ? 0.7 : 0.35));

        if (on) {

            _ui.Circle(x + 18, y - 6, 5, UiColor.White);

        } else {

            _ui.Ring(x + 18, y - 6, 4.4, 1.3, UiColor.White.Fade(0.5));

        }

        _ui.Text(x + 30, y, 16, name, UiColor.White.Fade(on ? 1 : 0.55));
        x += width + 14;

        return struck ? !on : null;

    }

    // A number and its unit, which stays where it is as long as there is room for the digits.
    private static ReadOnlySpan<char> Written(Span<char> text, double value, string unit, string format, string? zero, int room = 0) {

        if (value <= 0 && zero is not null) {

            return zero;

        }

        value.TryFormat(text, out var length, format, CultureInfo.InvariantCulture);

        if (length < room) {

            text[..length].CopyTo(text[(room - length)..]);
            text[..(room - length)].Fill(GlyphAtlas.Blank);
            length = room;

        }

        if (unit.Length > 0) {

            if (unit is not ("%" or "°")) {

                text[length++] = ' ';

            }

            unit.CopyTo(text[length..]);
            length += unit.Length;

        }

        return text[..length];

    }

    // Moves among the places of a page and in and out of what can be changed there. Returns whether the page is to be left.
    private bool Walk(ref int place, int count) {

        if (_typing is not null) {

            return false;

        }

        if (_inside) {

            _inside = !Pressed(GlfwKey.Escape) && !Pressed(GlfwKey.Tab);

            return false;

        }

        var next = Math.Clamp(place + (Pressed(GlfwKey.Down) ? 1 : 0) - (Pressed(GlfwKey.Up) ? 1 : 0), 0, Math.Max(count - 1, 0));

        if (next != place) {

            (place, _item) = (next, 0);

        }

        if (_items > 0 && (Pressed(GlfwKey.Enter) || Pressed(GlfwKey.Right) || Pressed(GlfwKey.Tab))) {

            (_inside, _item, _nudge) = (true, 0, 0);

        }

        return Pressed(GlfwKey.Escape);

    }

    // One place: a dot and its name, or a plus for one yet to be made. Returns whether it was clicked.
    private bool Place(double x, double y, double width, string name, ReadOnlySpan<char> detail, bool chosen, bool add = false, bool wrong = false) {

        var color = chosen ? UiColor.White : UiColor.White.Fade(add ? 0.45 : 0.6);
        var mark = chosen ? UiColor.Accent : color;

        if (add) {

            _ui.Line(x - 4.5, y - 6, x + 4.5, y - 6, 1.6, mark);
            _ui.Line(x, y - 10.5, x, y - 1.5, 1.6, mark);

        } else {

            _ui.Circle(x, y - 6, chosen ? 6 : 4, mark);

        }

        _ui.Text(x + 22, y, 17, name, color);

        if (!detail.IsEmpty) {

            _ui.Text(x + width, y, 16, detail, wrong ? UiColor.Accent : color, UiAlign.Right);

        }

        return Clicked(x - 14, y - 22, width + 24, 32);

    }

    // The page's name, which can be written over. Returns the new one once it is done.
    private string? Heading(double x, double y, string name) {

        if (_typing is not { } typing) {

            _ui.Text(x, y, 26, Named(name), UiColor.White);

            return null;

        }

        if (_input.WasPressed(GlfwKey.Backspace) && typing.Length > 0) {

            typing = typing[..^1];

        }

        typing += _input.Typed;
        _typing = typing = typing.Length > LongestName ? typing[..LongestName] : typing;

        var width = _ui.Text(x, y, 26, Named(typing), UiColor.White);

        _ui.Line(x + width + 3, y - 21, x + width + 3, y + 4, 1.6, UiColor.Accent);

        if (_input.WasPressed(GlfwKey.Escape)) {

            _typing = null;

        } else if (_input.WasPressed(GlfwKey.Enter)) {

            _typing = null;

            return typing.Trim() is { Length: > 0 } done && done != name ? done : null;

        }

        return null;

    }

}
