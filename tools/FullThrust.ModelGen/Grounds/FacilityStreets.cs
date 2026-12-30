using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Grounds;

// Streets seen from close by: carriageways with their kerbs and lines, footways, and car parks with what stands on them, laid over the ground as it lies.
public sealed partial class FacilityMesh {

    private const float KerbHigh = 0.14f;
    private const float KerbWide = 0.22f;

    // Of a parked car's place, and the lane it is reached by.
    private const float StallWide = 2.75f;
    private const float StallDeep = 5.2f;
    private const float Aisle = 6.6f;

    private readonly record struct Street(float2[] Line, float Half, string Kind);

    private Func<float2, double> _ground = null!;

    private int Tarmac => Painted("asphalt_04", new float3(0.115f, 0.113f, 0.11f), 1, 0);

    private int Pavement => Painted("concrete_floor_worn_001", new float3(0.33f, 0.32f, 0.295f), 1, 0);

    private int WhiteLine => Plain("line-white", new float3(0.62f, 0.62f, 0.6f), 0.6f);

    private int YellowLine => Plain("line-yellow", new float3(0.62f, 0.38f, 0.05f), 0.6f);

    public void Streets(IReadOnlyList<MapFeature> features, Func<float2, double> ground) {

        _ground = ground;

        var random = new Random(7);
        var streets = features.Where(f => f["highway"] is "secondary" or "residential" or "service" && f.Outline.Length > 1).Select(f => new Street(f.Outline, f["highway"] switch { "secondary" => (f.Number("lanes") ?? 2) * 1.83f + 1.4f, "residential" => 3.4f, _ => f["service"] is "driveway" or "alley" ? 2.3f : 3 }, f["highway"])).ToArray();

        foreach (var street in streets) {

            var line = Fine(street.Line, 6);
            var lift = street.Kind switch { "secondary" => 0.11f, "residential" => 0.09f, _ => 0.07f };

            Strip(line, -street.Half, lift, street.Half, lift, Tarmac, 4);

            // Lines and kerbs stop for whatever crosses them.
            void Mark(float off, float wide, int paint) {

                foreach (var run in Runs(line, off, p => Crossed(p, street, streets, 1.5f, s => s.Kind != "service"))) {

                    Strip(run, off - wide / 2, lift + 0.02f, off + wide / 2, lift + 0.02f, paint, 1);

                }

            }

            if (street.Kind == "secondary") {

                Mark(-0.16f, 0.12f, YellowLine);
                Mark(0.16f, 0.12f, YellowLine);
                Mark(1.3f - street.Half, 0.13f, WhiteLine);
                Mark(street.Half - 1.3f, 0.13f, WhiteLine);

            }

            if (street.Kind != "residential") {

                continue;

            }

            foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

                foreach (var run in Runs(line, side * (street.Half + 0.1f), p => Crossed(p, street, streets, 0.2f, _ => true))) {

                    var (near, far) = (side * street.Half, side * (street.Half + KerbWide));

                    Strip(run, near, 0, near, KerbHigh + lift, Pavement, 2.7f, side < 0);
                    Strip(run, Math.Min(near, far), KerbHigh + lift, Math.Max(near, far), KerbHigh + lift, Pavement, 2.7f);
                    Strip(run, far, 0, far, KerbHigh + lift, Pavement, 2.7f, side > 0);

                }

            }

            foreach (var run in Runs(line, street.Half + 1.3f, p => Crossed(p, street, streets, 1.5f, _ => true))) {

                for (var i = 3; i < run.Length - 1; i += 7) {

                    var along = float2.Normalize(run[i] - run[i - 1]);

                    Lamp(run[i] + Right(along) * (street.Half + 1.3f), -Right(along));

                }

            }

        }

        foreach (var walk in features.Where(f => f["highway"] is "footway" or "pedestrian" && f.Outline.Length > 1 && !f.Closed)) {

            var line = Fine(walk.Outline, 6);

            if (walk["footway"] == "crossing") {

                Crossing(line);

                continue;

            }

            Strip(line, -0.95f, 0.06f, 0.95f, 0.06f, Pavement, 2.7f);

        }

        foreach (var park in features.Where(f => f["amenity"] == "parking" && f.Closed && f["parking"] is not ("multi-storey" or "underground"))) {

            Park(Turned(PavingReader.Open(park.Outline)), streets, random);

        }

    }

    private static float2 Right(float2 along) => new(-along.Y, along.X);

    private float3 Lie(float2 p, float lift) => _plane.Point(p, _ground(p) + lift);

    // With no two points further apart than this.
    private static float2[] Fine(float2[] line, float step) {

        var made = new List<float2> { line[0] };

        for (var i = 1; i < line.Length; i++) {

            var count = Math.Max((int)MathF.Ceiling((line[i] - line[i - 1]).Length() / step), 1);

            for (var s = 1; s <= count; s++) {

                made.Add(float2.Lerp(line[i - 1], line[i], (float)s / count));

            }

        }

        return [.. made.Where((p, i) => i == 0 || (p - made[i - 1]).Length() > 0.05f)];

    }

    // Beside a line at every one of its points, by so many metres to the right, with its corners mitred.
    private static float2 Beside(float2[] line, int i, float off) {

        var before = i > 0 ? float2.Normalize(line[i] - line[i - 1]) : float2.Normalize(line[1] - line[0]);
        var after = i < line.Length - 1 ? float2.Normalize(line[i + 1] - line[i]) : before;
        var middle = Right(before) + Right(after);
        var length = middle.Length();

        return length < 0.7f ? line[i] + Right(after) * off : line[i] + middle / length * (off * 2 / length);

    }

    // A band between two lines beside another, each at a height of its own.
    private void Strip(float2[] line, float left, float leftLift, float right, float rightLift, int material, float tile, bool turned = false) {

        var gone = 0f;

        for (var i = 0; i + 1 < line.Length; i++) {

            var next = gone + (line[i + 1] - line[i]).Length();
            var (a, b) = (Lie(Beside(line, i, left), leftLift), Lie(Beside(line, i, right), rightLift));
            var (c, d) = (Lie(Beside(line, i + 1, right), rightLift), Lie(Beside(line, i + 1, left), leftLift));
            var wide = right - left + rightLift - leftLift;
            var (ua, ub, uc, ud) = (new float2(0, gone), new float2(wide, gone), new float2(wide, next), new float2(0, next));

            if (turned) {

                (a, b, c, d) = (d, c, b, a);
                (ua, ub, uc, ud) = (ud, uc, ub, ua);

            }

            Flat(a, b, c, ua, ub, uc, material, tile);
            Flat(a, c, d, ua, uc, ud, material, tile);
            gone = next;

        }

    }

    // The stretches of a line beside which nothing is in the way.
    private static List<float2[]> Runs(float2[] line, float off, Func<float2, bool> blocked) {

        var fine = Fine(line, 1.5f);
        var runs = new List<float2[]>();
        var run = new List<float2>();

        for (var i = 0; i <= fine.Length; i++) {

            if (i < fine.Length && !blocked(Beside(fine, i, off))) {

                run.Add(fine[i]);

                continue;

            }

            if (run.Count > 2) {

                runs.Add(Straightened(run));

            }

            run.Clear();

        }

        return runs;

    }

    // Without the points a straight stretch does not need.
    private static float2[] Straightened(List<float2> line) {

        var made = new List<float2> { line[0] };

        for (var i = 1; i < line.Count - 1; i++) {

            var bend = float2.Dot(float2.Normalize(line[i] - made[^1]), float2.Normalize(line[i + 1] - line[i]));

            if (bend < 0.9999f || (line[i + 1] - made[^1]).Length() > 6) {

                made.Add(line[i]);

            }

        }

        return [.. made, line[^1]];

    }

    // Whether another street lies there; one that only carries this one on does not count.
    private static bool Crossed(float2 p, in Street own, Street[] streets, float margin, Func<Street, bool> counts) {

        foreach (var other in streets) {

            if (other == own || !counts(other)) {

                continue;

            }

            for (var i = 0; i + 1 < other.Line.Length; i++) {

                if (Distance(p, other.Line[i], other.Line[i + 1]) < other.Half + margin && MathF.Abs(float2.Dot(float2.Normalize(other.Line[i + 1] - other.Line[i]), Heading(own.Line, p))) < 0.9f) {

                    return true;

                }

            }

        }

        return false;

    }

    // Which way a line runs where it is closest.
    private static float2 Heading(float2[] line, float2 p) {

        var best = Enumerable.Range(0, line.Length - 1).MinBy(i => Distance(p, line[i], line[i + 1]));

        return float2.Normalize(line[best + 1] - line[best]);

    }

    private void Crossing(float2[] line) {

        for (var i = 0; i + 1 < line.Length; i++) {

            var length = (line[i + 1] - line[i]).Length();
            var along = (line[i + 1] - line[i]) / length;

            for (var x = 0.3f; x + 0.5f < length; x += 1.1f) {

                Strip([line[i] + along * x, line[i] + along * (x + 0.5f)], -1.4f, 0.135f, 1.4f, 0.135f, WhiteLine, 1);

            }

        }

    }

    private void Lamp(float2 at, float2 toward) {

        const float High = 8.5f;

        var foot = Lie(at, 0);
        var arm = new float3(toward.X, 0, toward.Y);
        var black = Plain("lamp-post", new float3(0.03f, 0.031f, 0.033f), 0.5f, 0.3f);

        Mesh.Pipe(foot - Up(0.5f), foot + Up(High), 0.08f, black, 6);
        Mesh.Pipe(foot + Up(High - 0.06f), foot + Up(High - 0.06f) + arm * 1.7f, 0.06f, black, 4);

    }

    private void Park(float2[] ring, Street[] streets, Random random) {

        foreach (var (a, b, c) in Triangles(ring)) {

            var (pa, pb, pc) = (Lie(a, 0.05f), Lie(b, 0.05f), Lie(c, 0.05f));
            var over = float3.Cross(pb - pa, pc - pa).Y > 0;

            Flat(pa, over ? pb : pc, over ? pc : pb, a, over ? b : c, over ? c : b, Tarmac, 4);

        }

        var taken = new List<(float2 Middle, int Row)>();
        var edges = Enumerable.Range(0, ring.Length).Select(i => (A: ring[i], B: ring[(i + 1) % ring.Length])).OrderByDescending(e => (e.B - e.A).Length()).ToArray();
        var row = 0;

        // Round the edge first, then in double rows alongside the longest.
        foreach (var (a, b) in edges.Where(e => (e.B - e.A).Length() > 9)) {

            var along = float2.Normalize(b - a);
            var inward = Inside(ring, (a + b) / 2 + Right(along) * 0.5f) ? Right(along) : -Right(along);

            Row(a, along, (b - a).Length(), inward, 0.6f, true);

        }

        var (from, to) = edges[0];
        var way = float2.Normalize(to - from);
        var deep = Inside(ring, (from + to) / 2 + Right(way) * 0.5f) ? Right(way) : -Right(way);

        for (var x = StallDeep * 2 + Aisle; x < 200; x += StallDeep * 2 + Aisle) {

            Row(from + deep * x - way * 150, way, (to - from).Length() + 300, deep, 0, false);
            Row(from + deep * x - way * 150, way, (to - from).Length() + 300, -deep, 0, false);

        }

        void Row(float2 start, float2 along, float length, float2 inward, float inset, bool edge) {

            row++;

            for (var x = 1f; x + StallWide < length; x += StallWide) {

                var foot = start + along * x + inward * inset;
                var middle = foot + along * (StallWide / 2) + inward * (StallDeep / 2);
                var head = foot + along * (StallWide / 2) + inward * (StallDeep + (edge ? Aisle * 0.6f : 0));

                if (!Inside(ring, middle) || !Inside(ring, head) || !edge && Edge(middle) < StallDeep + Aisle * 0.8f || taken.Exists(t => t.Row != row && (t.Middle - middle).Length() < (edge ? 6.5f : StallDeep - 0.3f)) || streets.Any(s => Enumerable.Range(0, s.Line.Length - 1).Any(i => Distance(middle, s.Line[i], s.Line[i + 1]) < s.Half + StallDeep / 2 - 0.3f))) {

                    continue;

                }

                taken.Add((middle, row));

                foreach (var side in (ReadOnlySpan<float>)[0, StallWide]) {

                    Strip([foot + along * side, foot + along * side + inward * StallDeep], -0.055f, 0.1f, 0.055f, 0.1f, WhiteLine, 1);

                }

                if (random.NextDouble() < 0.66) {

                    Car(middle + along * (0.3f * (float)random.NextDouble() - 0.15f) + inward * (0.5f * (float)random.NextDouble() - 0.35f), random.Next(4) == 0 ? inward : -inward, random);

                }

            }

        }

        float Edge(float2 p) => edges.Min(e => Distance(p, e.A, e.B));

    }

    private static readonly (string Name, float3 Color)[] Paints = [("white", new(0.66f, 0.66f, 0.65f)), ("white", new(0.66f, 0.66f, 0.65f)), ("silver", new(0.36f, 0.37f, 0.38f)), ("grey", new(0.10f, 0.105f, 0.11f)), ("black", new(0.02f, 0.02f, 0.022f)), ("black", new(0.02f, 0.02f, 0.022f)), ("red", new(0.32f, 0.02f, 0.018f)), ("blue", new(0.03f, 0.07f, 0.2f))];

    // Side views from the nose back, as metres along and up: the body, and the windows' foot and head.
    private static readonly (float2[] Body, float[] Cabin, float High, float Half)[] Cars = [

        ([new(2.35f, 0.3f), new(2.38f, 0.72f), new(1.15f, 0.98f), new(-1.75f, 1.02f), new(-2.3f, 0.95f), new(-2.35f, 0.3f)], [1.2f, 0.3f, -1.05f, -1.95f], 1.46f, 0.92f),
        ([new(2.35f, 0.35f), new(2.38f, 0.95f), new(1.2f, 1.12f), new(-2.2f, 1.16f), new(-2.35f, 1.1f), new(-2.35f, 0.35f)], [1.25f, 0.55f, -1.75f, -2.25f], 1.74f, 0.95f),
        ([new(2.8f, 0.45f), new(2.84f, 1.08f), new(1.45f, 1.24f), new(-2.8f, 1.2f), new(-2.85f, 0.45f)], [1.5f, 0.8f, -0.95f, -1.2f], 1.92f, 1),

    ];

    private void Car(float2 at, float2 nose, Random random) {

        var (body, cabin, high, half) = Cars[random.Next(Cars.Length)];
        var (name, color) = Paints[random.Next(Paints.Length)];
        var paint = Plain("car-" + name, color, 0.28f);
        var tyre = Plain("tyre", new float3(0.018f, 0.018f, 0.018f), 0.85f);
        var window = Glass;
        var foot = Lie(at, 0.06f);
        var (ahead, across) = (new float3(nose.X, 0, nose.Y), new float3(-nose.Y, 0, nose.X));

        float3 At(float x, float y, float z) => foot + ahead * x + Up(y) + across * z;

        void Face(float3 a, float3 b, float3 c, float3 d, int material) => Sheet(d, c, b, a, material, float2.Zero, new float2(1, 1));

        for (var i = 0; i + 1 < body.Length; i++) {

            var (a, b) = (body[i], body[i + 1]);

            Face(At(a.X, a.Y, -half), At(a.X, a.Y, half), At(b.X, b.Y, half), At(b.X, b.Y, -half), paint);

        }

        var (sill, slim) = (1.02f * body[2].Y, half - 0.24f);

        foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

            float3 To(float x, float y, float z) => At(x, y, side * z);

            void Fan(float3 a, float3 b, float3 c, int material) => Flat(a, side > 0 ? b : c, side > 0 ? c : b, float2.Zero, float2.Zero, float2.Zero, material, 1);

            for (var i = 1; i + 1 < body.Length; i++) {

                Fan(To(body[0].X, body[0].Y, half), To(body[i].X, body[i].Y, half), To(body[i + 1].X, body[i + 1].Y, half), paint);

            }

            Fan(To(cabin[0], sill, half - 0.05f), To(cabin[1], high, slim), To(cabin[3], sill, half - 0.05f), window);
            Fan(To(cabin[3], sill, half - 0.05f), To(cabin[1], high, slim), To(cabin[2], high, slim), window);

            foreach (var axle in (ReadOnlySpan<float>)[body[0].X * 0.62f, -body[0].X * 0.6f]) {

                for (var i = 1; i < 7; i++) {

                    float3 Rim(int k) => To(axle + 0.36f * MathF.Cos(k * MathF.Tau / 8), 0.36f + 0.36f * MathF.Sin(k * MathF.Tau / 8), half + 0.015f);

                    Fan(Rim(0), Rim(i), Rim(i + 1), tyre);

                }

            }

        }

        Face(At(cabin[0], sill, half - 0.05f), At(cabin[1], high, slim), At(cabin[1], high, -slim), At(cabin[0], sill, 0.05f - half), window);
        Face(At(cabin[3], sill, 0.05f - half), At(cabin[2], high, -slim), At(cabin[2], high, slim), At(cabin[3], sill, half - 0.05f), window);
        Face(At(cabin[1], high, -slim), At(cabin[1], high, slim), At(cabin[2], high, slim), At(cabin[2], high, -slim), paint);

    }

}
