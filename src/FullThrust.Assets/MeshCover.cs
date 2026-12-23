using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace FullThrust.Assets;

public readonly record struct Cluster(int Material, int3[] Triangles);

// Which surfaces of a mesh lie close under others, as a hull does under its tiles.
public sealed class Cover {

    // Of a position several materials use, where they go on meeting.
    public const int Shared = -1;

    // Metres above a surface within which another covers it.
    private const float Reach = 0.15f;
    private const float Nearest = 0.0005f;

    // Vertices of a material another has to cover before the two count as lying one over the other; fewer are stray corners.
    private const int OverlapVertices = 6;

    // Share of a triangle by which a ray may miss it, so that none slips between two or past a rim both surfaces end at.
    private const float EdgeSlack = 0.01f;

    private const int BinTriangles = 32;

    private readonly record struct Bin(int Material, int First, int Count, float3 Min, float3 Max);

    private readonly HashSet<int2> _overlaps = [];

    // The one material that uses each vertex's position, or Shared.
    public Dictionary<int, int> Layers { get; } = [];

    public Dictionary<int, bool> Under { get; } = [];

    public bool Overlap(int a, int b) => _overlaps.Contains(new int2(a, b)) || _overlaps.Contains(new int2(b, a));

    public static Cover Find(MeshVertex[] vertices, List<Cluster> clusters) {

        var cover = new Cover();
        var users = new Dictionary<float3, int>();

        foreach (var cluster in clusters) {

            foreach (var t in cluster.Triangles) {

                for (var k = 0; k < 3; k++) {

                    ref var user = ref CollectionsMarshal.GetValueRefOrAddDefault(users, vertices[t[k]].Position, out var known);

                    user = known && user != cluster.Material ? Shared : cluster.Material;

                }

            }

        }

        foreach (var cluster in clusters) {

            foreach (var t in cluster.Triangles) {

                for (var k = 0; k < 3; k++) {

                    cover.Layers[t[k]] = users[vertices[t[k]].Position];

                }

            }

        }

        cover.Cast(vertices, clusters);

        return cover;

    }

    private void Cast(MeshVertex[] vertices, List<Cluster> clusters) {

        var triangles = clusters.SelectMany(c => c.Triangles).ToArray();
        var bins = Bins(vertices, clusters, triangles);
        var used = Layers.Keys.ToArray();
        var over = new int[used.Length];

        Parallel.For(0, used.Length, i => over[i] = Above(vertices, triangles, bins, vertices[used[i]], Layers[used[i]]));

        foreach (var ((under, above), count) in used.Select((v, i) => (Layers[v], over[i])).Where(p => p.Item2 != Shared).CountBy(p => p)) {

            if (count >= OverlapVertices) {

                _overlaps.Add(new int2(under, above));

            }

        }

        for (var i = 0; i < used.Length; i++) {

            Under[used[i]] = over[i] != Shared && _overlaps.Contains(new int2(Layers[used[i]], over[i]));

        }

    }

    // Each cluster's triangles already run along it, so short stretches of them are compact.
    private static List<Bin> Bins(MeshVertex[] vertices, List<Cluster> clusters, int3[] triangles) {

        var bins = new List<Bin>();
        var first = 0;

        foreach (var cluster in clusters) {

            var end = first + cluster.Triangles.Length;

            for (var from = first; from < end; from += BinTriangles) {

                var min = new float3(float.MaxValue);
                var max = new float3(float.MinValue);
                var count = Math.Min(BinTriangles, end - from);

                foreach (var t in triangles.AsSpan(from, count)) {

                    for (var k = 0; k < 3; k++) {

                        min = float3.Min(min, vertices[t[k]].Position);
                        max = float3.Max(max, vertices[t[k]].Position);

                    }

                }

                bins.Add(new Bin(cluster.Material, from, count, min, max));

            }

            first = end;

        }

        return bins;

    }

    // The material of the nearest surface that faces the same way close above a vertex, or Shared.
    private static int Above(MeshVertex[] vertices, int3[] triangles, List<Bin> bins, in MeshVertex vertex, int layer) {

        if (layer == Shared) {

            return Shared;

        }

        var from = vertex.Position;
        var normal = float3.NormalizeOrZero(vertex.Normal);
        var to = from + normal * Reach;
        var min = float3.Min(from, to);
        var max = float3.Max(from, to);

        var nearest = Reach;
        var found = Shared;

        foreach (ref readonly var bin in CollectionsMarshal.AsSpan(bins)) {

            if (bin.Material == layer || min.X > bin.Max.X || max.X < bin.Min.X || min.Y > bin.Max.Y || max.Y < bin.Min.Y || min.Z > bin.Max.Z || max.Z < bin.Min.Z) {

                continue;

            }

            foreach (var t in triangles.AsSpan(bin.First, bin.Count)) {

                var distance = Hit(from, normal, vertices[t.X].Position, vertices[t.Y].Position, vertices[t.Z].Position);

                if (distance > Nearest && distance < nearest) {

                    nearest = distance;
                    found = bin.Material;

                }

            }

        }

        return found;

    }

    // Distance along a ray to a triangle it leaves through the front of (Moller and Trumbore 1997), or -1.
    private static float Hit(float3 origin, float3 direction, float3 a, float3 b, float3 c) {

        var ab = b - a;
        var ac = c - a;
        var across = float3.Cross(direction, ac);
        var facing = float3.Dot(ab, across);

        if (float3.Dot(float3.NormalizeOrZero(float3.Cross(ab, ac)), direction) < 0.5f) {

            return -1;

        }

        var offset = origin - a;
        var u = float3.Dot(offset, across) / facing;
        var turned = float3.Cross(offset, ab);
        var v = float3.Dot(direction, turned) / facing;

        return u < -EdgeSlack || v < -EdgeSlack || u + v > 1 + EdgeSlack ? -1 : float3.Dot(ac, turned) / facing;

    }

}
