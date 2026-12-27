using System.Globalization;
using Brutal.Numerics;

namespace FullThrust.Game.Rendering.Ui;

// A drawing read from SVG path data: absolute M, L, H, V, C and Z only.
public sealed class UiPath {

    private const int CurveSteps = 12;

    public readonly record struct Contour(float2[] Points, bool Closed);

    public UiPath(params ReadOnlySpan<string> data) {

        var contours = new List<Contour>();

        foreach (var text in data) {

            Read(text, contours);

        }

        Contours = [.. contours];
        Triangles = [.. contours.Where(c => c.Closed && !contours.Exists(o => o.Points != c.Points && o.Closed && Holds(o.Points, c.Points[0]))).SelectMany(c => Fill(c.Points))];

    }

    private UiPath(Contour[] contours, float2[] triangles) {

        Contours = contours;
        Triangles = triangles;

    }

    public Contour[] Contours { get; }

    // Corners of the triangles that fill the closed outlines; those inside another are left out.
    public float2[] Triangles { get; }

    // The same drawing with every point moved; none may pass another.
    public UiPath Moved(Func<float2, float2> move) => new([.. Contours.Select(c => new Contour([.. c.Points.Select(move)], c.Closed))], [.. Triangles.Select(move)]);

    // Whether a point lies inside its outer outline, the first one.
    public bool Covers(float2 point) => Contours.Length > 0 && Contours[0].Closed && Holds(Contours[0].Points, point);

    private static void Read(string text, List<Contour> contours) {

        var points = new List<float2>();
        var numbers = new List<float>();
        var at = 0;

        void End(bool closed) {

            if (points.Count > 1) {

                contours.Add(new Contour([.. points], closed));

            }

            points.Clear();

        }

        while (at < text.Length) {

            var command = text[at++];

            numbers.Clear();

            while (at < text.Length && !char.IsAsciiLetter(text[at])) {

                if (text[at] is ' ' or ',') {

                    at++;

                    continue;

                }

                var start = at++;

                while (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] == '.')) {

                    at++;

                }

                numbers.Add(float.Parse(text.AsSpan(start, at - start), CultureInfo.InvariantCulture));

            }

            var last = points.Count > 0 ? points[^1] : float2.Zero;

            switch (command) {

                case 'M':

                    End(false);
                    AddPairs();

                    break;

                case 'L':

                    AddPairs();

                    break;

                case 'H':

                    points.Add(new float2(numbers[0], last.Y));

                    break;

                case 'V':

                    points.Add(new float2(last.X, numbers[0]));

                    break;

                case 'C':

                    for (var i = 0; i + 5 < numbers.Count; i += 6) {

                        var from = points[^1];

                        for (var s = 1; s <= CurveSteps; s++) {

                            points.Add(Curve(from, new float2(numbers[i], numbers[i + 1]), new float2(numbers[i + 2], numbers[i + 3]), new float2(numbers[i + 4], numbers[i + 5]), s / (float)CurveSteps));

                        }

                    }

                    break;

                case 'Z':

                    End(true);

                    break;

                default:

                    throw new InvalidDataException($"Path command '{command}' is not supported.");

            }

        }

        End(false);

        void AddPairs() {

            for (var i = 0; i + 1 < numbers.Count; i += 2) {

                points.Add(new float2(numbers[i], numbers[i + 1]));

            }

        }

    }

    public static float2 Curve(float2 a, float2 b, float2 c, float2 d, float t) {

        var u = 1 - t;

        return a * (u * u * u) + b * (3 * u * u * t) + c * (3 * u * t * t) + d * (t * t * t);

    }

    private static bool Holds(float2[] outline, float2 point) {

        var inside = false;

        for (int i = 0, j = outline.Length - 1; i < outline.Length; j = i++) {

            var a = outline[i];
            var b = outline[j];

            if (a.Y > point.Y != b.Y > point.Y && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) {

                inside = !inside;

            }

        }

        return inside;

    }

    // Clips ears off until nothing is left.
    private static List<float2> Fill(float2[] outline) {

        var triangles = new List<float2>();
        var left = Enumerable.Range(0, outline.Length).ToList();
        var area = 0f;

        for (var i = 0; i < outline.Length; i++) {

            area += Cross(outline[i], outline[(i + 1) % outline.Length]);

        }

        if (area < 0) {

            left.Reverse();

        }

        while (left.Count > 2) {

            var clipped = false;

            for (var i = 0; i < left.Count && !clipped; i++) {

                var a = outline[left[(i + left.Count - 1) % left.Count]];
                var b = outline[left[i]];
                var c = outline[left[(i + 1) % left.Count]];
                var turn = Cross(b - a, c - b);

                if (turn < 0 || turn > 0 && left.Exists(n => Within(outline[n], a, b, c))) {

                    continue;

                }

                if (turn > 0) {

                    triangles.AddRange([a, b, c]);

                }

                left.RemoveAt(i);
                clipped = true;

            }

            if (!clipped) {

                break;

            }

        }

        return triangles;

    }

    private static bool Within(float2 p, float2 a, float2 b, float2 c) => Cross(b - a, p - a) > 1e-6f && Cross(c - b, p - b) > 1e-6f && Cross(a - c, p - c) > 1e-6f;

    private static float Cross(float2 a, float2 b) => a.X * b.Y - a.Y * b.X;

}
