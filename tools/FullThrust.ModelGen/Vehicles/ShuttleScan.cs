using System.Globalization;
using System.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Vehicles;

// Places are in the orbiter stage's frame: metres, x to the belly, y to the nose from station Xo 1613.5, z to starboard, x = 0 at Zo 400.
public sealed class ShuttleScan {

    // `Skin` is an outer face laid anew in the state at rest, and `Seat` brings the scanned rest of the part in behind it.
    public sealed record Part(string Name, Shell Shell, Matrix4x4 Rest, Vector3 Pivot, int Faces, int Texture, Shell? Skin = null, Func<Vector3, Vector3>? Seat = null);

    // Straightens the museum's floor and heading out; worked out from the scan's own symmetry, its bay doors' ridge and the published stations of nose, body flap and fin.
    private static readonly Matrix4x4 Place = new(
        -0.01490363f, -0.00642787f, -0.99986827f, 0,
        -0.99861495f, 0.05055874f, 0.01455992f, 0,
        0.05045849f, 0.9987004f, -0.00717248f, 0,
        -1.799f, 16.35f, -0.0055f, 1);

    // Where each main and orbital engine is hung, and which way its nozzle looks.
    private static readonly (Vector3 At, Vector3 Way)[] MainEngines = [
        (new(-1.092f, 4.280f, 0), Way(16, 0)),
        (new(1.457f, 3.691f, -1.346f), Way(10, -3.5f)),
        (new(1.457f, 3.691f, 1.346f), Way(10, 3.5f)),
    ];

    private static readonly (Vector3 At, Vector3 Way)[] OrbitalEngines = [
        (new(-2.337f, 2.426f, -2.235f), Way(15.82f, -6.5f)),
        (new(-2.337f, 2.426f, 2.235f), Way(15.82f, 6.5f)),
    ];

    // Ends of the payload bay doors, and their hinge.
    public const float BayAft = 8.33f;
    public const float BayFore = 26.39f;
    public const float Sill = -0.508f;
    public const float BayWidth = 2.682f;

    public Scan Scan { get; }

    public SurfaceBaker Baker { get; }

    public Shell Hull { get; private set; }

    public List<Part> Parts { get; } = [];

    // Sheets of a few faces, which would go for crumbs.
    private readonly Shell _added = new();

    public ShuttleScan(string folder) {

        Scan = new Scan(Path.Combine(folder, "SShuttle_Exterior-Medium_resolution.obj"), Path.Combine(folder, "SShuttle_Exterior-Medium_resolution.jpg"), Place);
        Baker = new SurfaceBaker(Scan);
        Hull = Scan.Shell();

        foreach (var side in new[] { -1, 1 }) {

            var (hole, ring) = (Across(10.68f, 14.72f, side * 2.56f, side * 4.33f), Across(10, 14.87f, side * 2.3f, side * 4.86f));

            Baker.Openings.Add(new Opening(Scan, Baker, hole, ring, new Vector3(0, 0, side * -4.72f)));

        }

        Baker.Openings.Add(new Opening(Scan, Baker, new Stretch(31.1f, 34.2f, -0.58f, 0.58f), new Stretch(30.95f, 34.28f, -0.87f, 0.87f, 0.17f), new Vector3(0, -3.4f, 0)));

        Engines();
        Belly();
        Gear();
        Surfaces();
        BayDoors();

        // The wheel wells' photographed clutter reaches up into the payload bay.
        Hull.Take(p => Least(p.Y - 7.9f, 26.3f - p.Y, p.X - Sill, 2.42f - new Vector2(p.X, p.Z).Length()));
        Hull.Take(p => Least(p.Y - 9.9f, 15.6f - p.Y, p.X - Sill, 2.25f - p.X, 2.52f - MathF.Abs(p.Z)));

        Wells();
        Windows();

        Hull.Tidy(60);
        Hull.Add(_added);

    }

    private static Stretch Across(float aft, float fore, float z0, float z1) => new(aft, fore, MathF.Min(z0, z1), MathF.Max(z0, z1));

    private static Vector3 Way(float pitch, float yaw) {

        var (p, y) = (pitch * MathF.PI / 180, yaw * MathF.PI / 180);

        return Vector3.Normalize(new Vector3(-MathF.Sin(p), -MathF.Cos(p) * MathF.Cos(y), MathF.Cos(p) * MathF.Sin(y)));

    }

    private static float Least(params ReadOnlySpan<float> values) {

        var least = values[0];

        foreach (var value in values) {

            least = MathF.Min(least, value);

        }

        return least;

    }

    // A value read off a table of (at, value) in rising order.
    private static float Read(float at, params ReadOnlySpan<(float At, float Value)> table) {

        if (at <= table[0].At) {

            return table[0].Value;

        }

        for (var i = 1; i < table.Length; i++) {

            if (at <= table[i].At) {

                return float.Lerp(table[i - 1].Value, table[i].Value, (at - table[i - 1].At) / (table[i].At - table[i - 1].At));

            }

        }

        return table[^1].Value;

    }

    private void Engines() {

        foreach (var (at, way) in MainEngines) {

            Hull.Take(p => {

                var along = Vector3.Dot(p - at, way);
                var off = Vector3.Distance(p - at, way * along);

                return MathF.Max(Least(along - 1.51f, 1.31f - off, 5 - along), Least(along - 0.4f, 0.53f - off, 5 - along));

            });

            Ring(at + way * 1.3f, way, 0.62f);

        }

        foreach (var (at, way) in OrbitalEngines) {

            Hull.Take(p => {

                var along = Vector3.Dot(p - at, way);
                var off = Vector3.Distance(p - at, way * along);

                return MathF.Max(Least(along - 0.17f, 0.72f - off, 3 - along), Least(along - 0.02f, 0.26f - off, 3 - along));

            });

            Ring(at + way * 0.06f, way, 0.3f);

        }

    }

    // A dark disc behind the hole that a nozzle comes out of.
    private void Ring(Vector3 at, Vector3 way, float radius) {

        const int Sides = 24;

        var side = Vector3.Normalize(Vector3.Cross(way, Vector3.UnitZ));
        var up = Vector3.Cross(way, side);
        var first = _added.Points.Count;

        _added.Points.Add(at);

        for (var i = 0; i < Sides; i++) {

            var (sin, cos) = MathF.SinCos(MathF.Tau * i / Sides);

            _added.Points.Add(at + (side * cos + up * sin) * radius);
            _added.Faces.Add((first, first + 1 + i, first + 1 + (i + 1) % Sides));

        }

    }

    // Dark walls behind the wheel wells, and clean belly about their holes: the scanner saw neither past the open doors.
    private void Wells() {

        void Box(Opening opening, float roof) {

            const int Steps = 8;

            var (aft, fore, inner, outer) = (opening.Hole.Aft, opening.Hole.Fore, opening.Hole.Left, opening.Hole.Right);

            for (var i = 0; i < Steps; i++) {

                var (y0, y1) = (float.Lerp(aft, fore, (float)i / Steps), float.Lerp(aft, fore, (float)(i + 1) / Steps));

                _added.Quad(new Vector3(roof, y0, inner), new Vector3(roof, y1, inner), new Vector3(roof, y1, outer), new Vector3(roof, y0, outer));
                _added.Quad(opening.At(y0, inner, 0), opening.At(y1, inner, 0), new Vector3(roof, y1, inner), new Vector3(roof, y0, inner));
                _added.Quad(new Vector3(roof, y0, outer), new Vector3(roof, y1, outer), opening.At(y1, outer, 0), opening.At(y0, outer, 0));

            }

            for (var i = 0; i < Steps; i++) {

                var (z0, z1) = (float.Lerp(inner, outer, (float)i / Steps), float.Lerp(inner, outer, (float)(i + 1) / Steps));

                _added.Quad(opening.At(aft, z0, 0), new Vector3(roof, aft, z0), new Vector3(roof, aft, z1), opening.At(aft, z1, 0));
                _added.Quad(opening.At(fore, z1, 0), new Vector3(roof, fore, z1), new Vector3(roof, fore, z0), opening.At(fore, z0, 0));

            }

        }

        foreach (var opening in Baker.Openings) {

            // A door's thickness deep in the hole, and further about it, where hinges and seals hang on.
            Hull.Take(p => Least(opening.Ring.Inside(p), p.X - opening.At(p.Y, p.Z, opening.Hole.Inside(p) > 0 ? DoorThick + 0.015f : 0.1f).X, opening.At(p.Y, p.Z, 0).X + 0.6f - p.X));
            Hull.Add(Lay(opening, opening.Ring.Wider(0.01f), opening.Hole));

        }

        foreach (var opening in Baker.Openings) {

            Box(opening, opening.Hole.Aft > 26 ? 1.45f : 1.85f);
            Seal(opening, _added);

        }

        // Small holes beside the rings, where the doors' links stood.
        foreach (var (at, stretch) in new[] { (0, Across(11.2f, 13.6f, -4.84f, -4.95f)), (1, Across(11.2f, 13.6f, 4.84f, 4.95f)) }) {

            _added.Add(Lay(Baker.Openings[at], stretch, null));

        }

    }

    private const float DoorThick = 0.05f;

    // Belly over a stretch as the opening's own shape has it, but for its hole.
    private static Shell Lay(Opening opening, Stretch all, Stretch? hole) {

        const float Step = 0.2f;

        static float[] Lines(float from, float to, float? low, float? high) {

            var ends = new[] { from, low ?? from, high ?? to, to };
            var lines = new List<float> { from };

            for (var i = 0; i < 3; i++) {

                var count = (int)MathF.Ceiling((ends[i + 1] - ends[i]) / Step);

                for (var j = 1; j <= count; j++) {

                    lines.Add(float.Lerp(ends[i], ends[i + 1], (float)j / count));

                }

            }

            return [.. lines];

        }

        var shell = new Shell();
        // What reaches beyond the ring dips under the skin that stays.
        Vector3 At(float y, float z) {

            z = Math.Clamp(z, all.Left + all.Drawn(y), all.Right - all.Drawn(y));

            return opening.At(y, z, opening.Ring.Inside(new Vector3(0, y, z)) < -0.001f ? 0.005f : 0);

        }

        var (ys, zs) = (Lines(all.Aft, all.Fore, hole?.Aft, hole?.Fore), Lines(all.Left, all.Right, hole?.Left, hole?.Right));

        for (var i = 0; i + 1 < ys.Length; i++) {

            for (var j = 0; j + 1 < zs.Length; j++) {

                if (hole?.Inside(new Vector3(0, (ys[i] + ys[i + 1]) / 2, (zs[j] + zs[j + 1]) / 2)) > 0) {

                    continue;

                }

                shell.Quad(At(ys[i], zs[j]), At(ys[i + 1], zs[j]), At(ys[i + 1], zs[j + 1]), At(ys[i], zs[j + 1]));

            }

        }

        return shell;

    }

    // A narrow frame that the shut doors lie on, so that nothing shows through their gaps.
    private static void Seal(Opening opening, Shell shell) {

        const int Steps = 20;

        var (hole, inner) = (opening.Hole, opening.Hole.Wider(-0.03f));

        static Vector2[] Corners(Stretch s) => [new(s.Aft, s.Left), new(s.Fore, s.Left), new(s.Fore, s.Right), new(s.Aft, s.Right)];

        var (outside, inside) = (Corners(hole), Corners(inner));

        for (var i = 0; i < 4 * Steps; i++) {

            var (side, next, share, end) = (i / Steps, (i / Steps + 1) % 4, (float)(i % Steps) / Steps, (float)(i % Steps + 1) / Steps);

            Vector3 At(Vector2[] corners, float along) {

                var at = Vector2.Lerp(corners[side], corners[next], along);

                return opening.At(at.X, at.Y, DoorThick + 0.008f);

            }

            shell.Quad(At(outside, share), At(outside, end), At(inside, end), At(inside, share));

        }

    }

    // A shut door's outer face with its edges.
    private static Shell Leaf(Opening opening, Stretch all) {

        const int Steps = 20;

        var shell = Lay(opening, all, null);
        Vector2[] corners = [new(all.Aft, all.Left), new(all.Aft, all.Right), new(all.Fore, all.Right), new(all.Fore, all.Left)];

        for (var i = 0; i < 4 * Steps; i++) {

            var (from, to) = (corners[i / Steps], corners[(i / Steps + 1) % 4]);
            var (a, b) = (Vector2.Lerp(from, to, (float)(i % Steps) / Steps), Vector2.Lerp(from, to, (float)(i % Steps + 1) / Steps));

            shell.Quad(opening.At(a.X, a.Y, 0), opening.At(b.X, b.Y, 0), opening.At(b.X, b.Y, DoorThick), opening.At(a.X, a.Y, DoorThick));

        }

        return shell;

    }

    // Flat glass in place of what the scanner saw through it.
    private void Windows() {

        const float Set = 0.015f;

        foreach (var pane in ShuttleGlass.Panes) {

            Hull.Take(p => {

                var height = pane.Height(p);

                return MathF.Max(Least(pane.Inside(p) + 0.002f, 0.07f - height, height + 0.6f), Least(pane.Inside(p) + 0.12f, -0.1f - height, height + 0.9f));

            });

            var first = _added.Points.Count;
            var corners = pane.Corners.Select(c => c + Vector3.Normalize(c - pane.Middle) * 0.03f - pane.Normal * Set).ToArray();

            _added.Points.Add(pane.Middle - pane.Normal * Set);
            _added.Points.AddRange(corners);

            for (var i = 0; i < corners.Length; i++) {

                var (a, b) = (first + 1 + i, first + 1 + (i + 1) % corners.Length);

                _added.Faces.Add(pane.Turned ? (first, b, a) : (first, a, b));

            }

        }

    }

    // The hull with the drag chute's door left out of its housing, or without the housing, as they flew before 1992.
    public Shell HullOf(bool chute) {

        const float Head = -3.92f;
        const float Foot = -3.3f;
        const float Floor = -3.03f;
        const float Aft = 2.2f;
        const float Half = 0.385f;
        const float Slope = 0.41f;
        const float Panel = 2.42f;

        var hull = new Shell { Points = [.. Hull.Points], Faces = [.. Hull.Faces] };

        if (chute) {

            var door = hull.Take(p => Least(Panel - p.Y, p.Y - Aft, p.X + 3.905f, Foot - p.X, 0.42f - MathF.Abs(p.Z)));

            hull.Quad(new Vector3(-3.9f, Panel - 0.002f, -Half), new Vector3(Foot, Panel - 0.002f, -Half), new Vector3(Foot, Panel - 0.002f, Half), new Vector3(-3.9f, Panel - 0.002f, Half));
            Parts.Add(new Part("chute-door", door, Matrix4x4.Identity, new Vector3(-3.62f, 2.35f, 0), 600, 256));

            return hull;

        }

        var fore = 2.28f + (Foot - Head) / Slope;

        hull.Take(p => Least(p.X - Head - Slope * (p.Y - 2.28f), Read(p.Y, (Aft, -3.25f), (3.2f, Floor)) - p.X, p.Y - Aft, fore - p.Y, 0.46f - MathF.Abs(p.Z)));

        hull.Quad(new Vector3(Head, 2.28f, Half), new Vector3(Head, 2.28f, -Half), new Vector3(Foot, fore, -Half), new Vector3(Foot, fore, Half));
        hull.Quad(new Vector3(Foot, fore, Half), new Vector3(Foot, fore, -Half), new Vector3(Floor, fore, -Half), new Vector3(Floor, fore, Half));

        return hull;

    }

    // The two doors over the tank's pipes stand open in the museum, turned in flat against the belly.
    private void Belly() {

        const float Aft = 6.36f;
        const float Fore = 7.74f;
        const float Half = 1.4f;
        const float Out = 2.66f;

        Hull.Take(p => Least(p.X - 3.28f, p.Y - Aft, Fore - p.Y, Half - MathF.Abs(p.Z)));

        float Depth(float y, float z) {

            var (face, share) = Baker.Nearest(new Vector3(3.5f, y, z), Vector3.UnitX, 0.8f);
            var corners = Scan.Corners;
            var (a, b, c) = (Scan.Points[corners[face * 3]], Scan.Points[corners[face * 3 + 1]], Scan.Points[corners[face * 3 + 2]]);

            return (a + (b - a) * share.X + (c - a) * share.Y).X;

        }

        Vector3 Skin(float y, float z, float inward) => new(float.Lerp(Depth(Aft - 0.08f, z), Depth(Fore + 0.08f, z), (y - Aft + 0.08f) / (Fore - Aft + 0.16f)) - inward, y, z);

        void Sheet(Shell shell, float z0, float z1, float y0, float y1, float inward, bool inside) {

            const int Steps = 10;

            for (var i = 0; i < Steps; i++) {

                var (from, to) = (float.Lerp(z0, z1, (float)i / Steps), float.Lerp(z0, z1, (float)(i + 1) / Steps));
                var (a, b, c, d) = (Skin(y0, from, inward), Skin(y1, from, inward), Skin(y1, to, inward), Skin(y0, to, inward));

                if (inside) {

                    shell.Quad(d, c, b, a);

                } else {

                    shell.Quad(a, b, c, d);

                }

            }

        }

        Sheet(_added, -Half, Half, Aft, Fore, 0, false);

        foreach (var side in new[] { -1, 1 }) {

            const float Deep = 0.05f;

            var (inner, outer) = (side * 1.37f, side * (Out - 0.02f));
            var (low, high) = (MathF.Min(inner, outer), MathF.Max(inner, outer));
            var (aft, fore) = (6.4f, 7.7f);
            var door = new Shell();

            Sheet(door, low, high, aft, fore, 0, false);
            Sheet(door, low, high, aft, fore, Deep, true);

            foreach (var (from, to) in new[] { (new Vector2(aft, low), new Vector2(aft, high)), (new Vector2(aft, high), new Vector2(fore, high)), (new Vector2(fore, high), new Vector2(fore, low)), (new Vector2(fore, low), new Vector2(aft, low)) }) {

                door.Quad(Skin(from.X, from.Y, 0), Skin(to.X, to.Y, 0), Skin(to.X, to.Y, Deep), Skin(from.X, from.Y, Deep));

            }

            Note($"tank door {side}: pivot {Skin(7, inner, -0.02f):F3}, axis y, opens {side * 180} deg");
            Parts.Add(new Part(side < 0 ? "tank-door-port" : "tank-door-starboard", door, Matrix4x4.Identity, Skin(7, inner, -0.02f), 400, 256));

        }

    }

    private const float Gap = 0.005f;

    private void Gear() {

        foreach (var side in new[] { -1, 1 }) {

            var name = side < 0 ? "port" : "starboard";

            float Out(Vector3 p) => p.Z * side;

            var door = Hull.Take(p => Least(p.X - (3.165f - 0.02f * (p.Y - 12) - 0.12f * (Out(p) - 4.3f)), Out(p) - 4.285f, 4.9f - Out(p), p.Y - 10.3f, 14.95f - p.Y));

            door.Tidy(300);

            // The door's own link to the strut would stand out through the shut door.
            Hull.Take(p => Least(p.X - (3.52f - (p.Y - 12.1f) * 1.45f), p.Y - 12.5f, 12.95f - p.Y, Out(p) - 2.76f, 4.22f - Out(p)));

            var strut = Hull.Take(p => MathF.Max(
                Least(p.X - 2.93f, Out(p) - 2.73f, 4.19f - Out(p), p.Y - 10.79f, 12.1f - p.Y),
                Least(p.X - 3.34f, Out(p) - 2.55f, 4.29f - Out(p), p.Y - 10.2f, 12.1f - p.Y)));

            var brace = Hull.Take(p => Least(p.X - 1.9f, p.X - (3.35f - (p.Y - 12.1f) * 1.45f - 0.3f), Out(p) - 2.78f, 4.13f - Out(p), p.Y - 12.05f, 13.12f - p.Y));

            strut.Tidy(200);
            brace.Tidy(200);

            Turn($"main-gear-{name}", strut, new Vector3(3.0f, 11.0f, side * 3.45f), Vector3.UnitZ, 103, 6_000, 1024);
            Turn($"main-brace-{name}", brace, new Vector3(2.0f, 13.03f, side * 3.45f), Vector3.UnitZ, -62, 1_800, 256);

            var well = Baker.Openings[side < 0 ? 0 : 1];

            Fit($"main-gear-door-{name}", door, 2_000, 512, well, well.Hole.Wider(-Gap), [
                (new(3.18f, 12, side * 4.545f), new(3.150f, 12, side * 4.262f)), (new(4.82f, 12, side * 4.635f), new(3.300f, 12, side * 2.63f)),
                (new(3.10f, 13.7f, side * 4.60f), new(3.105f, 13.7f, side * 4.262f)), (new(4.78f, 13.7f, side * 4.68f), new(3.265f, 13.7f, side * 2.63f)),
            ]);

        }

        static float Edge(float y) => Read(y, (31.3f, 2.90f), (32, 2.815f), (33, 2.64f), (33.6f, 2.475f), (34.05f, 2.29f), (34.2f, 2.28f));

        static float Slope(float y) => Read(y, (31.3f, 0.05f), (32, 0.15f), (33, 0.33f), (33.6f, 0.45f), (34.05f, 0.5f));

        foreach (var side in new[] { -1, 1 }) {

            var door = Hull.Take(p => Least(
                p.X - (Edge(p.Y) + 0.03f - Slope(p.Y) * (p.Z * side - 0.6f)), p.Z * side - (p.X > 3.47f ? 0.42f : 0.35f), 1.1f - p.Z * side, p.Y - 31.05f, 34.5f - p.Y, 3.7f - p.X));

            door.Tidy(300);

            var well = Baker.Openings[2];
            var half = well.Hole.Wider(-Gap);

            half = side < 0 ? half with { Right = -Gap / 2 } : half with { Left = Gap / 2 };

            Fit($"nose-gear-door-{(side < 0 ? "port" : "starboard")}", door, 1_800, 512, well, half, side < 0
                ? [(new(2.41f, 33.6f, -0.905f), new(2.475f, 33.6f, -0.625f)), (new(3.10f, 33.6f, -0.69f), new(2.56f, 33.6f, 0.06f)), (new(2.84f, 32, -0.82f), new(2.815f, 32, -0.59f)), (new(3.46f, 32, -0.555f), new(2.875f, 32, 0.07f))]
                : [(new(2.44f, 33.6f, 0.88f), new(2.475f, 33.6f, 0.625f)), (new(2.97f, 33.6f, 0.64f), new(2.545f, 33.6f, 0.06f)), (new(2.86f, 32, 0.785f), new(2.815f, 32, 0.59f)), (new(3.31f, 32, 0.52f), new(2.875f, 32, 0.07f))]);

        }

        Hull.Take(p => Least(p.X - 2.43f, p.Y - 32.65f, 33.1f - p.Y, 0.5f - MathF.Abs(p.Z)));

        var fork = Hull.Take(p => MathF.Max(
            Least(p.X - 2.57f, 0.44f - MathF.Abs(p.Z), p.Y - 31.29f, 32.0f - p.Y),
            Least(p.X - 2.98f, 0.44f - MathF.Abs(p.Z), p.Y - 30.7f, 32.0f - p.Y)));

        var stay = Hull.Take(p => Least(p.X - 2.18f, 0.46f - MathF.Abs(p.Z), p.Y - 31.98f, 32.98f - p.Y));

        fork.Tidy(200);
        stay.Tidy(100);

        Turn("nose-gear", fork, new Vector3(2.66f, 31.42f, 0), Vector3.UnitZ, 112, 5_000, 1024);

        // Stowed, the links behind the strut would stand out between the doors.
        Parts[^1] = Parts[^1] with { Seat = p => {

            const float Give = 0.15f;

            var over = p.X - Baker.Openings[2].At(p.Y, p.Z, DoorThick + 0.03f).X + Give;

            return over > 0 ? p with { X = p.X - over + Give * (1 - MathF.Exp(-over / Give)) } : p;

        } };
        Turn("nose-brace", stay, new Vector3(2.29f, 32.85f, 0), Vector3.UnitZ, -30, 1_200, 256);

    }

    // A part that rests turned by `degrees` about z from how the scan shows it.
    private void Turn(string name, Shell shell, Vector3 pivot, Vector3 axis, float degrees, int faces, int texture) {

        var rest = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromAxisAngle(axis, degrees * MathF.PI / 180) * Matrix4x4.CreateTranslation(pivot);

        Note($"{name}: pivot {pivot:F3}, axis {axis:F3}, {-degrees:F1} deg to the state scanned");
        Parts.Add(new Part(name, shell, rest, pivot, faces, texture));

    }

    // A door that rests moved so that the points named first come to lie on the second, with a new outer face flush in its opening.
    private void Fit(string name, Shell shell, int faces, int texture, Opening opening, Stretch leaf, (Vector3 From, Vector3 To)[] pairs) {

        var from = pairs.Aggregate(Vector3.Zero, (s, p) => s + p.From) / pairs.Length;
        var to = pairs.Aggregate(Vector3.Zero, (s, p) => s + p.To) / pairs.Length;
        var turn = Quaternion.Identity;

        // Each round turns the whole a little nearer.
        for (var round = 0; round < 200; round++) {

            var pull = Vector3.Zero;
            var weight = 0f;

            foreach (var (a, b) in pairs) {

                var now = Vector3.Transform(a - from, turn);

                pull += Vector3.Cross(now, b - to);
                weight += now.LengthSquared();

            }

            var step = pull / weight;
            var angle = step.Length();

            if (angle < 1e-7f) {

                break;

            }

            turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(step / angle, angle) * turn);

        }

        turn = turn.W < 0 ? -turn : turn;

        var degrees = 2 * MathF.Acos(turn.W);
        var axis = Vector3.Normalize(new Vector3(turn.X, turn.Y, turn.Z));
        var shift = to - from;
        var slide = Vector3.Dot(shift, axis);
        var across = shift - axis * slide;

        // The point beside the middle that the turn leaves in place.
        var pivot = from + (across + Vector3.Cross(axis, across) / MathF.Tan(degrees / 2)) / 2;

        if (axis.Y < 0) {

            (axis, degrees, slide) = (-axis, -degrees, -slide);

        }

        var rest = Matrix4x4.CreateTranslation(-from) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(to);
        var home = pivot + axis * slide;

        Note($"{name}: pivot {home:F3}, axis {axis:F4}, {-degrees * 180 / MathF.PI:F1} deg to the state scanned, slide {-slide:F3} m along the axis, worst corner {pairs.Max(p => Vector3.Distance(Vector3.Transform(p.From, rest), p.To)):F3} m off");
        // The scanned outer face goes; what is behind it stays within the new one.
        shell.Faces.RemoveAll(f => {

            var normal = Vector3.TransformNormal(Vector3.Cross(shell.Points[f.B] - shell.Points[f.A], shell.Points[f.C] - shell.Points[f.A]), rest);

            return normal.X > 0.3f * normal.Length();

        });

        Vector3 Seat(Vector3 p) {

            var (y, z) = (Math.Clamp(p.Y, leaf.Aft + 0.004f, leaf.Fore - 0.004f), Math.Clamp(p.Z, leaf.Left + 0.004f, leaf.Right - 0.004f));

            return new Vector3(MathF.Min(p.X, opening.At(y, z, 0.012f).X), y, z);

        }

        var skin = Leaf(opening, leaf);

        // One of two leaves laps behind the other.
        if (leaf.Right < 0 && opening.Hole.Right > 0) {

            const int Steps = 20;

            for (var i = 0; i < Steps; i++) {

                var (y0, y1) = (float.Lerp(leaf.Aft, leaf.Fore, (float)i / Steps), float.Lerp(leaf.Aft, leaf.Fore, (float)(i + 1) / Steps));

                skin.Quad(opening.At(y0, -0.02f, DoorThick), opening.At(y1, -0.02f, DoorThick), opening.At(y1, 0.02f, DoorThick), opening.At(y0, 0.02f, DoorThick));

            }

        }

        Parts.Add(new Part(name, shell, rest, home, faces, texture, skin, Seat));

    }

    private void Surfaces() {

        // The outer skins' depths at the elevons' hinge.
        static float Middle(float z) => 2.88f - 0.0685f * (z - 4.2f);
        static float Cut(Vector3 p, float z) => 5.42f + 0.38f * Math.Clamp((p.X - (2.725f - 0.045f * z)) / (0.88f - 0.045f * z), 0, 1) - p.Y;

        foreach (var side in new[] { -1, 1 }) {

            var name = side < 0 ? "port" : "starboard";

            foreach (var (place, inner, outer) in new[] { ("inboard", 0f, 7.91f), ("outboard", 7.91f, 12.5f) }) {

                var flap = Hull.Take(p => Least(Cut(p, p.Z * side), p.X - 1.9f, p.Z * side - MathF.Max(inner, 3.13f + (5.2f - p.Y) * 0.125f), outer - p.Z * side));

                Hinge($"elevon-{place}-{name}", flap, Hull, Vector3.UnitZ, p => p.Y > 5.35f, p => Middle(p.Z * side) - p.X, -Vector3.UnitX, Vector3.UnitY, 3_000, 1024);

            }

        }

        var tail = Hull.Take(p => Least(2.1f - p.Y, p.X - 2.4f, 3.4f - MathF.Abs(p.Z)));

        Hinge("body-flap", tail, Hull, Vector3.UnitZ, p => p.Y > 2.09f, p => 2.84f - p.X, -Vector3.UnitX, Vector3.UnitY, 3_000, 1024);

        // The rudder's hinge leans back with the fin.
        var lean = Vector3.Normalize(new Vector3(-1, -0.668f, 0));
        var ahead = new Vector3(-lean.Y, lean.X, 0);

        ahead = ahead.Y < 0 ? -ahead : ahead;

        var line = new Vector3(-5, 2.425f, 0);

        var rudder = Hull.Take(p => Least(Vector3.Dot(line - p, ahead), Read(p.Y, (-2, -4.5f), (2.2f, -4.53f), (2.6f, -4.66f)) - p.X, p.X + Read(p.Y, (-2.2f, 9.64f), (-0.75f, 9.64f), (-0.5f, 9.72f))));

        foreach (var side in new[] { -1, 1 }) {

            var half = side > 0 ? rudder.Take(p => p.Z) : rudder;
            var seam = half.Points.Where(p => MathF.Abs(Vector3.Dot(p - line, ahead)) < 1e-4f && MathF.Abs(p.Z) > 0.08f).ToArray();

            half.Tidy(200);
            Half($"rudder-{(side < 0 ? "port" : "starboard")}", half, seam, lean, ahead, side, line);

        }

    }

    // Rounds a flap's front off about its hinge, and hollows the body it is cut from to match.
    private void Hinge(string name, Shell flap, Shell body, Vector3 along, Func<Vector3, bool> near, Func<Vector3, float> above, Vector3 up, Vector3 ahead, int faces, int texture) {

        const int Steps = 10;

        var seam = flap.Seam.Select(i => flap.Points[i]).Where(near).ToArray();
        var top = Chain(seam.Where(p => above(p) > 0), along);
        var bottom = Chain(seam.Where(p => above(p) <= 0), along);
        var (from, to) = (MathF.Max(top[0].At, bottom[0].At) + 0.01f, MathF.Min(top[^1].At, bottom[^1].At) - 0.01f);
        var stations = (int)MathF.Ceiling((to - from) / 0.4f);

        Vector3[] Arc(float at) {

            var (t, b) = (Along(top, at), Along(bottom, at));
            var middle = (t + b) / 2;
            var reach = (t - b) / 2;
            var front = Vector3.Normalize(ahead - reach * Vector3.Dot(ahead, reach) / reach.LengthSquared()) * reach.Length();

            return [.. Enumerable.Range(0, Steps + 1).Select(i => MathF.PI * i / Steps).Select(a => middle + (reach * MathF.Cos(a) + front * MathF.Sin(a)) * 0.998f)];

        }

        var first = Arc(from);
        var (start, end) = ((first[0] + first[^1]) / 2, (Arc(to)[0] + Arc(to)[^1]) / 2);

        Roll(flap, body, Enumerable.Range(0, stations + 1).Select(i => Arc(float.Lerp(from, to, (float)i / stations))).ToArray(), Vector3.Dot(Vector3.Cross(up, ahead), along) > 0);

        flap.Tidy(100);

        var axis = Vector3.Normalize(end - start);

        Note($"{name}: pivot {(start + end) / 2:F3}, axis {axis:F4}, hinge from {start:F3} to {end:F3}");
        Parts.Add(new Part(name, flap, Matrix4x4.Identity, (start + end) / 2, faces, texture));

    }

    private void Half(string name, Shell half, Vector3[] seam, Vector3 lean, Vector3 ahead, int side, Vector3 line) {

        const int Steps = 6;
        const float Behind = 0.85f;

        var chain = Chain(seam, lean);
        var (from, to) = (chain[0].At + 0.01f, chain[^1].At - 0.01f);
        var stations = (int)MathF.Ceiling((to - from) / 0.4f);

        Vector3[] Arc(float at, bool tail) {

            var skin = Along(chain, at);
            var middle = skin with { Z = 0 };
            var reach = MathF.Abs(skin.Z) * 0.998f;
            var arc = Enumerable.Range(0, Steps + 1).Select(i => MathF.PI / 2 * i / Steps).Select(a => middle + new Vector3(0, 0, side * reach * MathF.Cos(a)) + ahead * reach * MathF.Sin(a));

            return tail ? [.. arc, middle - ahead * Behind + new Vector3(0, 0, side * 0.002f)] : [.. arc];

        }

        var steps = Enumerable.Range(0, stations + 1).Select(i => float.Lerp(from, to, (float)i / stations)).ToArray();
        var turned = Vector3.Dot(Vector3.Cross(new Vector3(0, 0, side), ahead), lean) > 0;

        Roll(half, null, steps.Select(s => Arc(s, true)).ToArray(), turned);
        Roll(null, Hull, steps.Select(s => Arc(s, false)).ToArray(), turned);

        var (start, end) = (Along(chain, from) with { Z = 0 }, Along(chain, to) with { Z = 0 });

        Note($"{name}: pivot {(start + end) / 2:F3}, axis {Vector3.Normalize(end - start):F4}, hinge from {start:F3} to {end:F3}");
        Parts.Add(new Part(name, half, Matrix4x4.Identity, (start + end) / 2, 3_000, 1024));

    }

    // Sheets of arcs in a row: outwards on the flap, with its ends closed, and inwards on the body.
    private static void Roll(Shell? flap, Shell? body, Vector3[][] arcs, bool turned) {

        void Quad(Shell shell, Vector3 a, Vector3 b, Vector3 c, Vector3 d, bool flip) {

            if (flip) {

                shell.Quad(d, c, b, a);

            } else {

                shell.Quad(a, b, c, d);

            }

        }

        for (var s = 0; s + 1 < arcs.Length; s++) {

            for (var i = 0; i + 1 < arcs[s].Length; i++) {

                var (a, b, c, d) = (arcs[s][i], arcs[s][i + 1], arcs[s + 1][i + 1], arcs[s + 1][i]);

                if (flap is not null) {

                    Quad(flap, a, b, c, d, !turned);

                }

                if (body is not null) {

                    Quad(body, a, b, c, d, turned);

                }

            }

        }

        foreach (var (arc, last) in new[] { (arcs[0], false), (arcs[^1], true) }) {

            for (var i = 1; i + 1 < arc.Length; i++) {

                foreach (var (shell, flip) in new[] { (flap, last == turned), (body, last != turned) }) {

                    if (shell is null) {

                        continue;

                    }

                    var first = shell.Points.Count;

                    shell.Points.AddRange(flip ? [arc[0], arc[i], arc[i + 1]] : [arc[0], arc[i + 1], arc[i]]);
                    shell.Faces.Add((first, first + 1, first + 2));

                }

            }

        }

    }

    private static (float At, Vector3 Point)[] Chain(IEnumerable<Vector3> points, Vector3 along) => [.. points.Select(p => (At: Vector3.Dot(p, along), Point: p)).OrderBy(p => p.At)];

    private static Vector3 Along((float At, Vector3 Point)[] chain, float at) {

        // A mean over a hand's breadth, which irons the photograph's noise out.
        var near = chain.Where(p => MathF.Abs(p.At - at) < 0.06f).Select(p => p.Point).ToArray();

        if (near.Length > 0) {

            return near.Aggregate(Vector3.Zero, (s, p) => s + p) / near.Length;

        }

        var next = Math.Clamp(Array.FindIndex(chain, p => p.At >= at), 1, chain.Length - 1);
        var (a, b) = (chain[next - 1], chain[next]);

        return Vector3.Lerp(a.Point, b.Point, Math.Clamp((at - a.At) / MathF.Max(b.At - a.At, 1e-6f), 0, 1));

    }

    private void BayDoors() {

        const float Thick = 0.05f;

        var doors = Hull.Take(p => Least(p.Y - BayAft, BayFore - p.Y, Sill - p.X, 3.2f - MathF.Abs(p.Z)));

        Rim(Hull, Thick);

        var starboard = doors.Take(p => p.Z);

        foreach (var (name, door, side) in new[] { ("port", doors, -1), ("starboard", starboard, 1) }) {

            Rim(door, Thick, true);
            door.Tidy(200);
            Note($"bay-door-{name}: pivot {new Vector3(Sill, (BayAft + BayFore) / 2, side * BayWidth):F3}, axis +y, opens {side * 175.5f} deg");
            Parts.Add(new Part($"bay-door-{name}", door, Matrix4x4.Identity, new Vector3(Sill, (BayAft + BayFore) / 2, side * BayWidth), 4_000, 2048));

        }

    }

    // Gives the edge that the last cut left some depth, towards the bay's middle; `all` takes every open edge.
    private static void Rim(Shell shell, float depth, bool all = false) {

        var seam = shell.Seam.ToHashSet();
        var open = new Dictionary<(int, int), (int A, int B)>();

        foreach (var (a, b, c) in shell.Faces) {

            foreach (var (from, to) in new[] { (a, b), (b, c), (c, a) }) {

                if (!open.Remove((to, from))) {

                    open[(from, to)] = (from, to);

                }

            }

        }

        foreach (var (a, b) in open.Values.Where(e => all || seam.Contains(e.A) && seam.Contains(e.B)).ToArray()) {

            var (p, q) = (shell.Points[a], shell.Points[b]);

            Vector3 In(Vector3 at) => at + Vector3.Normalize(new Vector3(-1.0f - at.X, 0, -at.Z)) * depth;

            shell.Quad(p, In(p), In(q), q);

        }

    }

    private static void Note(string text) => Console.WriteLine("  " + string.Create(CultureInfo.InvariantCulture, $"{text}"));

}
