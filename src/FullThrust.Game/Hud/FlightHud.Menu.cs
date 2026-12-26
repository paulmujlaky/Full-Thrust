using System.Diagnostics;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Game.Flight;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// What every page away from the flight is made of. All are laid out alike: the title at the top left, the way back at the bottom left, and the one thing to do next at the bottom right.
public sealed partial class FlightHud {

    private const double Edge = 70;
    private const double TitleBase = 104;
    private const double RowsTop = 150;

    private const double RowHeight = 66;
    private const double RowWidth = 560;
    private const double RowLabel = 190;
    private const double OptionHeight = 44;

    // Room for a value at the end of a row, after its slider.
    private const double ValueRoom = 96;

    private const double ButtonHeight = 64;
    private const double ButtonWidth = 250;
    private const double FootGap = 60;

    // Seconds a page takes to come up and most of a small movement takes, and how far a page rises as it comes.
    private const double PageTime = 0.24;
    private const double LeaveTime = 0.1;
    private const double EaseTime = 0.07;
    private const double PageRise = 10;

    // Values a slider goes through; one with a ratio takes equal strides by share rather than by amount.
    private readonly record struct Limits(double Least, double Most, double Step, bool Ratio = false) {

        public double Share(double value) => Math.Clamp(Ratio ? Math.Log(Math.Max(value, Least) / Least) / Math.Log(Most / Least) : (value - Least) / (Most - Least), 0, 1);

        public double At(double share) => Settle(Ratio ? Least * Math.Pow(Most / Least, Math.Clamp(share, 0, 1)) : Least + (Most - Least) * Math.Clamp(share, 0, 1));

        public double Next(double value, int steps) => Ratio ? Settle(value * Math.Pow(1.05, steps) + Math.Sign(steps) * Step) : Settle(value + steps * Step);

        private double Settle(double value) {

            // Two figures are enough of a large number.
            var step = Ratio ? Math.Max(Step, Math.Pow(10, Math.Floor(Math.Log10(Math.Max(value, 1e-6))) - 1)) : Step;

            return Math.Clamp(Math.Round(Math.Round(value / step) * step, 3), Least, Most);

        }

    }

    private readonly Dictionary<(string What, int Which), double> _eased = [];

    private (GameScreen Screen, HangarPage Page) _shown;
    private double _age;
    private double _step;
    private long _stamp;

    // What is done once the page has gone, where that leads, how far gone it is, and the screen before this one.
    private Action? _then;
    private (GameScreen Screen, HangarPage Page) _ahead;
    private double _gone;
    private GameScreen _from;

    // The buttons at the foot stay while only what is over them changes.
    private bool _footStays;

    // The slider that is held, with where it has been pulled to, and the row whose choices are open.
    private (string What, int Which)? _held;
    private double _pulled;
    private string? _open;

    private double _row;

    // How dark the picture is behind the interface: all of it, its left side and its foot.
    public float3 Veil { get; private set; }

    private float3 _veil;

    // The mouse wheel turns something of the interface rather than the camera.
    public bool TakesScroll { get; private set; }

    private double Bottom => _ui.Height - FootGap;

    private void BeginPage() {

        var now = Stopwatch.GetTimestamp();

        _step = _stamp == 0 ? 0 : Math.Min(Stopwatch.GetElapsedTime(_stamp, now).TotalSeconds, 0.05);
        _stamp = now;

        var page = (_session.Screen, _session.Screen == GameScreen.Hangar ? _session.Page : default);

        if (page != _shown) {

            var glow = _eased.GetValueOrDefault(("primary", 0));

            (_from, _shown, _age, _gone, _then, _held, _open) = (_shown.Screen, page, 0, 0, null, null, null);
            _eased.Clear();
            _footStays &= page == _ahead;

            if (_footStays) {

                _eased[("primary", 0)] = glow;

            }

        }

        _age += _step;
        _gone += _then is null ? -_gone : _step / LeaveTime;
        TakesScroll = false;

        var (screen, next) = _then is null ? page : _ahead;

        // It darkens for the page that comes while this one goes.
        var wanted = screen switch {

            GameScreen.Flight => new float3(0, 0, _session.HudVisible ? 0.8f : 0),
            GameScreen.Hangar => next switch {

                HangarPage.Home => new float3(0, 0.7f, 0),
                HangarPage.Ready => new float3(0, 0.9f, 0),
                _ => new float3(0.94f, 0, 0),

            },
            GameScreen.Pause or GameScreen.Settings or GameScreen.Lost => new float3(0.3f, 0.88f, 0),
            GameScreen.Keys or GameScreen.Summary => new float3(0.88f, 0, 0),
            GameScreen.Loading => _veil,
            _ => default,

        };

        // Slower between the film and the pad, so that the camera's way there is to be seen.
        var pace = screen == GameScreen.Hangar && _session.FilmShare > 0 ? 0.5 : 0.1;

        _veil += (wanted - _veil) * (float)(1 - Math.Exp(-_step / pace));
        Veil = new float3(1 - (1 - _veil.X) * (float)(1 - _session.Dip), _veil.Y, _veil.Z);

    }

    // Everything drawn after this comes up with the page, and goes with it.
    private void Rise() {

        var share = Smooth(_age / PageTime);

        _ui.Opacity = share * (1 - Smooth(_gone));
        _ui.Down = (float)((1 - share) * PageRise);

    }

    private void Leave(HangarPage page) => Leave(() => _session.Page = page, GameScreen.Hangar, page);

    private void Leave(GameScreen screen) => Leave(() => _session.Screen = screen, screen, screen == GameScreen.Hangar ? _session.Page : default);

    // Behind the loading screen, which closes over the picture as it is.
    private void Leave(Action then) => Leave(then, _shown.Screen, _shown.Page);

    private void Leave(Action then, GameScreen screen, HangarPage page) {

        if (_then is not null) {

            return;

        }

        (_then, _ahead, _gone) = (then, (screen, page), 0);
        _footStays = HasFoot(_shown) && HasFoot(_ahead) && _shown != _ahead;

    }

    private static bool HasFoot((GameScreen Screen, HangarPage Page) place) => place.Screen == GameScreen.Hangar && place.Page is HangarPage.Rocket or HangarPage.Mission or HangarPage.Ready;

    // Last of all in a frame, so that a page never comes up half drawn.
    private void Go() {

        if (_gone >= 1 && _then is { } then) {

            _then = null;
            then();

        }

    }

    private static double Smooth(double share) {

        share = Math.Clamp(share, 0, 1);

        return share * share * (3 - 2 * share);

    }

    // Follows a value softly from frame to frame; it starts out where `from` says, or there already.
    private double Ease(string what, int which, double target, double from = double.NaN, double time = EaseTime) {

        ref var value = ref CollectionsMarshal.GetValueRefOrAddDefault(_eased, (what, which), out var known);

        value = known ? target + (value - target) * Math.Exp(-_step / time) : double.IsNaN(from) ? target : from;

        if (Math.Abs(value - target) < 1e-3) {

            value = target;

        }

        return value;

    }

    private bool Pressed(GlfwKey key) => !_session.Fresh && _then is null && _input.WasPressed(key);

    private void PageTitle(string text) => _ui.Text(Edge, TitleBase, 36, Named(text), UiColor.White);

    // Words that can be clicked, brighter under the mouse.
    private bool Link(double x, double y, int size, string text, int which = 0, bool strong = false) {

        var width = _ui.Measure(size, Named(text));
        var over = Over(x - 12, y - size * 0.35 - 22, width + 24, 44);
        var glow = Ease(text, which, over || strong ? 1 : 0, 0);

        _ui.Text(x, y, size, Named(text), UiColor.White.Fade(0.62 + 0.38 * glow));

        return over && Clicked(x - 12, y - size * 0.35 - 22, width + 24, 44);

    }

    private bool GoBack(string text = "Back") {

        var (opacity, down) = Foot();
        var pressed = Link(Edge, Bottom - ButtonHeight / 2 + 6, 18, text) | Pressed(GlfwKey.Escape);

        _sound = pressed ? "back" : _sound;

        (_ui.Opacity, _ui.Down) = (opacity, down);

        return pressed;

    }

    // Holds the foot still if it stays; returns what to put back.
    private (double Opacity, float Down) Foot() {

        var now = (_ui.Opacity, _ui.Down);

        if (_footStays) {

            (_ui.Opacity, _ui.Down) = (1, 0);

        }

        return now;

    }

    private bool Primary(string text, bool enabled = true) {

        var (opacity, down) = Foot();
        var width = Math.Max(ButtonWidth, _ui.Measure(20, text) + 70);
        var (x, y) = (_ui.Width - Edge - width, Bottom - ButtonHeight);
        var glow = Ease("primary", 0, enabled && Over(x, y, width, ButtonHeight) ? 1 : 0, 0);

        _ui.Rect(x, y, width, ButtonHeight, UiColor.White.Fade(enabled ? 0.9 + 0.1 * glow : 0.3), 8);
        _ui.Text(x + width / 2, y + ButtonHeight / 2 + 7, 20, text, UiColor.Black, UiAlign.Middle);

        var pressed = enabled && (Clicked(x, y, width, ButtonHeight) || Pressed(GlfwKey.Enter));

        _sound = pressed ? "confirm" : _sound;

        (_ui.Opacity, _ui.Down) = (opacity, down);

        return pressed;

    }

    // Text broken into lines no wider than there is room for.
    private void Lines(double x, double y, int size, string text, double width, UiColor color, UiAlign align = UiAlign.Left) {

        var line = "";

        foreach (var word in text.Split(' ')) {

            var longer = line.Length == 0 ? word : line + GlyphAtlas.Joint + word;

            if (line.Length > 0 && _ui.Measure(size, longer) > width) {

                _ui.Text(x, y, size, line, color, align);
                (line, y) = (word, y + size * 1.4);

            } else {

                line = longer;

            }

        }

        _ui.Text(x, y, size, line, color, align);

    }

    // A row of a list: what it is about at the left, with a line over all but the first. Returns the baseline of its words.
    private double Row(string label, double inset = 0) {

        if (_row > RowsTop) {

            _ui.Line(Edge, _row, Edge + RowWidth, _row, 1, UiColor.White.Fade(0.16));

        }

        var y = _row + RowHeight / 2 + 6;

        _ui.Text(Edge + inset, y, 18, label, UiColor.White.Fade(0.62));
        _row += RowHeight;

        return y;

    }

    // Leads somewhere else.
    private bool RowLink(string label, string value) {

        var top = _row;
        var over = Over(Edge, top, RowWidth, RowHeight);
        var glow = Ease(label, 0, over ? 1 : 0, 0);
        var y = Row(label);

        _ui.Text(Edge + RowLabel, y, 18, Named(value), UiColor.White);
        Chevron(Edge + RowWidth - 8 + glow * 4, y - 6, 1, UiColor.White.Fade(0.5 + 0.5 * glow));

        return Clicked(Edge, top, RowWidth, RowHeight);

    }

    // Its slider and its value share the line. `late` waits for the mouse to let go.
    private double? RowSlider(string label, double value, in Limits limits, Func<double, string> say, bool late = false, double inset = 0) {

        var top = _row;
        var y = Row(label, inset);
        var (changed, seen) = Slider(label, 0, Edge + RowLabel, Edge + RowWidth - ValueRoom, top + RowHeight / 2, value, limits, late);

        _ui.Text(Edge + RowWidth, y, 18, say(seen), UiColor.White, UiAlign.Right);

        return changed;

    }

    private int? RowPills(string label, IReadOnlyList<string> names, int now) {

        var top = _row;

        Row(label);

        return Pills(label, Edge + RowLabel, top + RowHeight / 2, names, now);

    }

    // Opens under itself, and closes once something is chosen.
    private int? RowChoice(string label, IReadOnlyList<string> names, int now) {

        var top = _row;
        var open = _open == label;
        var share = Ease(label, 1, open ? 1 : 0);
        var glow = Ease(label, 0, Over(Edge, top, RowWidth, RowHeight) ? 1 : 0, 0);
        var y = Row(label);

        _ui.Text(Edge + RowLabel, y, 18, now >= 0 ? Named(names[now]) : "", UiColor.White);

        Turner(Edge + RowWidth - 6, y - 6, share, glow);

        if (Clicked(Edge, top, RowWidth, RowHeight)) {

            _open = open ? null : label;

        }

        if (share <= 0) {

            return null;

        }

        int? next = null;
        var opacity = _ui.Opacity;

        for (var i = 0; i < names.Count; i++) {

            // Each one slides out from under the row above it.
            var middle = _row + (i + 0.35) * OptionHeight * share;

            _ui.Opacity = opacity * Smooth(share * 1.6 - 0.6);

            if (Option(label, i, Edge + RowLabel, middle, names[i], i == now, RowWidth - RowLabel) && open) {

                (next, _open) = (i, null);

            }

        }

        _ui.Opacity = opacity;
        _row += (names.Count * OptionHeight + 8) * share;

        return next == now ? null : next;

    }

    // Folds out more rows from the one that is drawn next, by its label. Returns how far they are out.
    private double RowFold(string label) {

        var width = RowLabel - 16;
        var open = _open == label;
        var share = Ease(label, 1, open ? 1 : 0);
        var glow = Ease(label, 0, Over(Edge, _row, width, RowHeight) ? 1 : 0, 0);

        Turner(Edge + _ui.Measure(18, label) + 16, _row + RowHeight / 2, share, glow);

        if (Clicked(Edge, _row, width, RowHeight)) {

            _open = open ? null : label;

        }

        return share;

    }

    private bool Option(string of, int which, double x, double middle, string name, bool chosen, double width) {

        var over = Over(x - 10, middle - OptionHeight / 2, width, OptionHeight);
        var glow = Ease(of, 100 + which, over || chosen ? 1 : 0, 0);

        _ui.Ring(x + 7, middle, 6.5, 1.4, UiColor.White.Fade(0.4 + 0.6 * glow));

        if (chosen) {

            _ui.Circle(x + 7, middle, 3.5, UiColor.Accent);

        }

        _ui.Text(x + 26, middle + 6, 17, Named(name), UiColor.White.Fade(0.62 + 0.38 * glow));

        return Clicked(x - 10, middle - OptionHeight / 2, width, OptionHeight);

    }

    // A few values side by side in one frame, the present one filled.
    private int? Pills(string of, double x, double middle, IReadOnlyList<string> names, int now) {

        const double Height = 40;
        const double Inset = 3;

        Span<double> widths = stackalloc double[names.Count];

        var total = 0.0;
        var start = 0.0;

        for (var i = 0; i < names.Count; i++) {

            widths[i] = _ui.Measure(16, Named(names[i])) + 32;
            start += i < now ? widths[i] : 0;
            total += widths[i];

        }

        _ui.Rect(x, middle - Height / 2, total + Inset * 2, Height, UiColor.White.Fade(0.12), 8);

        if (now >= 0) {

            _ui.Rect(x + Inset + Ease(of, 200, start), middle - Height / 2 + Inset, Ease(of, 201, widths[now]), Height - Inset * 2, UiColor.White.Fade(0.92), 6);

        }

        int? next = null;
        var left = x + Inset;

        for (var i = 0; i < names.Count; i++) {

            var glow = Ease(of, 210 + i, Over(left, middle - Height / 2, widths[i], Height) ? 1 : 0, 0);

            _ui.Text(left + widths[i] / 2, middle + 6, 16, Named(names[i]), i == now ? UiColor.Black : UiColor.White.Fade(0.7 + 0.3 * glow), UiAlign.Middle);

            if (i != now && Clicked(left, middle - Height / 2, widths[i], Height)) {

                next = i;

            }

            left += widths[i];

        }

        return next;

    }

    // Returns what it was changed to, if it was, and the value to show meanwhile.
    private (double? Changed, double Seen) Slider(string of, int which, double from, double to, double middle, double value, in Limits limits, bool late = false) {

        var over = Over(from - 14, middle - 20, to - from + 28, 40);
        double? changed = null;

        if (Clicked(from - 14, middle - 20, to - from + 28, 40)) {

            (_held, _pulled) = ((of, which), value);

        }

        var held = _held == (of, which);

        if (held) {

            var pulled = limits.At((Cursor.X - from) / (to - from));
            var moved = Math.Abs(pulled - _pulled) > 1e-9;

            _pulled = pulled;

            if (!_input.IsDown(GlfwMouseButton.Left)) {

                _held = null;
                changed = late && Math.Abs(pulled - value) > 1e-9 ? pulled : null;

            } else if (moved && !late) {

                changed = pulled;

            }

            value = pulled;

        } else if (over) {

            TakesScroll = true;

            if (_input.Scroll != 0) {

                changed = value = limits.Next(value, Math.Sign(_input.Scroll));

            }

        }

        var glow = Ease(of, 300 + which, over || held ? 1 : 0, 0);
        var share = held ? limits.Share(value) : Ease(of, 400 + which, limits.Share(value), time: 0.04);
        var knob = from + (to - from) * share;

        _ui.Rect(from, middle - 1.5, to - from, 3, UiColor.White.Fade(0.22), 1.5);
        _ui.Rect(from, middle - 1.5, Math.Max(knob - from, 3), 3, UiColor.White.Fade(0.9), 1.5);
        _ui.Circle(knob, middle, 8 + 2 * glow, UiColor.White);

        return (changed, value);

    }

    // Points to the right while closed, and down once open.
    private void Turner(double x, double y, double share, double glow) {

        var turn = share * Math.PI / 2;
        var tip = new float2((float)x, (float)y);

        float2 Turned(double along, double across) => tip + new float2((float)(along * Math.Cos(turn) - across * Math.Sin(turn)), (float)(along * Math.Sin(turn) + across * Math.Cos(turn)));

        _ui.Polyline([Turned(-3, -5), Turned(3, 0), Turned(-3, 5)], 1.6, UiColor.White.Fade(0.5 + 0.5 * glow));

    }

    private void Chevron(double x, double y, int side, UiColor color, double size = 1) {

        _ui.Polyline([new float2((float)(x - side * 3 * size), (float)(y - 5 * size)), new float2((float)(x + side * 3 * size), (float)y), new float2((float)(x - side * 3 * size), (float)(y + 5 * size))], 1.6, color);

    }

}
