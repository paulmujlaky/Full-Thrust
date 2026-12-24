using Brutal.GlfwApi;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Keys and what they do, laid out in a row.
public sealed partial class FlightHud {

    private const int MostPrompts = 6;
    private const double PromptGap = 30;
    private const double LabelGap = 9;

    private readonly (string Key, string Label, double X, double Width)[] _row = new (string, string, double, double)[MostPrompts];

    private int _prompts;

    private double KeyWidth(string key) => Math.Max(25, _ui.Measure(14, key) + 14);

    private double Key(double x, double y, string key) {

        var width = KeyWidth(key);

        _ui.Frame(x, y - 17, width, 24, 4.5, 1.1, UiColor.White.Fade(0.7));
        _ui.Text(x + width / 2, y, 14, key, UiColor.White, UiAlign.Middle);

        return width;

    }

    private void Prompt(string key, string label) => _row[_prompts++] = (key, label, 0, KeyWidth(key) + LabelGap + _ui.Measure(17, label));

    // Centres the row. Clicks land on its places from the frame before.
    private void PlacePrompts(double y) {

        var x = Middle + PromptGap / 2;

        for (var i = 0; i < _prompts; i++) {

            x -= (_row[i].Width + PromptGap) / 2;

        }

        for (var i = 0; i < _prompts; i++) {

            var (key, label, _, width) = _row[i];

            _row[i].X = x;
            _ui.Text(x + Key(x, y, key) + LabelGap, y, 17, label, UiColor.White);
            x += width + PromptGap;

        }

    }

    // Whether a prompt just drawn was answered, by its key or with the mouse.
    private bool Answered(int prompt, GlfwKey key, double y) {

        if (_session.Fresh || prompt >= _prompts) {

            return false;

        }

        return _input.WasPressed(key) || Clicked(_row[prompt].X - 6, y - 24, _row[prompt].Width + 12, 38);

    }

    private bool Over(double x, double y, double width, double height) {

        var cursor = Cursor;

        return cursor.X >= x && cursor.X < x + width && cursor.Y >= y && cursor.Y < y + height;

    }

    private bool Clicked(double x, double y, double width, double height) => !_session.Fresh && _input.WasPressed(GlfwMouseButton.Left) && Over(x, y, width, height);

    private (double X, double Y) Cursor => (_input.Cursor.X * CursorScale / _ui.Scale, _input.Cursor.Y * CursorScale / _ui.Scale - _ui.Down);

    // Framebuffer pixels to a window coordinate.
    public double CursorScale { get; set; } = 1;

}
