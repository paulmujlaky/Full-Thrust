using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;

namespace FullThrust.ModelGen.Vehicles;

// The Shuttle's runways, from the "runway" entries of the celestial file: pavement of tiled Poly Haven textures (CC0), its markings cut into it so that
// nothing lies over anything else, and lamps. Every strip is drawn in its first threshold's frame, x down it, y up, z to the right, and follows the Earth's curve.
public sealed class Runways {

    private const float Foot = 0.3048f;

    // Metres one texture covers, and the longest stretch drawn as one flat piece.
    private const float Tile = 5;
    private const float Stretch = 100;

    private const double EarthRadius = 6_371_010;

    // How far the pavement's edge slopes out into the ground, and down.
    private const float Skirt = 2;
    private const float Buried = 0.4f;

    // Black tar lines on the dry lake lie this far over it.
    private const float Tar = 0.05f;

    private readonly record struct Shape(float2[] Outline, int Material);

    private readonly record struct Edge(double Left, double Right, int Material);

    private readonly string _root;
    private readonly string _textures;
    private MeshBuilder _mesh = new();
    private List<Shape> _shapes = [];
    private Dictionary<string, int> _paints = [];
    private Dictionary<string, MaterialData> _surfaces = [];

    private Runways(string modelsRoot) {

        _root = modelsRoot;
        _textures = Path.Combine(modelsRoot, "polyhaven");

    }

    public static void Build(string repository, string modelsRoot) {

        var data = CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(repository, "data", "celestial", "earth-moon.json")));
        var runways = new Runways(modelsRoot);

        foreach (var strip in data.Bodies.SelectMany(b => b.Terrain?.Sites ?? []).Select(s => s.Runway).OfType<RunwayData>()) {

            runways.Strip(strip);

        }

        runways.AimPoint("aim-point", false);
        runways.AimPoint("aim-point-lakebed", true);
        runways.Lakebed(data.Bodies.SelectMany(b => b.Terrain?.Sites ?? []).Select(s => s.Runway).OfType<RunwayData>().First(r => r.Surface == "lakebed"));

    }

    private void Start() {

        _mesh = new MeshBuilder();
        _shapes = [];
        _paints = [];
        _surfaces = [];

    }

    private void Strip(RunwayData strip) {

        Start();

        if (strip.Surface == "lakebed") {

            TarLines(strip);

        } else {

            Paved(strip);

        }

        Save(strip.Name.Split(' ')[0].ToLowerInvariant());

    }

    private void Paved(RunwayData strip) {

        var length = (float)strip.Length;
        var half = (float)strip.Width / 2;
        var over = (float)strip.Overrun;
        var side = half + (float)strip.Shoulder;
        var concrete = strip.Surface == "concrete";

        var pavement = Surface(concrete ? "asphalt_04" : "asphalt_02", "pavement", concrete ? new float4(1, 0.98f, 0.93f, 1) : new float4(0.95f, 0.95f, 0.95f, 1));
        var worn = Surface(concrete ? "asphalt_04" : "asphalt_02", "worn", concrete ? new float4(0.72f, 0.71f, 0.69f, 1) : new float4(0.72f, 0.72f, 0.72f, 1));
        var rubber = Surface(concrete ? "asphalt_04" : "asphalt_02", "rubber", concrete ? new float4(0.42f, 0.41f, 0.41f, 1) : new float4(0.45f, 0.45f, 0.45f, 1));
        var shoulder = Surface("asphalt_02", "shoulder", new float4(0.9f, 0.9f, 0.9f, 1));
        var overrun = Surface(concrete ? "asphalt_04" : "asphalt_02", "overrun", new float4(0.7f, 0.69f, 0.66f, 1));
        var white = Paint("white", new float3(0.6f, 0.6f, 0.58f));
        var yellow = Paint("yellow", new float3(0.62f, 0.4f, 0.05f));

        Markings(strip.Name, length, half, white, 1);
        Markings(strip.Other, length, half, white, -1);
        Centerline(length, white);

        // Yellow chevrons on ground that is not for landing on, their points towards the threshold.
        for (var x = 25 * Foot; x + half < over; x += 100 * Foot) {

            foreach (var end in new[] { 1, -1 }) {

                foreach (var wing in new[] { 1, -1 }) {

                    const float Broad = 4 * Foot;
                    var out_ = half - 2;

                    Add(yellow, length, end, (-x, 0), (-x - Broad, 0), (-x - Broad - out_, wing * out_), (-x - out_, wing * out_));

                }

            }

        }

        // What lies under the paint, from the left edge to the right one: tyres leave their rubber either side of the middle in the touchdown zones.
        List<(double From, double To, Func<double, int> Under)> lengths = [

            (-over, 0, z => Math.Abs(z) > half ? shoulder : overrun),
            (0, 250, z => Math.Abs(z) > half ? shoulder : pavement),
            (250, 1100, Touchdown),
            (1100, length - 1100, z => Math.Abs(z) > half ? shoulder : Math.Abs(z) < 9 ? worn : pavement),
            (length - 1100, length - 250, Touchdown),
            (length - 250, length, z => Math.Abs(z) > half ? shoulder : pavement),
            (length, length + over, z => Math.Abs(z) > half ? shoulder : overrun),

        ];

        int Touchdown(double z) => Math.Abs(z) switch {

            var w when w > half => shoulder,
            < 1.5 => worn,
            < 7 => rubber,
            < 12 => worn,
            _ => pavement,

        };

        Pave(lengths, [-side, -half, -12, -9, -7, -1.5, 1.5, 7, 9, 12, half, side]);
        Border(-over, length + over, side, shoulder);
        Lamps("runway", strip);

        if (strip.Name.StartsWith("Kennedy", StringComparison.Ordinal)) {

            Apron(overrun);

        }

    }

    // Kennedy's parking apron, its taxiway and the start of the towway to the assembly building, as OpenStreetMap maps them (ODbL), in the strip's frame; their widths are EST.
    private void Apron(int material) {

        Road(32, material, (4541.5, -60.7), (4558, -79.1), (4591.6, -117.1), (4598.4, -127.5), (4603.1, -136.7), (4607.8, -154.8), (4608.3, -161.8), (4604.4, -185), (4597.5, -201.1), (4589.8, -211), (4504.3, -305.3));
        Road(32, material, (4591.6, -117.1), (4655.4, -185.8), (4808.8, -351), (4926.4, -479.9), (4985, -544.8));

        Span<uint> corners = [Corner(4531, -305), Corner(4531, -474), Corner(4381, -474), Corner(4381, -305)];

        _mesh.Triangle(corners[0], corners[2], corners[1], material);
        _mesh.Triangle(corners[0], corners[3], corners[2], material);

    }

    private void Road(double width, int material, params (double X, double Z)[] points) {

        var sides = new List<(uint Left, uint Right)>();

        for (var i = 0; i < points.Length; i++) {

            var (before, after) = (points[Math.Max(i - 1, 0)], points[Math.Min(i + 1, points.Length - 1)]);
            var (x, z) = (after.X - before.X, after.Z - before.Z);
            var half = width / 2 / Math.Sqrt(x * x + z * z);

            sides.Add((Corner(points[i].X + z * half, points[i].Z - x * half), Corner(points[i].X - z * half, points[i].Z + x * half)));

        }

        for (var i = 0; i + 1 < sides.Count; i++) {

            _mesh.Triangle(sides[i].Left, sides[i].Right, sides[i + 1].Right, material);
            _mesh.Triangle(sides[i].Left, sides[i + 1].Right, sides[i + 1].Left, material);

        }

    }

    // One end's: stripes at its threshold, its number, two broad aiming blocks, the touchdown zone's bars, and its half of the lines down both edges (FAA AC 150/5340-1, PUB; the count for 300 ft is EST).
    private void Markings(string name, float length, float half, int white, int end) {

        const float Stripe = 5.75f * Foot;

        var stripes = half > 40 ? 10 : half > 25 ? 8 : 6;
        var gap = (half - 3 * Foot - 2) / stripes;

        for (var i = 0; i < stripes; i++) {

            var z = 1.75f + i * gap;

            Rect(white, length, end, 6, 6 + 150 * Foot, z, z + Stripe);
            Rect(white, length, end, 6, 6 + 150 * Foot, -z - Stripe, -z);

        }

        var at = 6 + 150 * Foot + 12;
        var text = name.Split(' ')[^1];
        var letter = text.FirstOrDefault(char.IsLetter);
        var number = text.TrimEnd('L', 'R', 'C');

        if (letter != default) {

            Glyph(white, length, end, letter, at, 0);
            at += 60 * Foot + 12;

        }

        Glyph(white, length, end, number[0], at, -17.5f * Foot);
        Glyph(white, length, end, number[1], at, 17.5f * Foot);

        var block = half > 25 ? 30 * Foot : 20 * Foot;
        var inner = half > 25 ? 36 * Foot : 30 * Foot;

        foreach (var wing in new[] { 1, -1 }) {

            Rect(white, length, end, 1020 * Foot, 1170 * Foot, wing * inner, wing * (inner + block));

            foreach (var (from, bars) in new[] { (500, 3), (1500, 2), (2000, 2), (2500, 1), (3000, 1) }) {

                for (var bar = 0; bar < bars; bar++) {

                    var z = inner + bar * 11 * Foot;

                    Rect(white, length, end, from * Foot, (from + 75) * Foot, wing * z, wing * (z + 6 * Foot));

                }

            }

            Rect(white, length, end, 0, length / 2, wing * (half - 1), wing * (half - 1 - 3 * Foot));

        }

    }

    // 120 ft lines with 80 ft between.
    private void Centerline(float length, int white) {

        var from = 6 + 150 * Foot + 12 + 60 * Foot * 2 + 24 + 40 * Foot;
        var count = (int)((length - 2 * from + 80 * Foot) / (200 * Foot));
        var start = (length - (count * 200 - 80) * Foot) / 2;

        for (var i = 0; i < count; i++) {

            var x = start + i * 200 * Foot;

            _shapes.Add(new Shape([new(x, -1.5f * Foot), new(x + 120 * Foot, -1.5f * Foot), new(x + 120 * Foot, 1.5f * Foot), new(x, 1.5f * Foot)], white));

        }

    }

    // Strokes of a runway's figures in feet, 60 tall and 20 wide, from their foot's left corner.
    private static readonly Dictionary<char, float2[][]> Strokes = new() {

        ['0'] = [[new(2.5f, 8), new(5, 3), new(10, 2), new(15, 3), new(17.5f, 8), new(17.5f, 52), new(15, 57), new(10, 58), new(5, 57), new(2.5f, 52), new(2.5f, 8)]],
        ['1'] = [[new(10, 0), new(10, 60)], [new(9, 57.5f), new(4, 50)]],
        ['2'] = [[new(2.5f, 46), new(3.5f, 54), new(10, 57.5f), new(16.5f, 54), new(17.5f, 44), new(14, 32), new(4, 12), new(2.5f, 2.5f), new(20, 2.5f)]],
        ['3'] = [[new(2.5f, 48), new(4, 55), new(10, 57.5f), new(16, 55), new(17.5f, 46), new(16, 35), new(8, 31), new(16, 27), new(17.5f, 15), new(16, 5), new(10, 2.5f), new(4, 5), new(2.5f, 12)]],
        ['4'] = [[new(14, 0), new(14, 60)], [new(12, 57), new(2.5f, 17.5f), new(20, 17.5f)]],
        ['5'] = [[new(18, 57.5f), new(3.5f, 57.5f), new(2.5f, 33), new(10, 36), new(16, 33), new(17.5f, 20), new(16, 6), new(10, 2.5f), new(4, 5), new(2.5f, 12)]],
        ['L'] = [[new(2.5f, 60), new(2.5f, 2.5f), new(20, 2.5f)]],
        ['R'] = [[new(2.5f, 0), new(2.5f, 57.5f), new(14, 57.5f), new(17.5f, 50), new(17.5f, 38), new(14, 31), new(2.5f, 31)], [new(9, 31), new(17, 0)]],

    };

    // Painted a foot at a time along the strip, which a figure's curves need.
    private void Glyph(int paint, float length, int end, char figure, float from, float middle) {

        const float Heavy = 2.6f;
        const float Step = 0.5f;

        var strokes = Strokes[figure];

        for (var row = 0; row < 60; row++) {

            float? open = null;

            for (var z = 0f; z <= 20.5f; z += Step) {

                var at = new float2(z + Step / 2, row + 0.5f);
                var on = z < 20 && strokes.Any(s => Enumerable.Range(0, s.Length - 1).Any(i => Away(at, s[i], s[i + 1]) < Heavy));

                if (on && open is null) {

                    open = z;

                } else if (!on && open is { } since) {

                    Rect(paint, length, end, from + row * Foot, from + (row + 1) * Foot, middle + (since - 10) * Foot, middle + (z - 10) * Foot);
                    open = null;

                }

            }

        }

    }

    private static float Away(float2 p, float2 a, float2 b) {

        var ab = b - a;
        var t = Math.Clamp(float2.Dot(p - a, ab) / float2.Dot(ab, ab), 0, 1);

        return (p - (a + ab * t)).Length();

    }

    private void Rect(int paint, float length, int end, float x0, float x1, float z0, float z1) => Add(paint, length, end, (x0, z0), (x1, z0), (x1, z1), (x0, z1));

    // A shape as the pilot landing over that end sees it.
    private void Add(int paint, float length, int end, params (float X, float Z)[] corners) => _shapes.Add(new Shape([.. corners.Select(c => end > 0 ? new float2(c.X, c.Z) : new float2(length - c.X, -c.Z))], paint));

    // Cuts the strip across wherever a marking starts, ends or bends, and each piece along every edge in it.
    private void Pave(List<(double From, double To, Func<double, int> Under)> lengths, double[] lanes) {

        var cuts = new SortedSet<double>(lengths.SelectMany(l => new[] { l.From, l.To }));

        cuts.UnionWith(_shapes.SelectMany(s => s.Outline.Select(p => Math.Round(p.X, 3))));

        // A slanting edge is cut where it crosses from one lane to the next too.
        foreach (var shape in _shapes) {

            for (var i = 0; i < shape.Outline.Length; i++) {

                var (a, b) = (shape.Outline[i], shape.Outline[(i + 1) % shape.Outline.Length]);

                if (Math.Abs(a.X - b.X) > 0.01f) {

                    cuts.UnionWith(lanes.Where(z => (z - a.Y) * (z - b.Y) < 0).Select(z => Math.Round(a.X + (b.X - a.X) * (z - a.Y) / (b.Y - a.Y), 3)));

                }

            }

        }

        for (var x = Math.Ceiling(lengths[0].From / Stretch) * Stretch; x < lengths[^1].To; x += Stretch) {

            cuts.Add(x);

        }

        var places = cuts.Aggregate(new List<double>(), (list, x) => { if (list.Count == 0 || x - list[^1] > 0.002) { list.Add(x); } return list; });
        var rows = new List<List<Edge>>();

        for (var i = 0; i + 1 < places.Count; i++) {

            rows.Add(Row(places[i], places[i + 1], lengths.First(l => (places[i] + places[i + 1]) / 2 < l.To).Under, lanes));

        }

        for (var i = 0; i < rows.Count; i++) {

            var row = rows[i];
            var before = i > 0 ? rows[i - 1].Select(e => e.Right).ToArray() : [];
            var after = i + 1 < rows.Count ? rows[i + 1].Select(e => e.Left).ToArray() : [];

            for (var e = 0; e + 1 < row.Count; e++) {

                // The neighbours' corners on a shared side are this piece's too, or the ground shows through between them.
                var left = Side(row[e].Left, row[e + 1].Left, before);
                var right = Side(row[e].Right, row[e + 1].Right, after);

                Zip(places[i], left, places[i + 1], right, row[e].Material);

            }

        }

    }

    private List<Edge> Row(double from, double to, Func<double, int> under, double[] lanes) {

        var middle = (from + to) / 2;
        var spans = new List<(double L0, double R0, double L1, double R1, int Material)>();

        foreach (var shape in _shapes) {

            var low = (Left: 0.0, Right: 0.0, Middle: double.MaxValue);
            var high = (Left: 0.0, Right: 0.0, Middle: double.MinValue);

            for (var i = 0; i < shape.Outline.Length; i++) {

                var (a, b) = (shape.Outline[i], shape.Outline[(i + 1) % shape.Outline.Length]);

                if (Math.Min(a.X, b.X) > middle || Math.Max(a.X, b.X) < middle || Math.Abs(a.X - b.X) < 1e-4) {

                    continue;

                }

                double Z(double x) => a.Y + (b.Y - a.Y) * Math.Clamp((x - a.X) / (b.X - (double)a.X), 0, 1);

                var z = Z(middle);

                low = z < low.Middle ? (Z(from), Z(to), z) : low;
                high = z > high.Middle ? (Z(from), Z(to), z) : high;

            }

            if (high.Middle > low.Middle) {

                spans.Add((low.Left, low.Right, high.Left, high.Right, shape.Material));

            }

        }

        spans.Sort((a, b) => (a.L0 + a.R0).CompareTo(b.L0 + b.R0));

        var row = new List<Edge>();
        var next = 0;

        foreach (var span in spans) {

            while (next < lanes.Length && lanes[next] < (span.L0 + span.R0) / 2 - 1e-4) {

                row.Add(new Edge(lanes[next], lanes[next], Under(next)));
                next++;

            }

            while (next < lanes.Length && lanes[next] < (span.L1 + span.R1) / 2 + 1e-4) {

                next++;

            }

            row.Add(new Edge(span.L0, span.R0, span.Material));
            row.Add(new Edge(span.L1, span.R1, under((span.L1 + span.R1) / 2 + 1e-3)));

        }

        for (; next < lanes.Length; next++) {

            row.Add(new Edge(lanes[next], lanes[next], Under(next)));

        }

        int Under(int lane) => under(lane + 1 < lanes.Length ? (lanes[lane] + lanes[lane + 1]) / 2 : lanes[lane]);

        return row;

    }

    private static List<double> Side(double from, double to, double[] others) => [from, .. others.Where(z => z > from + 0.001 && z < to - 0.001).Order(), to];

    // Fills between two sides that may have different numbers of corners.
    private void Zip(double x0, List<double> left, double x1, List<double> right, int material) {

        if (left[^1] - left[0] < 1e-4 && right[^1] - right[0] < 1e-4) {

            return;

        }

        var a = left.Select(z => Corner(x0, z)).ToArray();
        var b = right.Select(z => Corner(x1, z)).ToArray();
        var (i, j) = (0, 0);

        while (i + 1 < a.Length || j + 1 < b.Length) {

            var ahead = i + 1 < a.Length ? (left[i + 1] - left[0]) / Math.Max(left[^1] - left[0], 1e-9) : double.MaxValue;
            var beside = j + 1 < b.Length ? (right[j + 1] - right[0]) / Math.Max(right[^1] - right[0], 1e-9) : double.MaxValue;

            if (ahead <= beside) {

                _mesh.Triangle(a[i], a[i + 1], b[j], material);
                i++;

            } else {

                _mesh.Triangle(a[i], b[j + 1], b[j], material);
                j++;

            }

        }

    }

    private uint Corner(double x, double z, double y = 0) => _mesh.Vertex(new MeshVertex(Place(x, y, z), new float3((float)(x / EarthRadius), 1, 0), new float2((float)(x / Tile), (float)(z / Tile))));

    // Along the curved ground, in the frame of the strip's own threshold.
    private static float3 Place(double x, double y, double z) {

        var place = StripLamps.Curved(x, y, z, EarthRadius);

        return new float3((float)place.X, (float)place.Y, (float)place.Z);

    }

    // The pavement's edge runs down into the ground all round, so that it shows no gap from the side.
    private void Border(double from, double to, double side, int material) {

        var places = new List<double> { from };

        for (var x = Math.Ceiling(from / Stretch + 0.01) * Stretch; x < to - 0.01; x += Stretch) {

            places.Add(x);

        }

        places.Add(to);

        for (var i = 0; i + 1 < places.Count; i++) {

            foreach (var wing in new[] { -1, 1 }) {

                Slope(places[i], wing * side, places[i + 1], wing * side, 0, wing * Skirt, wing > 0, material);

            }

        }

        Slope(from, -side, from, side, -Skirt, 0, true, material);
        Slope(to, -side, to, side, Skirt, 0, false, material);

    }

    private void Slope(double x0, double z0, double x1, double z1, double outX, double outZ, bool turned, int material) {

        var a = Corner(x0, z0);
        var b = Corner(x1, z1);
        var c = Corner(x1 + outX, z1 + outZ, -Buried);
        var d = Corner(x0 + outX, z0 + outZ, -Buried);

        if (turned) {

            _mesh.Triangle(a, c, b, material);
            _mesh.Triangle(a, d, c, material);

        } else {

            _mesh.Triangle(a, b, c, material);
            _mesh.Triangle(a, c, d, material);

        }

    }

    // Their housings, dark by day; what they shine at night the game draws from the same list.
    private void Lamps(string set, RunwayData? strip) {

        var housing = Paint("lamp-housing", new float3(0.3f, 0.3f, 0.3f));

        foreach (var lamp in StripLamps.Of(set, strip).DistinctBy(l => l.Place).Where(l => l.Place.Y > 0.05)) {

            var at = Place(lamp.Place.X, lamp.Place.Y, lamp.Place.Z);
            var half = new float3(lamp.Size, lamp.Size, lamp.Size) / 2;

            _mesh.Box(at - half, at + half, housing);

            // A lamp that hangs higher than its own size stands on a post.
            if (lamp.Place.Y > 2 * lamp.Size) {

                _mesh.Box(Place(lamp.Place.X, 0, lamp.Place.Z) - new float3(0.06f, 0, 0.06f), at + new float3(0.06f, 0, 0.06f), housing);

            }

        }

    }

    // Where the outer glide is flown at: a rectangle 2,286 m short of the threshold and a triangle at 1,981 m, with four lamps each that read its slope (PUB).
    private void AimPoint(string name, bool lakebed) {

        Start();

        var paint = lakebed ? Paint("tar", new float3(0.02f, 0.02f, 0.02f)) : Paint("white", new float3(0.6f, 0.6f, 0.58f));
        const float Apart = (float)StripLamps.AimSpread;

        Flat(paint, (-Apart - 36.5, -15), (-Apart + 36.5, -15), (-Apart + 36.5, 15), (-Apart - 36.5, 15));
        Flat(paint, (Apart - 36.5, -15), (Apart + 36.5, 0), (Apart - 36.5, 15));

        Lamps("aim-point", null);

        Save(name);

    }

    private void Flat(int material, params (double X, double Z)[] corners) {

        var points = corners.Select(c => Corner(c.X, c.Z, Tar)).ToArray();

        for (var i = 1; i + 1 < points.Length; i++) {

            _mesh.Triangle(points[0], points[i + 1], points[i], material);

        }

    }

    // Two lines of black tar down a strip's sides, one across each end, and its number: nothing else marks a strip on the dry lake.
    private void TarLines(RunwayData strip) {

        var tar = Paint("tar", new float3(0.02f, 0.02f, 0.02f));
        var length = (float)strip.Length;
        var half = (float)strip.Width / 2;

        Lines(tar, length, half, (x, z) => (x, z));

        foreach (var (name, end) in new[] { (strip.Name, 1), (strip.Other, -1) }) {

            var number = name.Split(' ')[^1];

            Glyph(tar, length, end, number[0], 60, -17.5f * Foot);
            Glyph(tar, length, end, number[1], 60, 17.5f * Foot);

        }

        foreach (var shape in _shapes) {

            var corners = shape.Outline.OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();

            Flat(tar, (corners[0].X, corners[0].Y), (corners[2].X, corners[2].Y), (corners[3].X, corners[3].Y), (corners[1].X, corners[1].Y));

        }

    }

    // 8 ft wide (EST).
    private void Lines(int tar, double length, double half, Func<double, double, (double, double)> to) {

        const double Line = 8 * Foot;

        for (var x = 0.0; x < length - 1; x += Stretch) {

            var next = Math.Min(x + Stretch, length);

            foreach (var wing in new[] { -1, 1 }) {

                var (near, far) = wing > 0 ? (half - Line, half) : (-half, -half + Line);

                Flat(tar, to(x, near), to(next, near), to(next, far), to(x, far));

            }

        }

        foreach (var x in new[] { 0.0, length - Line }) {

            Flat(tar, to(x, -half + Line), to(x + Line, -half + Line), to(x + Line, half - Line), to(x, half - Line));

        }

    }

    // The two of the lake's other strips that cross it whole, 15/33 and 18/36, by the ends OpenStreetMap gives them (ODbL), in the frame of the one the Shuttle lands on.
    private void Lakebed(RunwayData strip) {

        Start();

        var tar = Paint("tar", new float3(0.03f, 0.03f, 0.03f));
        var heading = strip.HeadingDeg * Math.PI / 180;

        (double, double)[][] others = [

            [(34.8986436, -117.8502133), (34.9765445, -117.8711326)],
            [(34.9342687, -117.8710981), (34.9942008, -117.8457419)],

        ];

        foreach (var ends in others) {

            var (a, b) = (Local(ends[0]), Local(ends[1]));
            var way = new double2(b.X - a.X, b.Y - a.Y);
            var length = Math.Sqrt(way.X * way.X + way.Y * way.Y);

            way /= length;
            Lines(tar, length, 45.7, (x, z) => (a.X + way.X * x - way.Y * z, a.Y + way.Y * x + way.X * z));

        }

        Save("rogers-others");

        double2 Local((double Lat, double Lon) place) {

            var up = TerrainSites.Direction(strip.LatitudeDeg * Math.PI / 180, strip.LongitudeDeg * Math.PI / 180);
            var east = double3.Normalize(double3.Cross(double3.UnitY, up));
            var ahead = double3.Cross(up, east) * Math.Cos(heading) + east * Math.Sin(heading);
            var at = TerrainSites.Direction(place.Lat * Math.PI / 180, place.Lon * Math.PI / 180);
            var angle = Math.Acos(Math.Clamp(double3.Dot(at, up), -1, 1));
            var flat = new double2(double3.Dot(at, ahead), double3.Dot(at, double3.Cross(ahead, up)));

            return flat / Math.Max(Math.Sin(angle), 1e-12) * angle * EarthRadius;

        }

    }

    private int Surface(string texture, string name, float4 color) {

        if (!_surfaces.TryGetValue(texture, out var like)) {

            var material = TextureSets.Load(_mesh, name, Path.Combine(_textures, texture), 1024);

            material.BaseColor = color;

            _surfaces[texture] = material;

            return _mesh.AddMaterial(material);

        }

        return _mesh.AddMaterial(new MaterialData {

            Name = name,

            BaseColor = color,
            BaseColorTexture = like.BaseColorTexture,
            MetallicRoughnessTexture = like.MetallicRoughnessTexture,
            NormalTexture = like.NormalTexture,
            OcclusionTexture = like.OcclusionTexture,

        });

    }

    private int Paint(string name, float3 color) {

        if (!_paints.TryGetValue(name, out var paint)) {

            _paints[name] = paint = _mesh.AddMaterial(new MaterialData { Name = name, BaseColor = new float4(color, 1), Metallic = 0, Roughness = 0.75f });

        }

        return paint;

    }

    private void Save(string name) => new PartWriter(_root, _ => false).Save($"site/runways/{name}", _mesh.Build(name));

}
