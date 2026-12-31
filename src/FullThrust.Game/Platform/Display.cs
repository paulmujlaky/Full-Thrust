using Brutal.GlfwApi;
using Brutal.Numerics;

namespace FullThrust.Game.Platform;

// The window as the player wants it: in a frame of its own, or over the whole screen without one.
public sealed class Display(GlfwWindow window) {

    private const int MostSizes = 5;
    private const int LeastHeight = 720;

    // Sizes closer to each other than this share are as good as the same.
    private const double Apart = 0.9;

    private readonly int2 _usual = window.Size;

    private (bool FullScreen, int Width, int Height) _applied;

    // What the scene is drawn for; over the whole screen that can be less than the screen has.
    public int2 Size => _applied is { FullScreen: true, Width: > 0 } ? new int2(_applied.Width, _applied.Height) : window.Size;

    // Of the window's own height.
    public float Share => window.Size.Y > 0 ? Math.Min(Size.Y / (float)window.Size.Y, 1) : 1;

    // Largest first, in the shape of the screen, with the present one among them.
    public List<int2> Sizes() {

        var monitor = Monitor();
        var screen = Screen(monitor);
        var sizes = new List<int2>();
        var modes = monitor.VideoModes.ToArray().Select(m => new int2(m.Width, m.Height)).Append(screen).Distinct();

        foreach (var mode in modes.OrderByDescending(m => m.X)) {

            var shaped = Math.Abs(mode.X * (double)screen.Y / (mode.Y * (double)screen.X) - 1) < 0.02;
            var fits = _applied.FullScreen ? mode.X <= screen.X : mode.X < screen.X;

            if (shaped && fits && mode.Y >= LeastHeight && (sizes.Count == 0 || mode.X <= sizes[^1].X * Apart)) {

                sizes.Add(mode);

            }

        }

        if (!sizes.Contains(Size)) {

            sizes.Insert(0, Size);

        }

        return sizes.GetRange(0, Math.Min(sizes.Count, MostSizes));

    }

    public void Apply(GameSettings settings) {

        var wanted = (settings.FullScreen, settings.Width, settings.Height);

        if (wanted == _applied) {

            return;

        }

        var monitor = Monitor();

        _applied = wanted;
        window.SetAttribute(GlfwWindowAttribute.Decorated, wanted.FullScreen ? 0 : 1);

        if (wanted.FullScreen) {

            window.Position = monitor.Position;
            window.Size = Screen(monitor);

            return;

        }

        monitor.GetMonitorWorkArea(out var corner, out var room);
        window.GetWindowFrameSize(out var left, out var top, out var right, out var bottom);

        var size = wanted.Width > 0 ? new int2(wanted.Width, wanted.Height) : _usual;

        size = new int2(Math.Min(size.X, room.X - left - right), Math.Min(size.Y, room.Y - top - bottom));

        window.Size = size;
        window.Position = new int2(corner.X + (room.X - size.X) / 2, corner.Y + top + (room.Y - top - bottom - size.Y) / 2);

    }

    private static int2 Screen(GlfwMonitor monitor) => new(monitor.VideoMode.Width, monitor.VideoMode.Height);

    // The one that the middle of the window is on.
    private GlfwMonitor Monitor() {

        var middle = new int2(window.Position.X + window.Size.X / 2, window.Position.Y + window.Size.Y / 2);

        foreach (var monitor in Glfw.GetMonitors()) {

            var (from, size) = (monitor.Position, Screen(monitor));

            if (middle.X >= from.X && middle.X < from.X + size.X && middle.Y >= from.Y && middle.Y < from.Y + size.Y) {

                return monitor;

            }

        }

        return Glfw.PrimaryMonitor;

    }

}
