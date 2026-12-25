using FullThrust.Game.Flight;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Covers the screen while the game or a flight gets ready: its name, and a bar that fills as it does.
public sealed partial class FlightHud {

    private const string Title = "FULL-THRUST";

    private const int TitleSize = 48;
    private const double TitleLine = 446;

    // The bar is as wide as the name over it.
    private const double BarLine = 486;
    private const double BarHeight = 3;

    private void DrawCover() {

        var cover = _session.Cover;

        if (cover <= 0) {

            return;

        }

        _ui.Down = 0;
        _ui.Rect(0, 0, _ui.Width, _ui.Height, UiColor.Black.Fade(cover));

        // In black alone for as long as it is not yet dark, and gone before it is light again.
        var shown = _session.Screen == GameScreen.Loading ? _session.Shown : cover * 2 - 1;

        if (shown <= 0) {

            return;

        }

        _ui.Down = (_ui.Height - UiCanvas.DesignHeight) * 0.5f;

        var width = _ui.Measure(TitleSize, Title);
        var left = Middle - width / 2;

        _ui.Text(Middle, TitleLine, TitleSize, Title, UiColor.White.Fade(shown), UiAlign.Middle);
        _ui.Rect(left, BarLine, width, BarHeight, UiColor.White.Fade(shown * 0.18), BarHeight / 2);

        if (_session.Loaded * width > BarHeight) {

            _ui.Rect(left, BarLine, width * _session.Loaded, BarHeight, UiColor.White.Fade(shown), BarHeight / 2);

        }

    }

}
