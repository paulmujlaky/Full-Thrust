using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Keys and what they do, laid out in a row.
public sealed partial class FlightHud {

    private const int MostPrompts = 6;
    private const double PromptGap = 30;
    private const double LabelGap = 9;

    // A key's box, from above the line its name is written on.
    private const double KeyRise = 17;
    private const double KeyHeight = 24;
    private const double KeyRadius = 4.5;

    // `Due` is how far along it is to being pressed by itself, or negative if it never is.
    private readonly (string Key, string Label, double X, double Width, double Due)[] _prompt = new (string, string, double, double, double)[MostPrompts];

    private int _prompts;

    private double KeyWidth(string key) => Math.Max(25, _ui.Measure(14, key) + 14);

    private double Key(double x, double y, string key) {

        var width = KeyWidth(key);

        _ui.Frame(x, y - KeyRise, width, KeyHeight, KeyRadius, 1.1, UiColor.White.Fade(0.7));
        _ui.Text(x + width / 2, y, 14, key, UiColor.White, UiAlign.Middle);

        return width;

    }

    // Turns a key's border orange, clockwise from the top, as its time comes.
    private void Border(double x, double y, double width, double share) {

        const int Corner = 6;

        var top = y - KeyRise;

        if (share <= 0) {

            return;

        }

        var count = 0;
        var middle = new float2((float)(x + width / 2), (float)top);

        _points[count++] = middle;

        for (var side = 0; side < 4; side++) {

            var centerX = side < 2 ? x + width - KeyRadius : x + KeyRadius;
            var centerY = side is 1 or 2 ? top + KeyHeight - KeyRadius : top + KeyRadius;

            for (var i = 0; i <= Corner; i++) {

                var angle = (side - 1 + i / (double)Corner) * Math.PI / 2;

                _points[count++] = new float2((float)(centerX + Math.Cos(angle) * KeyRadius), (float)(centerY + Math.Sin(angle) * KeyRadius));

            }

        }

        _points[count++] = middle;

        var total = 0f;

        for (var i = 1; i < count; i++) {

            total += (_points[i] - _points[i - 1]).Length();

        }

        var ahead = total * (float)Math.Min(share, 1);

        for (var i = 1; i < count; i++) {

            var step = _points[i] - _points[i - 1];
            var length = step.Length();

            if (length >= ahead) {

                _points[i] = _points[i - 1] + step * (ahead / Math.Max(length, 1e-3f));
                count = i + 1;

            }

            ahead -= length;

        }

        _ui.Polyline(_points.AsSpan(0, count), 2, UiColor.Accent);

    }

    private void Prompt(string key, string label, double due = -1) => _prompt[_prompts++] = (key, label, 0, KeyWidth(key) + LabelGap + _ui.Measure(17, label), due);

    // Centres the row. Clicks land on its places from the frame before.
    private void PlacePrompts(double y) {

        var x = Middle + PromptGap / 2;

        for (var i = 0; i < _prompts; i++) {

            x -= (_prompt[i].Width + PromptGap) / 2;

        }

        for (var i = 0; i < _prompts; i++) {

            var (key, label, _, width, due) = _prompt[i];

            var keyWidth = Key(x, y, key);

            _prompt[i].X = x;
            Border(x, y, keyWidth, due);
            _ui.Text(x + keyWidth + LabelGap, y, 17, label, UiColor.White);
            x += width + PromptGap;

        }

    }

    // Whether a prompt just drawn was answered, by its key or with the mouse.
    private bool Answered(int prompt, GlfwKey key, double y) {

        if (_session.Fresh || prompt >= _prompts) {

            return false;

        }

        return !_wrote && _input.WasPressed(key) || Hit(prompt, y);

    }

    private bool Hit(int prompt, double y) => Clicked(_prompt[prompt].X - 6, y - 24, _prompt[prompt].Width + 12, 38);

    private bool Over(double x, double y, double width, double height) {

        var cursor = Cursor;

        return cursor.X >= x && cursor.X < x + width && cursor.Y >= y && cursor.Y < y + height;

    }

    private bool Clicked(double x, double y, double width, double height) => !_session.Fresh && _input.WasPressed(GlfwMouseButton.Left) && Over(x, y, width, height);

    private (double X, double Y) Cursor => (_input.Cursor.X * CursorScale / _ui.Scale, _input.Cursor.Y * CursorScale / _ui.Scale - _ui.Down);

    // Framebuffer pixels to a window coordinate.
    public double CursorScale { get; set; } = 1;

}
