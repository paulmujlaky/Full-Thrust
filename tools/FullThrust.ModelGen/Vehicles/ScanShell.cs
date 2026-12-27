using System.Globalization;
using System.Numerics;
using Brutal.Numerics;
using Brutal.StbApi;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Vehicles;

// A surface by its points alone, welded, to be cut apart and thinned out before it gets texture coordinates of its own.
public sealed class Shell {

    public List<Vector3> Points = [];

    public List<(int A, int B, int C)> Faces = [];

    // Points that the last cut made.
    public List<int> Seam = [];

    // Cuts what lies where `share` is above nought out of this shell, which keeps the rest.
    public Shell Take(Func<Vector3, float> share) {

        var level = new float[Points.Count];

        Parallel.For(0, level.Length, i => level[i] = share(Points[i]));

        var part = new Shell();
        var known = new int[level.Length];
        var crossings = new Dictionary<long, (int Here, int There)>();
        var kept = new List<(int, int, int)>(Faces.Count);

        Array.Fill(known, -1);
        Seam = [];

        int There(int i) {

            if (known[i] < 0) {

                known[i] = part.Points.Count;
                part.Points.Add(Points[i]);

            }

            return known[i];

        }

        (int Here, int There) Cross(int a, int b) {

            (a, b) = a < b ? (a, b) : (b, a);

            var key = (long)a << 32 | (uint)b;

            if (!crossings.TryGetValue(key, out var pair)) {

                var at = Vector3.Lerp(Points[a], Points[b], level[a] / (level[a] - level[b]));

                crossings[key] = pair = (Points.Count, part.Points.Count);
                Points.Add(at);
                part.Points.Add(at);
                Seam.Add(pair.Here);
                part.Seam.Add(pair.There);

            }

            return pair;

        }

        foreach (var (a, b, c) in Faces) {

            var (ia, ib, ic) = (level[a] > 0, level[b] > 0, level[c] > 0);

            if (ia == ib && ib == ic) {

                if (ia) {

                    part.Faces.Add((There(a), There(b), There(c)));

                } else {

                    kept.Add((a, b, c));

                }

                continue;

            }

            // Turned so that the first corner is alone on its side.
            var (p, q, r) = ib == ic ? (a, b, c) : ia == ic ? (b, c, a) : (c, a, b);
            var (first, last) = (Cross(p, q), Cross(p, r));

            if (level[p] > 0) {

                part.Faces.Add((There(p), first.There, last.There));
                kept.Add((first.Here, q, r));
                kept.Add((first.Here, r, last.Here));

            } else {

                kept.Add((p, first.Here, last.Here));
                part.Faces.Add((first.There, There(q), There(r)));
                part.Faces.Add((first.There, There(r), last.There));

            }

        }

        Faces = kept;

        return part;

    }

    public void Add(Shell other) {

        var first = Points.Count;

        Points.AddRange(other.Points);
        Faces.AddRange(other.Faces.Select(f => (f.A + first, f.B + first, f.C + first)));

    }

    // Leaves out loose pieces of fewer faces than `least`.
    public void Tidy(int least) {

        Weld();

        var root = Enumerable.Range(0, Points.Count).ToArray();

        int Root(int i) {

            while (root[i] != i) {

                i = root[i] = root[root[i]];

            }

            return i;

        }

        foreach (var (a, b, c) in Faces) {

            root[Root(a)] = Root(b);
            root[Root(b)] = Root(c);

        }

        var sizes = Faces.GroupBy(f => Root(f.A)).ToDictionary(g => g.Key, g => g.Count());

        Faces.RemoveAll(f => sizes[Root(f.A)] < least);

    }

    public void Move(Matrix4x4 by) {

        for (var i = 0; i < Points.Count; i++) {

            Points[i] = Vector3.Transform(Points[i], by);

        }

    }

    public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) {

        var first = Points.Count;

        Points.AddRange([a, b, c, d]);
        Faces.Add((first, first + 1, first + 2));
        Faces.Add((first, first + 2, first + 3));

    }

    // Joins points that lie on each other, as sheets put together from squares have them.
    private void Weld() {

        const float Grid = 0.0002f;

        var known = new Dictionary<(int, int, int), int>();
        var into = new int[Points.Count];

        for (var i = 0; i < into.Length; i++) {

            var key = ((int)MathF.Round(Points[i].X / Grid), (int)MathF.Round(Points[i].Y / Grid), (int)MathF.Round(Points[i].Z / Grid));

            into[i] = known.TryGetValue(key, out var first) ? first : known[key] = i;

        }

        Faces = [.. Faces.Select(f => (A: into[f.A], B: into[f.B], C: into[f.C])).Where(f => f.A != f.B && f.B != f.C && f.C != f.A)];

    }

    public void Thin(int faces) {

        Weld();

        if (Faces.Count <= faces) {

            return;

        }

        var model = new ModelData {

            Vertices = [.. Points.Select(p => new MeshVertex(new float3(p.X, p.Y, p.Z), float3.UnitY, default))],
            Indices = [.. Faces.SelectMany(f => new[] { (uint)f.A, (uint)f.B, (uint)f.C })],
            Primitives = [new PrimitiveData(0, Faces.Count * 3, 0)],
            Meshes = [new MeshRange(0, 1, "shell")],

        };

        model.Instances = [new MeshInstance(0, float4x4.Identity)];
        Decimator.Reduce(model, faces);

        Points = [.. model.Vertices.Select(v => new Vector3(v.Position.X, v.Position.Y, v.Position.Z))];
        Faces = [.. Enumerable.Range(0, model.Indices.Length / 3).Select(i => ((int)model.Indices[i * 3], (int)model.Indices[i * 3 + 1], (int)model.Indices[i * 3 + 2]))];
        Seam = [];

    }

}

// The laser scan as it comes: its triangles with their texture coordinates and its photograph, in the frame `place` gives.
public sealed class Scan {

    public readonly Vector3[] Points;
    public readonly Vector3[] Normals;
    public readonly Vector2[] Uvs;

    // Three corners a face: into the points and into the texture coordinates.
    public readonly int[] Corners;
    public readonly int[] UvCorners;

    private readonly byte[] _pixels;
    private readonly int _size;

    public Scan(string shape, string picture, Matrix4x4 place) {

        var points = new List<Vector3>();
        var uvs = new List<Vector2>();
        var corners = new List<int>();
        var uvCorners = new List<int>();

        Span<Range> words = stackalloc Range[8];

        foreach (var line in File.ReadLines(shape)) {

            var text = line.AsSpan();
            var count = text.Split(words, ' ', StringSplitOptions.RemoveEmptyEntries);

            if (count == 0) {

                continue;

            }

            float Number(ReadOnlySpan<char> all, Range at) => float.Parse(all[at], CultureInfo.InvariantCulture);

            if (text.StartsWith("v ")) {

                points.Add(Vector3.Transform(new Vector3(Number(text, words[1]), Number(text, words[2]), Number(text, words[3])), place));

            } else if (text.StartsWith("vt ")) {

                uvs.Add(new Vector2(Number(text, words[1]), 1 - Number(text, words[2])));

            } else if (text.StartsWith("f ")) {

                for (var k = 1; k <= 3; k++) {

                    var word = text[words[k]];
                    var slash = word.IndexOf('/');
                    var rest = word[(slash + 1)..];
                    var end = rest.IndexOf('/');

                    corners.Add(int.Parse(word[..slash], CultureInfo.InvariantCulture) - 1);
                    uvCorners.Add(int.Parse(end < 0 ? rest : rest[..end], CultureInfo.InvariantCulture) - 1);

                }

            }

        }

        Points = [.. points];
        Uvs = [.. uvs];
        Corners = [.. corners];
        UvCorners = [.. uvCorners];
        Normals = new Vector3[Points.Length];

        for (var i = 0; i < Corners.Length; i += 3) {

            var (a, b, c) = (Points[Corners[i]], Points[Corners[i + 1]], Points[Corners[i + 2]]);
            var normal = Vector3.Cross(b - a, c - a);

            for (var k = 0; k < 3; k++) {

                Normals[Corners[i + k]] += normal;

            }

        }

        for (var i = 0; i < Normals.Length; i++) {

            Normals[i] = Normals[i].LengthSquared() > 0 ? Vector3.Normalize(Normals[i]) : Vector3.UnitX;

        }

        using var image = Stb.Load(picture, 3);

        _size = image.Width;
        _pixels = image.AsSpan().ToArray();

    }

    public Shell Shell() => new() { Points = [.. Points], Faces = [.. Enumerable.Range(0, Corners.Length / 3).Select(i => (Corners[i * 3], Corners[i * 3 + 1], Corners[i * 3 + 2]))] };

    // Colour in sRGB steps where texture coordinates point.
    public Vector3 Color(Vector2 uv) {

        var x = Math.Clamp(uv.X * _size - 0.5f, 0, _size - 1.001f);
        var y = Math.Clamp(uv.Y * _size - 0.5f, 0, _size - 1.001f);
        var (left, top) = ((int)x, (int)y);
        var (across, down) = (x - left, y - top);

        Vector3 At(int column, int row) {

            var i = ((long)row * _size + column) * 3;

            return new Vector3(_pixels[i], _pixels[i + 1], _pixels[i + 2]);

        }

        return Vector3.Lerp(Vector3.Lerp(At(left, top), At(left + 1, top), across), Vector3.Lerp(At(left, top + 1), At(left + 1, top + 1), across), down);

    }

}
