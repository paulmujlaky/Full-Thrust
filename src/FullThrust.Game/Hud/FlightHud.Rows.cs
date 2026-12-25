using System.Diagnostics;
using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Choices one under the other, each changed with the arrow keys or the mouse, and the places they belong to.
public sealed partial class FlightHud {

    private const double RowHeight = 36;
    private const double RowsWidth = 380;

    // From a row's left edge: where its value's arrows and its scale are.
    private const double ArrowLeft = 158;
    private const double ArrowRight = 372;
    private const double TrackLeft = 158;
    private const double TrackWidth = 116;

    // Real seconds an arrow is held until it repeats, from one repeat to the next, and until it hurries.
    private const double RepeatAfter = 0.35;
    private const double RepeatEvery = 0.06;
    private const double RushAfter = 1.6;
    private const int Rush = 5;

    private const int LongestName = 28;

    private double _rowsX;
    private double _rowsY;

    // Rows drawn so far this frame, how many there were in the last, and the one chosen.
    private int _rows;
    private int _rowCount;
    private int _row;

    // Whether the arrow keys work the rows rather than the places beside them.
    private bool _inRows;

    // How far the arrow keys change the chosen row this frame.
    private int _nudge;

    // The row whose scale the mouse has hold of, or -1; and what is held down, for how long.
    private int _dragged = -1;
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

    private void BeginRows(double x, double y) {

        (_rowsX, _rowsY) = (x, y);
        _rowCount = _rows;
        _rows = 0;

        if (!_input.IsDown(GlfwMouseButton.Left)) {

            _dragged = -1;

        }

        if (_inRows && _rowCount > 0) {

            _row = Math.Clamp(_row + (Pressed(GlfwKey.Down) ? 1 : 0) - (Pressed(GlfwKey.Up) ? 1 : 0), 0, _rowCount - 1);

        }

        _nudge = _inRows ? Repeated((int)GlfwKey.Right, Pressed(GlfwKey.Right), _input.IsDown(GlfwKey.Right)) - Repeated((int)GlfwKey.Left, Pressed(GlfwKey.Left), _input.IsDown(GlfwKey.Left)) : 0;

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

    private (int Index, double Y, bool Chosen, UiColor Color) NextRow(string label) {

        var index = _rows++;
        var y = _rowsY + index * RowHeight;

        if (_dragged < 0 && (Over(_rowsX - 10, y - 24, RowsWidth + 20, RowHeight) && _input.MouseDelta != double2.Zero || Clicked(_rowsX - 10, y - 24, RowsWidth + 20, RowHeight))) {

            _inRows = true;
            _row = index;

        }

        var chosen = _inRows && _row == index;
        var color = chosen ? UiColor.White : UiColor.White.Fade(0.6);

        _ui.Text(_rowsX, y, 17, label, color);

        return (index, y, chosen, color);

    }

    // A value out of a few. Returns the one it was changed to.
    private int? Choose(string label, IReadOnlyList<string> names, int now) {

        var (index, y, chosen, color) = NextRow(label);
        var middle = _rowsX + (ArrowLeft + ArrowRight) / 2;
        var change = chosen ? _nudge : 0;

        _ui.Text(middle, y, 17, now >= 0 && now < names.Count ? names[now] : "", color, UiAlign.Middle);

        if (names.Count < 2) {

            return null;

        }

        if (chosen) {

            Chevron(_rowsX + ArrowLeft, y - 6, -1, color);
            Chevron(_rowsX + ArrowRight, y - 6, 1, color);

        }

        change += Push(index * 2, _rowsX + ArrowRight - 60, y) - Push(index * 2 + 1, _rowsX + ArrowLeft - 14, y);

        return change == 0 ? null : ((now + Math.Sign(change)) % names.Count + names.Count) % names.Count;

    }

    // Whether the mouse works an arrow, at first and for as long as it stays on it.
    private int Push(int id, double x, double y) => Repeated(1000 + id, Clicked(x, y - 24, 74, RowHeight), _input.IsDown(GlfwMouseButton.Left) && Over(x, y - 24, 74, RowHeight));

    private bool? Switch(string label, bool on) => Choose(label, OnOff, on ? 1 : 0) is { } now ? now == 1 : null;

    private static readonly string[] OnOff = ["No", "Yes"];

    // A number between two others; `ratio` spreads its scale by how many times bigger rather than by how much, with steps to match. Returns what it was changed to.
    private double? Slide(string label, double now, double least, double most, double step, string unit, string format = "N0", bool ratio = false, string? zero = null) {

        var (index, y, chosen, color) = NextRow(label);
        var x = _rowsX + TrackLeft;
        var line = y - 6;
        var share = Math.Clamp(ratio ? Math.Log(Math.Max(now, least) / least) / Math.Log(most / least) : (now - least) / (most - least), 0, 1);

        _ui.Line(x, line, x + TrackWidth, line, 1.4, UiColor.White.Fade(chosen ? 0.45 : 0.25));
        _ui.Circle(x + TrackWidth * share, line, chosen ? 5 : 3.6, chosen ? UiColor.Accent : color);

        Span<char> text = stackalloc char[32];

        if (now <= 0 && zero is not null) {

            _ui.Text(_rowsX + ArrowRight, y, 17, zero, color, UiAlign.Right);

        } else {

            now.TryFormat(text, out var length, format, CultureInfo.InvariantCulture);

            if (unit.Length > 0) {

                if (unit is not ("%" or "°")) {

                    text[length++] = ' ';

                }

                unit.CopyTo(text[length..]);
                length += unit.Length;

            }

            _ui.Text(_rowsX + ArrowRight, y, 17, text[..length], color, UiAlign.Right);

        }

        if (Clicked(x - 8, y - 24, TrackWidth + 16, RowHeight)) {

            _dragged = index;

        }

        double next;

        if (_dragged == index) {

            var at = Math.Clamp((Cursor.X - x) / TrackWidth, 0, 1);

            next = ratio ? least * Math.Pow(most / least, at) : least + (most - least) * at;
            next = Snap(next, ratio ? Fine(next) : step);

        } else if (chosen && _nudge != 0) {

            var by = ratio ? Fine(_nudge > 0 ? now : now * 0.999) : step;

            next = _nudge > 0 ? Math.Floor(now / by + 1e-6) * by + by * _nudge : Math.Ceiling(now / by - 1e-6) * by + by * _nudge;

        } else {

            return null;

        }

        next = Math.Clamp(next, least, most);

        return Math.Abs(next - now) < step * 1e-6 ? null : next;

    }

    private static double Snap(double value, double step) => Math.Round(value / step) * step;

    // A round step of a few hundredths of a value.
    private static double Fine(double value) => Math.Pow(10, Math.Floor(Math.Log10(Math.Max(value, 1e-9)))) / 20;

    // Leads somewhere else.
    private bool Open(string label) {

        var (_, y, chosen, color) = NextRow(label);

        Chevron(_rowsX + ArrowRight, y - 6, 1, color);

        return chosen && Pressed(GlfwKey.Enter) || Clicked(_rowsX - 10, y - 24, RowsWidth + 20, RowHeight);

    }

    // Moves among the places of a page and in and out of their rows. Returns whether the page is to be left.
    private bool Walk(ref int place, int count) {

        if (_typing is not null) {

            return false;

        }

        if (_inRows) {

            _inRows = !Pressed(GlfwKey.Escape) && !Pressed(GlfwKey.Tab);

            return false;

        }

        var next = Math.Clamp(place + (Pressed(GlfwKey.Down) ? 1 : 0) - (Pressed(GlfwKey.Up) ? 1 : 0), 0, Math.Max(count - 1, 0));

        if (next != place) {

            (place, _row) = (next, 0);

        }

        if (Pressed(GlfwKey.Enter) || Pressed(GlfwKey.Right) || Pressed(GlfwKey.Tab)) {

            (_inRows, _row, _nudge) = (true, 0, 0);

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

            _ui.Text(x, y, 26, name, UiColor.White);

            return null;

        }

        if (_input.WasPressed(GlfwKey.Backspace) && typing.Length > 0) {

            typing = typing[..^1];

        }

        typing += _input.Typed;
        _typing = typing = typing.Length > LongestName ? typing[..LongestName] : typing;

        var width = _ui.Text(x, y, 26, typing, UiColor.White);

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
