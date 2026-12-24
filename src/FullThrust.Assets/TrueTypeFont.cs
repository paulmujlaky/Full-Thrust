using System.Buffers.Binary;
using System.Text;

namespace FullThrust.Assets;

// Reads glyph outlines from a TrueType file and fills them in: only what drawing plain text needs, without hinting or kerning.
public sealed class TrueTypeFont {

    private const int CurveSteps = 6;
    private const int DeepestComposite = 4;

    private readonly byte[] _data;
    private readonly Dictionary<string, int> _tables = [];

    private readonly bool _longOffsets;
    private readonly int _metrics;
    private readonly int _cmap;
    private readonly int _cmapFormat;

    public TrueTypeFont(byte[] data) {

        _data = data;

        var count = U16(4);

        for (var i = 0; i < count; i++) {

            var record = 12 + i * 16;

            _tables[Encoding.ASCII.GetString(data, record, 4)] = (int)U32(record + 8);

        }

        if (!_tables.ContainsKey("glyf")) {

            throw new InvalidDataException("The font has no TrueType outlines.");

        }

        UnitsPerEm = U16(_tables["head"] + 18);
        _longOffsets = U16(_tables["head"] + 50) != 0;
        _metrics = U16(_tables["hhea"] + 34);
        (_cmap, _cmapFormat) = FindMap();

    }

    public int UnitsPerEm { get; }

    public int Glyph(int code) {

        if (_cmapFormat == 12) {

            var groups = U32(_cmap + 12);

            for (var i = 0; i < groups; i++) {

                var group = _cmap + 16 + i * 12;

                if (code >= U32(group) && code <= U32(group + 4)) {

                    return (int)(U32(group + 8) + code - U32(group));

                }

            }

            return 0;

        }

        var segments = U16(_cmap + 6) / 2;
        var ends = _cmap + 14;
        var starts = ends + segments * 2 + 2;

        for (var i = 0; i < segments; i++) {

            var start = U16(starts + i * 2);

            if (code > U16(ends + i * 2)) {

                continue;

            }

            if (code < start) {

                return 0;

            }

            var delta = U16(starts + segments * 2 + i * 2);
            var at = starts + segments * 4 + i * 2;
            var range = U16(at);

            if (range == 0) {

                return code + delta & 0xFFFF;

            }

            var glyph = U16(at + range + (code - start) * 2);

            return glyph == 0 ? 0 : glyph + delta & 0xFFFF;

        }

        return 0;

    }

    // In font units.
    public int Advance(int glyph) => U16(_tables["hmtx"] + Math.Min(glyph, _metrics - 1) * 4);

    // Pixels the glyph covers around its origin at a scale, y down, when shifted right by a part of a pixel.
    public (int Left, int Top, int Width, int Height) Bounds(int glyph, double scale, double shift) {

        var at = Outline(glyph);

        if (at < 0) {

            return default;

        }

        var left = (int)Math.Floor(S16(at + 2) * scale + shift);
        var right = (int)Math.Ceiling(S16(at + 6) * scale + shift);
        var top = (int)Math.Floor(-S16(at + 8) * scale);
        var bottom = (int)Math.Ceiling(-S16(at + 4) * scale);

        return (left, top, right - left + 1, bottom - top + 1);

    }

    // Coverage of each pixel within the glyph's bounds, 0 to 1.
    public float[] Fill(int glyph, double scale, double shift) {

        var (left, top, width, height) = Bounds(glyph, scale, shift);
        var cells = new float[(width + 1) * height + 1];

        Trace(glyph, new Placement(scale, 0, 0, -scale, shift - left, -top), new Coverage(cells, width + 1, height), 0);

        var covered = new float[width * height];

        for (var y = 0; y < height; y++) {

            var sum = 0f;

            for (var x = 0; x < width; x++) {

                sum += cells[y * (width + 1) + x];
                covered[y * width + x] = Math.Min(Math.Abs(sum), 1);

            }

        }

        return covered;

    }

    private readonly record struct Placement(double Xx, double Xy, double Yx, double Yy, double X, double Y) {

        public (double X, double Y) Apply(double x, double y) => (Xx * x + Yx * y + X, Xy * x + Yy * y + Y);

    }

    // Adds up the signed area each edge leaves to its right, so a running sum along a row gives the coverage.
    private readonly record struct Coverage(float[] Cells, int Width, int Height) {

        public void Line((double X, double Y) from, (double X, double Y) to) {

            if (from.Y == to.Y) {

                return;

            }

            var sign = 1.0;

            if (from.Y > to.Y) {

                (from, to) = (to, from);
                sign = -1;

            }

            var slope = (to.X - from.X) / (to.Y - from.Y);

            for (var y = Math.Max((int)Math.Floor(from.Y), 0); y < Math.Min(Math.Ceiling(to.Y), Height); y++) {

                var upper = Math.Max(y, from.Y);
                var lower = Math.Min(y + 1, to.Y);
                var a = from.X + (upper - from.Y) * slope;
                var b = from.X + (lower - from.Y) * slope;

                Span(y, Math.Min(a, b), Math.Max(a, b), sign * (lower - upper));

            }

        }

        private void Span(int y, double x0, double x1, double area) {

            var first = (int)Math.Floor(x0);
            var last = Math.Max((int)Math.Ceiling(x1), first + 1);
            var before = 0.0;

            // Each cell takes the share of the edge's height that lies left of its right side.
            for (var x = first; x < last; x++) {

                var filled = Behind(x0, x1, x + 1);

                Add(y, x, (filled - before) * area);
                before = filled;

            }

            Add(y, last, (1 - before) * area);

        }

        // Mean over the edge of how much of the pixel ending at `right` lies to the right of it.
        private static double Behind(double x0, double x1, double right) {

            double Below(double x) => x <= x0 ? 0 : x >= x1 ? x - (x0 + x1) * 0.5 : (x - x0) * (x - x0) / (2 * (x1 - x0));

            return Below(right) - Below(right - 1);

        }

        private void Add(int y, int x, double amount) => Cells[y * Width + Math.Clamp(x, 0, Width - 1)] += (float)amount;

    }

    private void Trace(int glyph, Placement place, Coverage coverage, int depth) {

        var at = Outline(glyph);

        if (at < 0) {

            return;

        }

        var contours = S16(at);

        at += 10;

        if (contours < 0) {

            TraceParts(at, place, coverage, depth);

            return;

        }

        var ends = at;
        var points = contours == 0 ? 0 : U16(ends + (contours - 1) * 2) + 1;

        at += contours * 2;
        at += 2 + U16(at);

        var flags = new byte[points];

        for (var i = 0; i < points; i++) {

            var flag = flags[i] = _data[at++];

            if ((flag & 8) != 0) {

                for (var repeat = _data[at++]; repeat > 0; repeat--) {

                    flags[++i] = flag;

                }

            }

        }

        var xs = Coordinates(flags, 2, 16, ref at);
        var ys = Coordinates(flags, 4, 32, ref at);
        var start = 0;

        for (var c = 0; c < contours; c++) {

            var end = U16(ends + c * 2);

            TraceContour(flags, xs, ys, start, end, place, coverage);
            start = end + 1;

        }

    }

    private int[] Coordinates(byte[] flags, int shortBit, int sameBit, ref int at) {

        var values = new int[flags.Length];
        var value = 0;

        for (var i = 0; i < flags.Length; i++) {

            if ((flags[i] & shortBit) != 0) {

                value += (flags[i] & sameBit) != 0 ? _data[at] : -_data[at];
                at++;

            } else if ((flags[i] & sameBit) == 0) {

                value += S16(at);
                at += 2;

            }

            values[i] = value;

        }

        return values;

    }

    private static void TraceContour(byte[] flags, int[] xs, int[] ys, int start, int end, Placement place, Coverage coverage) {

        var count = end - start + 1;

        if (count < 2) {

            return;

        }

        (double X, double Y) At(int i) => place.Apply(xs[start + i % count], ys[start + i % count]);
        bool On(int i) => (flags[start + i % count] & 1) != 0;
        static (double X, double Y) Middle((double X, double Y) a, (double X, double Y) b) => ((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);

        var first = 0;

        while (first < count && !On(first)) {

            first++;

        }

        // A contour of nothing but control points starts between two of them.
        var from = first < count ? At(first) : Middle(At(0), At(count - 1));
        var offset = first < count ? first + 1 : 0;

        for (var i = 0; i < count; i++) {

            var point = At(offset + i);

            if (On(offset + i)) {

                coverage.Line(from, point);
                from = point;

                continue;

            }

            var to = On(offset + i + 1) ? At(offset + i + 1) : Middle(point, At(offset + i + 1));
            var last = from;

            for (var s = 1; s <= CurveSteps; s++) {

                var t = s / (double)CurveSteps;
                var u = 1 - t;
                var next = (u * u * from.X + 2 * u * t * point.X + t * t * to.X, u * u * from.Y + 2 * u * t * point.Y + t * t * to.Y);

                coverage.Line(last, next);
                last = next;

            }

            from = to;

        }

    }

    private void TraceParts(int at, Placement place, Coverage coverage, int depth) {

        if (depth >= DeepestComposite) {

            return;

        }

        int flags;

        do {

            flags = U16(at);

            var glyph = U16(at + 2);
            var words = (flags & 1) != 0;
            double x = words ? S16(at + 4) : (sbyte)_data[at + 4];
            double y = words ? S16(at + 6) : (sbyte)_data[at + 5];

            at += words ? 8 : 6;

            double xx = 1, xy = 0, yx = 0, yy = 1;

            if ((flags & 8) != 0) {

                xx = yy = Fraction(ref at);

            } else if ((flags & 0x40) != 0) {

                xx = Fraction(ref at);
                yy = Fraction(ref at);

            } else if ((flags & 0x80) != 0) {

                xx = Fraction(ref at);
                xy = Fraction(ref at);
                yx = Fraction(ref at);
                yy = Fraction(ref at);

            }

            var (originX, originY) = place.Apply(x, y);
            var (rightX, rightY) = place.Apply(x + xx, y + xy);
            var (upX, upY) = place.Apply(x + yx, y + yy);

            Trace(glyph, new Placement(rightX - originX, rightY - originY, upX - originX, upY - originY, originX, originY), coverage, depth + 1);

        } while ((flags & 0x20) != 0);

    }

    private double Fraction(ref int at) {

        var value = S16(at) / 16384.0;

        at += 2;

        return value;

    }

    private (int Offset, int Format) FindMap() {

        var table = _tables["cmap"];

        for (var i = 0; i < U16(table + 2); i++) {

            var record = table + 4 + i * 8;
            var map = table + (int)U32(record + 4);

            if (U16(record) is 0 or 3 && U16(map) is 4 or 12) {

                return (map, U16(map));

            }

        }

        throw new InvalidDataException("The font has no Unicode character map.");

    }

    // Where the glyph's outline starts, or -1 for one that draws nothing.
    private int Outline(int glyph) {

        var table = _tables["loca"];
        var start = _longOffsets ? (int)U32(table + glyph * 4) : U16(table + glyph * 2) * 2;
        var end = _longOffsets ? (int)U32(table + glyph * 4 + 4) : U16(table + glyph * 2 + 2) * 2;

        return end > start ? _tables["glyf"] + start : -1;

    }

    private int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(at));

    private int S16(int at) => BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(at));

    private uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(at));

}
