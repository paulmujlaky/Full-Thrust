using System.Collections.Concurrent;
using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Vehicles;

// What a point of a surface is painted with: a colour in sRGB steps, and how it shines.
public readonly record struct Coat(Vector3 Color, float Roughness, float Metallic);

// Gives a thinned-out part of a scan texture coordinates of its own and bakes the scan's colours and finer shape into its pictures.
public sealed class SurfaceBaker {

    // How far a face may turn from its chart's plane, and how far when a crumb of a chart joins its neighbour.
    private static readonly float ChartTurn = MathF.Cos(50 * MathF.PI / 180);
    private static readonly float JoinTurn = MathF.Cos(72 * MathF.PI / 180);
    private static readonly float Crease = MathF.Cos(42 * MathF.PI / 180);

    private const float CrumbArea = 0.03f;

    // Texels kept free round a chart, and the columns that packing works in.
    private const int Column = 4;

    private static int Gutter(int size) => Math.Clamp(size / 1024, 2, 6);

    private const int LeafFaces = 4;

    // What shows where the scan has nothing: the inside of a hinge or a gap.
    public static readonly Vector3 Hidden = new(30, 30, 32);

    private readonly Scan _scan;

    private readonly int[] _faces;
    private readonly Vector3[] _faceNormals;
    private readonly List<Node> _nodes = [];

    private record struct Node(Vector3 Low, Vector3 High, int First, int Count, int Right);

    // Skin that is painted from elsewhere on the scan.
    public List<Opening> Openings { get; } = [];

    public SurfaceBaker(Scan scan) {

        _scan = scan;

        var count = scan.Corners.Length / 3;
        var middles = new Vector3[count];

        _faces = [.. Enumerable.Range(0, count)];
        _faceNormals = new Vector3[count];

        Parallel.For(0, count, f => {

            var (a, b, c) = Corners(f);
            var normal = Vector3.Cross(b - a, c - a);

            middles[f] = (a + b + c) / 3;
            _faceNormals[f] = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.Zero;

        });

        Divide(0, count, middles);

    }

    private (Vector3 A, Vector3 B, Vector3 C) Corners(int face) => (_scan.Points[_scan.Corners[face * 3]], _scan.Points[_scan.Corners[face * 3 + 1]], _scan.Points[_scan.Corners[face * 3 + 2]]);

    private int Divide(int first, int count, Vector3[] middles) {

        var (low, high) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        var (least, most) = (low, high);

        for (var i = first; i < first + count; i++) {

            var (a, b, c) = Corners(_faces[i]);

            low = Vector3.Min(low, Vector3.Min(a, Vector3.Min(b, c)));
            high = Vector3.Max(high, Vector3.Max(a, Vector3.Max(b, c)));
            least = Vector3.Min(least, middles[_faces[i]]);
            most = Vector3.Max(most, middles[_faces[i]]);

        }

        var index = _nodes.Count;

        _nodes.Add(new Node(low, high, first, count, 0));

        if (count <= LeafFaces) {

            return index;

        }

        var size = most - least;
        var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        var keys = new float[count];

        for (var i = 0; i < count; i++) {

            keys[i] = middles[_faces[first + i]][axis];

        }

        keys.AsSpan().Sort(_faces.AsSpan(first, count));

        var half = count / 2;

        Divide(first, half, middles);

        var right = Divide(first + half, count - half, middles);

        _nodes[index] = new Node(low, high, first, 0, right);

        return index;

    }

    // The scan's nearest point that faces the same way, or a negative face when none is within `reach`.
    public (int Face, Vector2 Share) Nearest(Vector3 p, Vector3 normal, float reach) {

        Span<int> stack = stackalloc int[64];

        var depth = 0;
        var best = reach * reach;
        var found = (-1, Vector2.Zero);

        stack[depth++] = 0;

        while (depth > 0) {

            var index = stack[--depth];
            var node = _nodes[index];

            if (Vector3.DistanceSquared(p, Vector3.Clamp(p, node.Low, node.High)) >= best) {

                continue;

            }

            if (node.Count == 0) {

                var (left, right) = (index + 1, node.Right);
                var nearLeft = Vector3.DistanceSquared(p, Vector3.Clamp(p, _nodes[left].Low, _nodes[left].High)) < Vector3.DistanceSquared(p, Vector3.Clamp(p, _nodes[right].Low, _nodes[right].High));

                stack[depth++] = nearLeft ? right : left;
                stack[depth++] = nearLeft ? left : right;

                continue;

            }

            for (var i = node.First; i < node.First + node.Count; i++) {

                var face = _faces[i];

                if (Vector3.Dot(_faceNormals[face], normal) < 0.15f) {

                    continue;

                }

                var (a, b, c) = Corners(face);
                var share = Closest(p, a, b, c);
                var distance = Vector3.DistanceSquared(p, a + (b - a) * share.X + (c - a) * share.Y);

                if (distance < best) {

                    best = distance;
                    found = (face, share);

                }

            }

        }

        return found;

    }

    // Shares of the edges to b and c of the triangle's point nearest to p.
    private static Vector2 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c) {

        var (ab, ac, ap) = (b - a, c - a, p - a);
        var (d1, d2) = (Vector3.Dot(ab, ap), Vector3.Dot(ac, ap));

        if (d1 <= 0 && d2 <= 0) {

            return Vector2.Zero;

        }

        var bp = p - b;
        var (d3, d4) = (Vector3.Dot(ab, bp), Vector3.Dot(ac, bp));

        if (d3 >= 0 && d4 <= d3) {

            return Vector2.UnitX;

        }

        var vc = d1 * d4 - d3 * d2;

        if (vc <= 0 && d1 >= 0 && d3 <= 0) {

            return new Vector2(d1 / (d1 - d3), 0);

        }

        var cp = p - c;
        var (d5, d6) = (Vector3.Dot(ab, cp), Vector3.Dot(ac, cp));

        if (d6 >= 0 && d5 <= d6) {

            return Vector2.UnitY;

        }

        var vb = d5 * d2 - d1 * d6;

        if (vb <= 0 && d2 >= 0 && d6 <= 0) {

            return new Vector2(0, d2 / (d2 - d6));

        }

        var va = d3 * d6 - d5 * d4;

        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) {

            var along = (d4 - d3) / (d4 - d3 + (d5 - d6));

            return new Vector2(1 - along, along);

        }

        var whole = va + vb + vc;

        return new Vector2(vb / whole, vc / whole);

    }

    // The scan's colour next to a point, or null when it has none there.
    public Vector3? Color(Vector3 p, Vector3 normal, float reach) {

        var (face, share) = Nearest(p, normal, reach);

        return face < 0 ? null : Color(face, share);

    }

    private Vector3 Color(int face, Vector2 share) {

        const float Off = 0.7f / 16384;

        var uv = Mix(_scan.Uvs, _scan.UvCorners, face, share);

        return (_scan.Color(uv + new Vector2(Off, Off)) + _scan.Color(uv + new Vector2(-Off, Off)) + _scan.Color(uv + new Vector2(Off, -Off)) + _scan.Color(uv + new Vector2(-Off, -Off))) / 4;

    }

    private Vector3 Slope(int face, Vector2 share) {

        var corners = _scan.Corners;

        return Vector3.Normalize(_scan.Normals[corners[face * 3]] * (1 - share.X - share.Y) + _scan.Normals[corners[face * 3 + 1]] * share.X + _scan.Normals[corners[face * 3 + 2]] * share.Y);

    }

    private static Vector2 Mix(Vector2[] values, int[] corners, int face, Vector2 share) => values[corners[face * 3]] * (1 - share.X - share.Y) + values[corners[face * 3 + 1]] * share.X + values[corners[face * 3 + 2]] * share.Y;

    private sealed class Chart {

        public Vector3 Normal;

        public List<int> Faces = [];

        public Vector3 Across;
        public Vector3 Up;

        public Vector2 Low;
        public Vector2 Size;

        public float Density = 1;

        public Vector2 At;

    }

    // A model of the shell with a picture `size` texels wide. `paint` has the last word on every texel, and `density` says how much finer than the rest a place is drawn.
    public ModelData Bake(string name, Shell shell, int size, Func<Vector3, Vector3, Vector3, Coat> paint, Func<Vector3, float>? density = null, bool skin = false, float reach = 0.07f) {

        var points = shell.Points.ToArray();
        var faces = shell.Faces.Where(f => Vector3.Cross(points[f.B] - points[f.A], points[f.C] - points[f.A]).LengthSquared() > 1e-14f).ToArray();

        var normals = faces.Select(f => Vector3.Normalize(Vector3.Cross(points[f.B] - points[f.A], points[f.C] - points[f.A]))).ToArray();
        var areas = faces.Select(f => Vector3.Cross(points[f.B] - points[f.A], points[f.C] - points[f.A]).Length() / 2).ToArray();

        var charts = Charts(points, faces, normals, areas);

        foreach (var chart in charts) {

            Lay(chart, points, faces);

            chart.Density = density is null ? 1 : chart.Faces.Max(f => density((points[faces[f].A] + points[faces[f].B] + points[faces[f].C]) / 3));

        }

        var scale = Pack(charts, size);

        var (vertices, indices) = Mesh(points, faces, normals, areas, charts, scale, size);
        var pictures = Paint(vertices, indices, size, paint, skin, reach);

        Console.WriteLine($"  {name}: {charts.Count} charts, {1000 / scale:F1} mm a texel");

        return new ModelData {

            Name = name,

            Vertices = vertices,
            Indices = indices,

            Primitives = [new PrimitiveData(0, indices.Length, 0)],
            Meshes = [new MeshRange(0, 1, name)],
            Instances = [new MeshInstance(0, float4x4.Identity)],

            Materials = [new MaterialData { Name = name, Metallic = 1, Roughness = 1, BaseColorTexture = 0, NormalTexture = 1, MetallicRoughnessTexture = 2 }],
            Textures = pictures,

        };

    }

    private static List<Chart> Charts(Vector3[] points, (int A, int B, int C)[] faces, Vector3[] normals, float[] areas) {

        var edges = new Dictionary<long, List<int>>();

        static long Key(int a, int b) => a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a;

        for (var f = 0; f < faces.Length; f++) {

            var (a, b, c) = faces[f];

            foreach (var key in new[] { Key(a, b), Key(b, c), Key(c, a) }) {

                if (!edges.TryGetValue(key, out var list)) {

                    edges[key] = list = new List<int>(2);

                }

                list.Add(f);

            }

        }

        IEnumerable<int> Beside(int f) {

            var (a, b, c) = faces[f];

            return edges[Key(a, b)].Concat(edges[Key(b, c)]).Concat(edges[Key(c, a)]).Where(o => o != f);

        }

        var owner = new int[faces.Length];
        var charts = new List<Chart>();

        Array.Fill(owner, -1);

        var waiting = new Queue<int>(Enumerable.Range(0, faces.Length).OrderByDescending(f => areas[f]));

        while (waiting.TryDequeue(out var seed)) {

            if (owner[seed] >= 0) {

                continue;

            }

            var chart = new Chart { Normal = normals[seed] };
            var sum = normals[seed] * areas[seed];
            var next = new PriorityQueue<int, float>();

            charts.Add(chart);
            next.Enqueue(seed, 0);

            while (next.TryDequeue(out var face, out _)) {

                if (owner[face] >= 0 || Vector3.Dot(normals[face], chart.Normal) < ChartTurn) {

                    continue;

                }

                owner[face] = charts.Count - 1;
                chart.Faces.Add(face);
                sum += normals[face] * areas[face];
                chart.Normal = Vector3.Normalize(sum);

                foreach (var other in Beside(face)) {

                    if (owner[other] < 0) {

                        next.Enqueue(other, 1 - Vector3.Dot(normals[other], chart.Normal));

                    }

                }

            }

            // The mean has moved since the first faces joined; the seed stays, so that every round gets somewhere.
            Release(chart, chart.Faces.Skip(1).Where(f => Vector3.Dot(normals[f], chart.Normal) < 0.25f));
            Lay(chart, points, faces);
            Release(chart, Doubled(chart, points, faces));

        }

        void Release(Chart chart, IEnumerable<int> which) {

            var gone = which.ToHashSet();

            foreach (var face in gone) {

                owner[face] = -1;
                waiting.Enqueue(face);

            }

            if (gone.Count > 0) {

                chart.Faces.RemoveAll(gone.Contains);

            }

        }

        // Crumbs join a neighbour that they do not lie across.
        foreach (var (chart, index) in charts.Select((c, i) => (c, i)).OrderBy(c => c.c.Faces.Sum(f => areas[f])).ToArray()) {

            if (chart.Faces.Count == 0 || chart.Faces.Sum(f => areas[f]) > CrumbArea) {

                continue;

            }

            var homes = chart.Faces.SelectMany(Beside).Select(f => owner[f]).Where(o => o != index).Distinct()
                .Where(o => chart.Faces.All(f => Vector3.Dot(normals[f], charts[o].Normal) > JoinTurn))
                .OrderByDescending(o => chart.Faces.Sum(f => Vector3.Dot(normals[f], charts[o].Normal) * areas[f])).ToArray();

            foreach (var home in homes) {

                var target = charts[home];
                var before = target.Faces.Count;

                target.Faces.AddRange(chart.Faces);
                Lay(target, points, faces);

                if (Doubled(target, points, faces).Count > 0) {

                    target.Faces.RemoveRange(before, chart.Faces.Count);
                    Lay(target, points, faces);

                    continue;

                }

                foreach (var face in chart.Faces) {

                    owner[face] = home;

                }

                chart.Faces.Clear();

                break;

            }

        }

        charts.RemoveAll(c => c.Faces.Count == 0);

        return charts;

    }

    // The chart's plane, turned so that its box is as small as it goes.
    private static void Lay(Chart chart, Vector3[] points, (int A, int B, int C)[] faces) {

        const int Turns = 18;

        if (chart.Faces.Count == 0) {

            return;

        }

        var corners = chart.Faces.SelectMany(f => new[] { faces[f].A, faces[f].B, faces[f].C }).Distinct().Select(i => points[i]).ToArray();
        var side = Vector3.Normalize(Vector3.Cross(MathF.Abs(chart.Normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, chart.Normal));
        var least = float.MaxValue;

        for (var turn = 0; turn < Turns; turn++) {

            var across = Vector3.Transform(side, Quaternion.CreateFromAxisAngle(chart.Normal, MathF.PI * turn / Turns));
            var up = Vector3.Cross(chart.Normal, across);
            var (low, high) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));

            foreach (var p in corners) {

                var at = new Vector2(Vector3.Dot(p, across), Vector3.Dot(p, up));

                low = Vector2.Min(low, at);
                high = Vector2.Max(high, at);

            }

            var box = high - low;

            if (box.X >= box.Y * 0.999f && box.X * box.Y < least) {

                (least, chart.Across, chart.Up, chart.Low, chart.Size) = (box.X * box.Y, across, up, low, box);

            }

        }

    }

    // Faces that lie over others of the same chart.
    private static List<int> Doubled(Chart chart, Vector3[] points, (int A, int B, int C)[] faces) {

        const int Most = 900;
        const float Cell = 0.012f;

        var cell = MathF.Max(Cell, MathF.Max(chart.Size.X, chart.Size.Y) / Most);
        var (width, height) = ((int)(chart.Size.X / cell) + 2, (int)(chart.Size.Y / cell) + 2);
        var taken = new bool[width * height];
        var doubled = new List<int>();
        var cells = new List<int>();

        foreach (var f in chart.Faces) {

            var struck = 0;

            cells.Clear();

            foreach (var (x, y, _) in Texels(On(faces[f].A), On(faces[f].B), On(faces[f].C), 0)) {

                if (x < 0 || y < 0 || x >= width || y >= height) {

                    continue;

                }

                cells.Add(y * width + x);
                struck += taken[y * width + x] ? 1 : 0;

            }

            if (struck > 0 && struck * 4 >= cells.Count) {

                doubled.Add(f);

                continue;

            }

            foreach (var i in cells) {

                taken[i] = true;

            }

        }

        return doubled;

        Vector2 On(int point) => (new Vector2(Vector3.Dot(points[point], chart.Across), Vector3.Dot(points[point], chart.Up)) - chart.Low) / cell;

    }

    // Texels whose middle a triangle covers, or misses by no more than `slack` texels, with the shares of its corners b and c.
    private static IEnumerable<(int X, int Y, Vector2 Share)> Texels(Vector2 a, Vector2 b, Vector2 c, float slack) {

        var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        if (MathF.Abs(area) < 1e-9f) {

            yield break;

        }

        var low = Vector2.Min(a, Vector2.Min(b, c)) - new Vector2(slack);
        var high = Vector2.Max(a, Vector2.Max(b, c)) + new Vector2(slack);

        var marginA = slack * Vector2.Distance(b, c) / MathF.Abs(area);
        var marginB = slack * Vector2.Distance(a, c) / MathF.Abs(area);
        var marginC = slack * Vector2.Distance(a, b) / MathF.Abs(area);

        for (var y = (int)MathF.Ceiling(low.Y - 0.5f); y + 0.5f <= high.Y; y++) {

            for (var x = (int)MathF.Ceiling(low.X - 0.5f); x + 0.5f <= high.X; x++) {

                var p = new Vector2(x + 0.5f, y + 0.5f) - a;
                var shareB = (p.X * (c.Y - a.Y) - p.Y * (c.X - a.X)) / area;
                var shareC = ((b.X - a.X) * p.Y - (b.Y - a.Y) * p.X) / area;

                if (shareB >= -marginB && shareC >= -marginC && 1 - shareB - shareC >= -marginA) {

                    yield return (x, y, new Vector2(shareB, shareC));

                }

            }

        }

    }

    // Sets the charts side by side and gives the texels to a metre that just fit.
    private static float Pack(List<Chart> charts, int size) {

        var order = charts.OrderByDescending(c => c.Size.Y * c.Density).ToArray();
        var scale = size / MathF.Sqrt(charts.Sum(c => c.Size.X * c.Size.Y * c.Density * c.Density)) * 1.02f;

        for (var tries = 0; !Fits(scale); tries++) {

            scale *= 0.985f;

            if (tries > 400) {

                throw new InvalidDataException($"{charts.Count} charts do not fit a picture {size} texels wide.");

            }

        }

        return scale;

        bool Fits(float density) {

            var columns = size / Column;
            var level = new int[columns];
            var gutter = Gutter(size);

            foreach (var chart in order) {

                var wide = ((int)MathF.Ceiling(chart.Size.X * density * chart.Density) + 2 * gutter + Column - 1) / Column;
                var tall = (int)MathF.Ceiling(chart.Size.Y * density * chart.Density) + 2 * gutter;

                if (wide > columns) {

                    return false;

                }

                var (lowest, place) = (int.MaxValue, 0);
                var window = new LinkedList<int>();

                for (var i = 0; i < columns; i++) {

                    while (window.Last is { } last && level[last.Value] <= level[i]) {

                        window.RemoveLast();

                    }

                    window.AddLast(i);

                    if (window.First!.Value <= i - wide) {

                        window.RemoveFirst();

                    }

                    if (i >= wide - 1 && level[window.First!.Value] < lowest) {

                        (lowest, place) = (level[window.First!.Value], i - wide + 1);

                    }

                }

                if (lowest + tall > size) {

                    return false;

                }

                chart.At = new Vector2(place * Column + gutter, lowest + gutter);

                for (var i = place; i < place + wide; i++) {

                    level[i] = lowest + tall;

                }

            }

            return true;

        }

    }

    private static (MeshVertex[] Vertices, uint[] Indices) Mesh(Vector3[] points, (int A, int B, int C)[] faces, Vector3[] normals, float[] areas, List<Chart> charts, float scale, int size) {

        var around = new Dictionary<int, List<int>>();

        for (var f = 0; f < faces.Length; f++) {

            foreach (var corner in new[] { faces[f].A, faces[f].B, faces[f].C }) {

                if (!around.TryGetValue(corner, out var list)) {

                    around[corner] = list = [];

                }

                list.Add(f);

            }

        }

        var vertices = new List<MeshVertex>();
        var indices = new List<uint>();
        var known = new Dictionary<(int Point, int Chart, int X, int Y, int Z), uint>();

        for (var i = 0; i < charts.Count; i++) {

            var chart = charts[i];

            foreach (var f in chart.Faces) {

                foreach (var corner in new[] { faces[f].A, faces[f].B, faces[f].C }) {

                    var sum = Vector3.Zero;

                    foreach (var other in around[corner]) {

                        sum += Vector3.Dot(normals[other], normals[f]) > Crease ? normals[other] * areas[other] : Vector3.Zero;

                    }

                    var normal = Vector3.Normalize(sum);
                    var key = (corner, i, (int)MathF.Round(normal.X * 50), (int)MathF.Round(normal.Y * 50), (int)MathF.Round(normal.Z * 50));

                    if (!known.TryGetValue(key, out var index)) {

                        var p = points[corner];
                        var on = (new Vector2(Vector3.Dot(p, chart.Across), Vector3.Dot(p, chart.Up)) - chart.Low) * scale * chart.Density + chart.At;
                        var along = chart.Across - normal * Vector3.Dot(chart.Across, normal);

                        along = along.LengthSquared() > 1e-8f ? Vector3.Normalize(along) : Vector3.Normalize(Vector3.Cross(chart.Up, normal));
                        index = (uint)vertices.Count;
                        known[key] = index;
                        vertices.Add(new MeshVertex(new float3(p.X, p.Y, p.Z), new float3(normal.X, normal.Y, normal.Z), new float2(on.X / size, on.Y / size)) { Tangent = new float4(along.X, along.Y, along.Z, 1) });

                    }

                    indices.Add(index);

                }

            }

        }

        return ([.. vertices], [.. indices]);

    }

    private TextureData[] Paint(MeshVertex[] vertices, uint[] indices, int size, Func<Vector3, Vector3, Vector3, Coat> paint, bool skin, float reach) {

        // Shape needs no more than half the colour's detail, and shine a quarter.
        var (half, quarter) = (size / 2, size / 4);
        var color = new byte[size * size * 4];
        var bumps = new byte[half * half * 4];
        var shine = new byte[quarter * quarter * 4];

        static Vector3 Of(float3 v) => new(v.X, v.Y, v.Z);

        static Vector3 Side(float4 v) => new(v.X, v.Y, v.Z);

        static Vector2 On(float2 uv, int size) => new(uv.X * size, uv.Y * size);

        Parallel.ForEach(Partitioner.Create(0, indices.Length / 3, 16), range => {

            for (var f = range.Item1; f < range.Item2; f++) {

                var (a, b, c) = (vertices[indices[f * 3]], vertices[indices[f * 3 + 1]], vertices[indices[f * 3 + 2]]);

                foreach (var (x, y, share) in Texels(On(a.Uv, size), On(b.Uv, size), On(c.Uv, size), 0.75f)) {

                    if (x < 0 || y < 0 || x >= size || y >= size) {

                        continue;

                    }

                    var first = 1 - share.X - share.Y;

                    var p = Of(a.Position) * first + Of(b.Position) * share.X + Of(c.Position) * share.Y;
                    var normal = Vector3.Normalize(Of(a.Normal) * first + Of(b.Normal) * share.X + Of(c.Normal) * share.Y);

                    var (face, on) = Nearest(p, normal, reach);
                    var here = face < 0 ? Hidden : Color(face, on);
                    var from = skin ? Openings.Select(o => o.Source(p, normal)).FirstOrDefault(s => s is not null) : null;
                    var (other, spot) = from is { } f0 ? Nearest(f0.At, f0.Normal, 0.1f) : (-1, default);

                    if (from is { } source && other >= 0) {

                        here = Vector3.Lerp(here, Color(other, spot) * source.Gain, source.Share);

                    }

                    var coat = paint(p, normal, here);
                    var at = (y * size + x) * 4;

                    color[at] = Step(coat.Color.X);
                    color[at + 1] = Step(coat.Color.Y);
                    color[at + 2] = Step(coat.Color.Z);
                    color[at + 3] = 255;

                    if ((x & 1) == 0 && (y & 1) == 0) {

                        var tangent = Side(a.Tangent) * first + Side(b.Tangent) * share.X + Side(c.Tangent) * share.Y;
                        var finer = normal;

                        // Glass stays flat.
                        if (face >= 0 && coat.Roughness > 0.1f) {

                            finer = Slope(face, on);

                        }

                        if (from is { } slope && other >= 0) {

                            finer = Vector3.Normalize(Vector3.Lerp(finer, Vector3.Transform(Slope(other, spot), slope.Turn), slope.Share));

                        }

                        tangent = Vector3.Normalize(tangent - normal * Vector3.Dot(tangent, normal));

                        var flat = new Vector3(Vector3.Dot(finer, tangent), Vector3.Dot(finer, Vector3.Cross(normal, tangent)), MathF.Max(Vector3.Dot(finer, normal), 0.2f));

                        flat = Vector3.Normalize(flat) * 127.5f + new Vector3(127.5f);
                        at = (y / 2 * half + x / 2) * 4;
                        bumps[at] = Step(flat.X);
                        bumps[at + 1] = Step(flat.Y);
                        bumps[at + 2] = Step(flat.Z);
                        bumps[at + 3] = 255;

                    }

                    if ((x & 3) == 0 && (y & 3) == 0) {

                        at = (y / 4 * quarter + x / 4) * 4;
                        shine[at] = 255;
                        shine[at + 1] = Step(coat.Roughness * 255);
                        shine[at + 2] = Step(coat.Metallic * 255);
                        shine[at + 3] = 255;

                    }

                }

            }

        });

        Spread(color, size, Gutter(size));
        Spread(bumps, half, Gutter(size) / 2 + 1);
        Spread(shine, quarter, 2);

        var picture = new TextureData { Name = "color", Width = size, Height = size, Pixels = color, Srgb = true };

        var relief = new TextureData { Name = "normal", Width = half, Height = half, Pixels = bumps };

        picture.Jpeg = SourceModel.EncodeJpeg(picture);
        relief.Jpeg = SourceModel.EncodeJpeg(relief);

        return [picture, relief, new TextureData { Name = "finish", Width = quarter, Height = quarter, Pixels = shine }];

    }

    private static byte Step(float value) => (byte)Math.Clamp(value + 0.5f, 0, 255);

    // Carries the charts' edges out into the gaps between them, so that coarser levels do not mix in what is not there.
    private static void Spread(byte[] pixels, int size, int steps) {

        for (var step = 0; step < steps; step++) {

            var bare = new ConcurrentBag<(int At, int From)>();

            Parallel.For(0, size, y => {

                for (var x = 0; x < size; x++) {

                    var at = (y * size + x) * 4;

                    if (pixels[at + 3] != 0) {

                        continue;

                    }

                    var from = x > 0 && pixels[at - 1] != 0 ? at - 4 : x + 1 < size && pixels[at + 7] != 0 ? at + 4
                        : y > 0 && pixels[at + 3 - size * 4] != 0 ? at - size * 4 : y + 1 < size && pixels[at + 3 + size * 4] != 0 ? at + size * 4 : -1;

                    if (from >= 0) {

                        bare.Add((at, from));

                    }

                }

            });

            foreach (var (at, from) in bare) {

                Array.Copy(pixels, from, pixels, at, 4);

            }

        }

        for (var i = 3; i < pixels.Length; i += 4) {

            pixels[i] = 255;

        }

    }

}
