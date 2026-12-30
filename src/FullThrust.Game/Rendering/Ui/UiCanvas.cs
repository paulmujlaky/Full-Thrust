using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace FullThrust.Game.Rendering.Ui;

// Mirrors the inputs of Shaders/ui.vert.
[StructLayout(LayoutKind.Sequential)]
public struct UiVertex {

    public float2 Position;

    // Across a stroke, from the middle of a box, or in texels of the atlas.
    public float2 Local;

    // Half a stroke's width; or a box's half size, corner radius and line width, 0 for a filled one.
    public float4 Shape;

    // Linear.
    public float4 Color;

    public float Kind;

}

// Linear colour with an opacity that blends the way the same opacity does in a drawing program.
public readonly record struct UiColor(float Red, float Green, float Blue, float Opacity) {

    public static readonly UiColor White = FromSrgb(0xFFFFFF);
    public static readonly UiColor Black = FromSrgb(0x06070A);
    public static readonly UiColor Accent = FromSrgb(0xFF7A50);

    public static UiColor FromSrgb(int rgb) {

        static float Linear(int channel) => MathF.Pow((channel & 255) / 255f, 2.2f);

        return new UiColor(Linear(rgb >> 16), Linear(rgb >> 8), Linear(rgb), 1);

    }

    public UiColor Fade(double opacity) => this with { Opacity = Opacity * (float)Math.Clamp(opacity, 0, 1) };

    // The swapchain blends in linear light, where a half-white line would look nearly white.
    public float4 Blended => new(Red, Green, Blue, Green > 0.1f ? MathF.Pow(Opacity, 2) : 1 - MathF.Pow(1 - Opacity, 2.2f));

}

// Turns, scales and moves a drawing; y down.
public readonly record struct UiPlace(float2 Origin, float2 X, float2 Y) {

    public static UiPlace At(double x, double y, double scale = 1, double degrees = 0, bool mirrored = false) {

        var angle = degrees * Math.PI / 180;
        var right = new float2((float)(Math.Cos(angle) * scale), (float)(Math.Sin(angle) * scale));

        return new UiPlace(new float2((float)x, (float)y), mirrored ? -right : right, new float2(-(float)(Math.Sin(angle) * scale), (float)(Math.Cos(angle) * scale)));

    }

    public float2 Apply(float2 point) => Origin + X * point.X + Y * point.Y;

    public UiPlace Then(double x, double y, double degrees = 0, bool flipped = false) {

        var angle = (float)(degrees * Math.PI / 180);
        var cos = MathF.Cos(angle);
        var sin = MathF.Sin(angle);
        var side = flipped ? -1f : 1f;

        return new UiPlace(Apply(new float2((float)x, (float)y)), X * cos + Y * (sin * side), X * -sin + Y * (cos * side));

    }

}

public enum UiAlign {

    Left,
    Middle,
    Right,

}

// Collects a frame's shapes and text in design units: the screen is always 900 of them high at a scale of 1.
public sealed class UiCanvas {

    public const int Capacity = 48_000;
    public const float DesignHeight = 900;

    private const float SharpestMitre = 0.35f;

    private const float Solid = 0;
    private const float Stroked = 1;
    private const float Box = 2;
    private const float Letter = 3;
    private const float Picture = 4;

    private readonly UiVertex[] _vertices = new UiVertex[Capacity];
    private readonly float2[] _line = new float2[512];

    private GlyphAtlas? _atlas;
    private float _scale = 1;
    private float _down;
    private float _shift;
    private int _count;

    public ReadOnlySpan<UiVertex> Vertices => _vertices.AsSpan(0, _count);

    public float Width { get; private set; } = 1600;

    public float Height { get; private set; } = DesignHeight;

    // Screen pixels to a design unit.
    public float Scale => _scale;

    // Of everything drawn from here on, so that a whole page can come and go.
    public double Opacity { get; set; } = 1;

    // Moves everything drawn from here on down, so a layout can hang from the bottom edge or the middle.
    public float Down {

        get => _down;

        set {

            _down = value;
            _shift = MathF.Round(value * _scale);

        }

    }

    public void Begin(int2 pixels, GlyphAtlas atlas) {

        _count = 0;
        _atlas = atlas;
        _scale = (float)atlas.Scale;
        Width = pixels.X / _scale;
        Height = pixels.Y / _scale;
        Down = 0;
        Opacity = 1;

    }

    public void Fill(UiPath path, in UiPlace place, UiColor color) {

        var blended = Shown(color);
        var corners = path.Triangles;

        for (var i = 0; i < corners.Length; i++) {

            Add(place.Apply(corners[i]) * _scale, default, default, blended, Solid);

        }

        // Triangles have hard edges; a hairline over them is smooth.
        foreach (var contour in path.Contours) {

            if (contour.Closed) {

                Stroke(contour, place, 1 / _scale, color, 0, 0);

            }

        }

    }

    public void Stroke(UiPath path, in UiPlace place, double width, UiColor color, double dash = 0, double gap = 0) {

        foreach (var contour in path.Contours) {

            Stroke(contour, place, width, color, dash, gap);

        }

    }

    private void Stroke(in UiPath.Contour contour, in UiPlace place, double width, UiColor color, double dash, double gap) {

        var count = Math.Min(contour.Points.Length, _line.Length);

        for (var i = 0; i < count; i++) {

            _line[i] = place.Apply(contour.Points[i]);

        }

        Polyline(_line.AsSpan(0, count), width, color, contour.Closed, dash, gap);

    }

    public void Line(double x0, double y0, double x1, double y1, double width, UiColor color, double dash = 0, double gap = 0) {

        Polyline([new float2((float)x0, (float)y0), new float2((float)x1, (float)y1)], width, color, false, dash, gap);

    }

    public void Polyline(ReadOnlySpan<float2> points, double width, UiColor color, bool closed = false, double dash = 0, double gap = 0) {

        if (points.Length < 2) {

            return;

        }

        if (dash > 0) {

            Dash(points, width, color, dash, gap);

            return;

        }

        var half = Math.Max((float)width * _scale * 0.5f, 0.5f);
        var blended = Shown(color);
        var reach = half + 1;
        var segments = closed ? points.Length : points.Length - 1;

        for (var i = 0; i < segments; i++) {

            var a = points[i] * _scale;
            var b = points[(i + 1) % points.Length] * _scale;
            var normal = Normal(a, b);

            if (normal == float2.Zero) {

                continue;

            }

            var start = closed || i > 0 ? Join(Normal(points[(i + points.Length - 1) % points.Length] * _scale, a), normal) : normal;
            var end = closed || i < segments - 1 ? Join(normal, Normal(b, points[(i + 2) % points.Length] * _scale)) : normal;

            Quad(a - start * reach, a + start * reach, b + end * reach, b - end * reach, new float2(-reach, 0), new float2(reach, 0), new float2(reach, 0), new float2(-reach, 0), new float4(half, 0, 0, 0), blended, Stroked);

        }

    }

    private void Dash(ReadOnlySpan<float2> points, double width, UiColor color, double dash, double gap) {

        var along = 0.0;
        var cycle = dash + gap;

        for (var i = 0; i + 1 < points.Length; i++) {

            var step = points[i + 1] - points[i];
            var length = (double)step.Length();

            if (!(length > 1e-4) || !double.IsFinite(length)) {

                continue;

            }

            // A point beside the camera lies millions of lengths off the screen, so only what is near it is cut up.
            var (enters, leaves) = Near(points[i], step);
            var begin = Math.Floor((along + enters * length) / cycle) * cycle - along;

            for (var at = begin; at < leaves * length; at += cycle) {

                var from = Math.Max(at, 0);
                var to = Math.Min(at + dash, length);

                if (to > from) {

                    Polyline([points[i] + step * (float)(from / length), points[i] + step * (float)(to / length)], width, color);

                }

            }

            along += length;

        }

    }

    // The shares of a step between which it is within a screen's height of the screen; none of it if they are the wrong way round.
    private (double Enters, double Leaves) Near(float2 from, float2 step) {

        var (enters, leaves) = (0.0, 1.0);

        void Clip(double at, double along, double least, double most) {

            if (Math.Abs(along) < 1e-9) {

                leaves = at < least || at > most ? -1 : leaves;

                return;

            }

            var (one, two) = ((least - at) / along, (most - at) / along);

            enters = Math.Max(enters, Math.Min(one, two));
            leaves = Math.Min(leaves, Math.Max(one, two));

        }

        Clip(from.X, step.X, -Height, Width + Height);
        Clip(from.Y, step.Y, -Height, Height * 2);

        return (enters, leaves);

    }

    public void Circle(double x, double y, double radius, UiColor color) => Rounded(x - radius, y - radius, radius * 2, radius * 2, radius, 0, color);

    public void Ring(double x, double y, double radius, double width, UiColor color) => Rounded(x - radius, y - radius, radius * 2, radius * 2, radius, width, color);

    public void Rect(double x, double y, double width, double height, UiColor color, double radius = 0) => Rounded(x, y, width, height, radius, 0, color);

    public void Frame(double x, double y, double width, double height, double radius, double line, UiColor color) => Rounded(x, y, width, height, radius, line, color);

    private void Rounded(double x, double y, double width, double height, double radius, double line, UiColor color) {

        var half = new float2((float)width, (float)height) * (_scale * 0.5f);
        var middle = new float2((float)x, (float)y) * _scale + half;
        var stroke = line > 0 ? Math.Max((float)line * _scale, 1) : 0;
        var reach = half + new float2(stroke * 0.5f + 1, stroke * 0.5f + 1);
        var shape = new float4(half.X, half.Y, (float)radius * _scale, stroke);

        Quad(
            middle - reach, middle + new float2(reach.X, -reach.Y), middle + reach, middle + new float2(-reach.X, reach.Y),
            -reach, new float2(reach.X, -reach.Y), reach, new float2(-reach.X, reach.Y),
            shape, Shown(color), Box);

    }

    // Part of the sheet of pictures, between two shares of it.
    public void Image(double x, double y, double width, double height, float2 from, float2 to, UiColor color) {

        var (a, c) = (new float2((float)x, (float)y) * _scale, new float2((float)(x + width), (float)(y + height)) * _scale);

        Quad(a, new float2(c.X, a.Y), c, new float2(a.X, c.Y), from, new float2(to.X, from.Y), to, new float2(from.X, to.Y), default, Shown(color), Picture);

    }

    // The same on either side of a line that runs down, as wide at each height as is given there.
    public void Column(double x, ReadOnlySpan<(float Y, float Half)> rows, UiColor color) {

        var blended = Shown(color);

        float2 At(float y, float side) => new float2((float)x + side, y) * _scale;

        for (var i = 1; i < rows.Length; i++) {

            var (from, to) = (rows[i - 1], rows[i]);
            var (a, b, c, d) = (At(from.Y, -from.Half), At(from.Y, from.Half), At(to.Y, to.Half), At(to.Y, -to.Half));

            foreach (var corner in (ReadOnlySpan<float2>)[a, b, c, a, c, d]) {

                Add(corner, default, default, blended, Solid);

            }

            // As in Fill: a hairline smooths what slants.
            if (Math.Abs(to.Half - from.Half) > 0.02f) {

                Line(x - from.Half, from.Y, x - to.Half, to.Y, 1 / _scale, color);
                Line(x + from.Half, from.Y, x + to.Half, to.Y, 1 / _scale, color);

            }

        }

    }

    // `y` is the baseline. Returns the width drawn.
    public float Text(double x, double y, int size, ReadOnlySpan<char> text, UiColor color, UiAlign align = UiAlign.Left) {

        var width = Measure(size, text);

        if (_atlas is null) {

            return width;

        }

        var index = GlyphAtlas.SizeIndex(size);
        var pen = ((float)x - (align == UiAlign.Middle ? width * 0.5f : align == UiAlign.Right ? width : 0)) * _scale;
        var baseline = MathF.Round((float)y * _scale);
        var blended = Shown(color);
        var number = 0;

        for (var i = 0; i < text.Length; i++) {

            number = Math.Max(number, i + Number(text, i));

            var shifted = (int)MathF.Floor(pen * GlyphAtlas.Shifts + 0.5f);
            var whole = (int)MathF.Floor(shifted / (float)GlyphAtlas.Shifts);
            ref readonly var glyph = ref _atlas[index, text[i], i < number, shifted - whole * GlyphAtlas.Shifts];

            if (glyph.Width > 0) {

                var a = new float2(whole + glyph.Left, baseline + glyph.Top);
                var size2 = new float2(glyph.Width, glyph.Height);
                var from = new float2(glyph.X, glyph.Y);

                Quad(
                    a, a + new float2(size2.X, 0), a + size2, a + new float2(0, size2.Y),
                    from, from + new float2(size2.X, 0), from + size2, from + new float2(0, size2.Y),
                    default, blended, Letter);

            }

            pen += _atlas.Advance(index, text[i], i < number);

        }

        return width;

    }

    public float Measure(int size, ReadOnlySpan<char> text) {

        var width = 0f;
        var index = GlyphAtlas.SizeIndex(size);
        var number = 0;

        for (var i = 0; i < text.Length; i++) {

            number = Math.Max(number, i + Number(text, i));
            width += _atlas?.Advance(index, text[i], i < number) ?? 0;

        }

        return width / _scale;

    }

    // How many characters from here on are a number, or 0 if none starts here. Digits within a word, as in SLC-40 or 1D, belong to the word.
    private static int Number(ReadOnlySpan<char> text, int from) {

        if (from > 0 && text[from - 1] != ' ') {

            return 0;

        }

        var end = from;
        var digits = false;

        while (end < text.Length && GlyphAtlas.Figures.Contains(text[end])) {

            digits |= char.IsAsciiDigit(text[end++]);

        }

        if (!digits || end < text.Length && text[end] != ' ') {

            return 0;

        }

        while (text[end - 1] is '.' or ',' or ':') {

            end--;

        }

        return end - from;

    }

    private float4 Shown(UiColor color) => color.Fade(Opacity).Blended;

    private static float2 Normal(float2 a, float2 b) {

        var step = b - a;
        var length = step.Length();

        return length < 1e-4f ? float2.Zero : new float2(-step.Y / length, step.X / length);

    }

    // Where the edges of two strokes meet; a corner too sharp for that is left square.
    private static float2 Join(float2 before, float2 after) {

        var sum = before + after;
        var share = float2.Dot(sum, after);

        return before == float2.Zero || share < SharpestMitre ? after == float2.Zero ? before : after : sum / share;

    }

    private void Quad(float2 a, float2 b, float2 c, float2 d, float2 la, float2 lb, float2 lc, float2 ld, float4 shape, float4 color, float kind) {

        Add(a, la, shape, color, kind);
        Add(b, lb, shape, color, kind);
        Add(c, lc, shape, color, kind);
        Add(a, la, shape, color, kind);
        Add(c, lc, shape, color, kind);
        Add(d, ld, shape, color, kind);

    }

    private void Add(float2 position, float2 local, float4 shape, float4 color, float kind) {

        if (_count < Capacity) {

            _vertices[_count++] = new UiVertex { Position = new float2(position.X, position.Y + _shift),Local = local, Shape = shape, Color = color, Kind = kind };

        }

    }

}
