using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace FullThrust.Assets;

// Triangles of one material that lie close together, culled and given their detail level as one.
public readonly record struct MeshPart(int Material, float3 Center, float Radius, int FirstLevel, int LevelCount);

// Error is how far, in model units, a level's surface may lie from the original's.
public readonly record struct PartLevel(int FirstIndex, int IndexCount, float Error);

public readonly record struct PartRange(int First, int Count);

// Cuts meshes into compact parts and adds coarser levels of them. Each level holds its parts in one order, so neighbours drawn at the same level are one run of indices.
public static class MeshCooker {

    private const int MaxPartTriangles = 4096;

    private const float FinestCell = 0.0125f;
    private const int CellSteps = 8;

    // A level has to save this much over the one before it to be kept.
    private const float WorthKeeping = 0.75f;

    private const int SmallestLevel = 64;

    // Share of a cell by which a surface lying close under another is sunk, so that coarser it cannot come through.
    private const float CoverSink = 0.25f;


    private const float UvCells = 32;

    private struct Corner {

        public MeshVertex Sum;
        public int Cell;
        public int Count;

    }

    private readonly record struct CornerKey(int Cell, int Facing, int U, int V, int Material);

    // Keeps one copy of each vertex the indices use, in the order they first use it. glTF primitives often share buffers far larger than what each one draws.
    public static void Compact(ModelData model) {

        var moved = new uint[model.Vertices.Length];
        var found = new Dictionary<MeshVertex, uint>();
        var vertices = new List<MeshVertex>();

        for (var i = 0; i < model.Indices.Length; i++) {

            ref var to = ref moved[model.Indices[i]];

            if (to == 0) {

                var vertex = model.Vertices[model.Indices[i]];

                if (!found.TryGetValue(vertex, out to)) {

                    vertices.Add(vertex);
                    found[vertex] = to = (uint)vertices.Count;

                }

            }

            model.Indices[i] = to - 1;

        }

        model.Vertices = vertices.ToArray();

    }

    public static (MeshPart[] Parts, PartLevel[] Levels, PartRange[] Meshes) Cook(ModelData model) {

        var vertices = new List<MeshVertex>(model.Vertices);
        var indices = new List<uint>(model.Indices.Length * 2);

        var parts = new List<MeshPart>();
        var levels = new List<PartLevel>();
        var ranges = new PartRange[model.Meshes.Length];

        var primitives = new List<PrimitiveData>();
        var meshes = new MeshRange[model.Meshes.Length];

        for (var m = 0; m < model.Meshes.Length; m++) {

            var mesh = model.Meshes[m];
            var clusters = Split(model, mesh);
            var cover = Cover.Find(model.Vertices, clusters);
            var chain = new List<(PartRange[] Ranges, float Error)> { (Append(indices, clusters), 0) };

            var kept = clusters.Sum(c => c.Triangles.Length);

            for (var step = 0; step < CellSteps && kept > SmallestLevel; step++) {

                var cell = FinestCell * (1 << step);
                var first = vertices.Count;
                var coarse = Coarsen(model.Vertices, clusters, cover, cell, vertices);
                var count = coarse.Sum(c => c.Triangles.Length);

                if (count > kept * WorthKeeping) {

                    vertices.RemoveRange(first, vertices.Count - first);
                    continue;

                }

                chain.Add((Append(indices, coarse), cell));
                kept = count;

            }

            ranges[m] = new PartRange(parts.Count, clusters.Count);

            for (var c = 0; c < clusters.Count; c++) {

                var (center, radius) = Bound(model.Vertices, clusters[c].Triangles);

                parts.Add(new MeshPart(clusters[c].Material, center, radius, levels.Count, chain.Count));

                foreach (var (runs, error) in chain) {

                    levels.Add(new PartLevel(runs[c].First, runs[c].Count, error));

                }

            }

            // The model's own primitives become the finest level's runs, one for each material.
            var firstPrimitive = primitives.Count;

            for (var c = 0; c < clusters.Count; c++) {

                var run = chain[0].Ranges[c];

                if (primitives.Count > firstPrimitive && primitives[^1].Material == clusters[c].Material) {

                    primitives[^1] = primitives[^1] with { IndexCount = primitives[^1].IndexCount + run.Count };

                } else {

                    primitives.Add(new PrimitiveData(run.First, run.Count, clusters[c].Material));

                }

            }

            meshes[m] = new MeshRange(firstPrimitive, primitives.Count - firstPrimitive, mesh.Name);

        }

        model.Vertices = vertices.ToArray();
        model.Indices = indices.ToArray();
        model.Primitives = primitives.ToArray();
        model.Meshes = meshes;

        Compact(model);

        return (parts.ToArray(), levels.ToArray(), ranges);

    }

    private static List<Cluster> Split(ModelData model, MeshRange mesh) {

        var byMaterial = new Dictionary<int, List<int3>>();

        for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

            var primitive = model.Primitives[p];

            if (!byMaterial.TryGetValue(primitive.Material, out var triangles)) {

                byMaterial[primitive.Material] = triangles = [];

            }

            for (var i = primitive.FirstIndex; i + 2 < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                triangles.Add(new int3((int)model.Indices[i], (int)model.Indices[i + 1], (int)model.Indices[i + 2]));

            }

        }

        var clusters = new List<Cluster>();

        // Materials that share a pipeline stay together.
        foreach (var material in byMaterial.Keys.OrderBy(k => model.Materials[k].AlphaMode).ThenBy(k => model.Materials[k].DoubleSided).ThenBy(k => k)) {

            var triangles = byMaterial[material].ToArray();

            Halve(model.Vertices, triangles, 0, triangles.Length, (first, count) => clusters.Add(new Cluster(material, triangles.AsSpan(first, count).ToArray())));

        }

        return clusters;

    }

    private static void Halve(MeshVertex[] vertices, int3[] triangles, int first, int count, Action<int, int> emit) {

        if (count <= MaxPartTriangles) {

            if (count > 0) {

                emit(first, count);

            }

            return;

        }

        var min = new float3(float.MaxValue);
        var max = new float3(float.MinValue);
        var centers = new float3[count];

        for (var i = 0; i < count; i++) {

            var t = triangles[first + i];

            centers[i] = (vertices[t.X].Position + vertices[t.Y].Position + vertices[t.Z].Position) / 3;
            min = float3.Min(min, centers[i]);
            max = float3.Max(max, centers[i]);

        }

        var size = max - min;
        var keys = new float[count];

        for (var i = 0; i < count; i++) {

            keys[i] = size.X >= size.Y && size.X >= size.Z ? centers[i].X : size.Y >= size.Z ? centers[i].Y : centers[i].Z;

        }

        keys.AsSpan().Sort(triangles.AsSpan(first, count));

        var half = count / 2;

        Halve(vertices, triangles, first, half, emit);
        Halve(vertices, triangles, first + half, count - half, emit);

    }

    private static PartRange[] Append(List<uint> indices, List<Cluster> clusters) {

        var ranges = new PartRange[clusters.Count];

        for (var c = 0; c < clusters.Count; c++) {

            var first = indices.Count;

            foreach (var t in clusters[c].Triangles) {

                indices.Add((uint)t.X);
                indices.Add((uint)t.Y);
                indices.Add((uint)t.Z);

            }

            ranges[c] = new PartRange(first, indices.Count - first);

        }

        return ranges;

    }

    // Merges the vertices in each cell of a grid laid over the whole mesh, so parts still meet, and drops the triangles that close up. Materials merge where they meet but not where one covers another, or tiles would fall into the hull below. Corners that differ in facing or texture stay apart at one position.
    private static List<Cluster> Coarsen(MeshVertex[] source, List<Cluster> clusters, Cover cover, float cell, List<MeshVertex> output) {

        var cells = new Dictionary<int4, int>();
        var cellOf = new Dictionary<int, int>();
        var sums = new List<(float3 Sum, int Count, float3 Covered)>();

        foreach (var cluster in clusters) {

            foreach (var t in cluster.Triangles) {

                for (var k = 0; k < 3; k++) {

                    if (cellOf.ContainsKey(t[k])) {

                        continue;

                    }

                    var position = source[t[k]].Position;
                    var at = new int4(CellAt(position, cell), cover.Layers[t[k]]);

                    if (!cells.TryGetValue(at, out var index)) {

                        cells[at] = index = sums.Count;
                        sums.Add(default);

                    }

                    cellOf[t[k]] = index;
                    sums[index] = (sums[index].Sum + position, sums[index].Count + 1, sums[index].Covered + (cover.Under[t[k]] ? source[t[k]].Normal : float3.Zero));

                }

            }

        }

        var stacks = new Dictionary<int3, List<(int Index, List<int> Layers)>>();
        var merged = Enumerable.Range(0, sums.Count).ToArray();

        foreach (var (key, index) in cells) {

            var at = new int3(key.X, key.Y, key.Z);

            if (!stacks.TryGetValue(at, out var stack)) {

                stacks[at] = stack = [];

            }

            var meets = stack.FindIndex(other => !other.Layers.Exists(layer => cover.Overlap(layer, key.W)));

            if (meets < 0) {

                stack.Add((index, [key.W]));

                continue;

            }

            var into = stack[meets].Index;

            stack[meets].Layers.Add(key.W);
            merged[index] = into;
            sums[into] = (sums[into].Sum + sums[index].Sum, sums[into].Count + sums[index].Count, sums[into].Covered + sums[index].Covered);

        }

        foreach (var vertex in cellOf.Keys) {

            cellOf[vertex] = merged[cellOf[vertex]];

        }

        // The vertex nearest the cell's middle stands for it, which keeps it on the surface.
        var nearest = new (float Distance, float3 Position)[sums.Count];

        Array.Fill(nearest, (float.MaxValue, float3.Zero));

        foreach (var (vertex, index) in cellOf) {

            var position = source[vertex].Position;
            var distance = (position - sums[index].Sum / sums[index].Count).LengthSquared();

            if (distance < nearest[index].Distance) {

                nearest[index] = (distance, position);

            }

        }

        for (var i = 0; i < sums.Count; i++) {

            nearest[i].Position -= float3.NormalizeOrZero(sums[i].Covered) * (cell * CoverSink);

        }

        var corners = new List<Corner>();
        var cornerOf = new Dictionary<CornerKey, int>();
        var seen = new HashSet<int3>();
        var result = new List<Cluster>(clusters.Count);
        var firstVertex = output.Count;

        foreach (var cluster in clusters) {

            var triangles = new List<int3>();

            foreach (var t in cluster.Triangles) {

                var closed = new int3(cellOf[t.X], cellOf[t.Y], cellOf[t.Z]);

                if (closed.X == closed.Y || closed.Y == closed.Z || closed.Z == closed.X || !seen.Add(Turned(closed))) {

                    continue;

                }

                var triangle = default(int3);

                for (var k = 0; k < 3; k++) {

                    ref readonly var vertex = ref source[t[k]];
                    var key = new CornerKey(closed[k], Facing(vertex.Normal), (int)MathF.Floor(vertex.Uv.X * UvCells), (int)MathF.Floor(vertex.Uv.Y * UvCells), cluster.Material);

                    if (!cornerOf.TryGetValue(key, out var index)) {

                        cornerOf[key] = index = corners.Count;
                        corners.Add(new Corner { Cell = closed[k], Sum = new MeshVertex { Tangent = vertex.Tangent } });

                    }

                    ref var corner = ref CollectionsMarshal.AsSpan(corners)[index];

                    corner.Sum.Normal += vertex.Normal;
                    corner.Sum.Uv += vertex.Uv;
                    corner.Count++;

                    triangle[k] = firstVertex + index;

                }

                triangles.Add(triangle);

            }

            result.Add(new Cluster(cluster.Material, triangles.ToArray()));

        }

        foreach (var corner in corners) {

            var normal = float3.NormalizeOrZero(corner.Sum.Normal);

            output.Add(new MeshVertex(nearest[corner.Cell].Position, normal == float3.Zero ? float3.UnitY : normal, corner.Sum.Uv / corner.Count) { Tangent = corner.Sum.Tangent });

        }

        return result;

    }

    private static int3 CellAt(float3 p, float cell) => new((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));

    // The same triangle whichever corner it starts from, but not turned over.
    private static int3 Turned(int3 t) {

        if (t.X < t.Y && t.X < t.Z) {

            return t;

        }

        return t.Y < t.Z ? new int3(t.Y, t.Z, t.X) : new int3(t.Z, t.X, t.Y);

    }

    // One of 24 directions: the octant and the axis the normal leans to most.
    private static int Facing(float3 n) {

        var octant = (n.X < 0 ? 1 : 0) | (n.Y < 0 ? 2 : 0) | (n.Z < 0 ? 4 : 0);
        var a = float3.Abs(n);

        return octant * 3 + (a.X >= a.Y && a.X >= a.Z ? 0 : a.Y >= a.Z ? 1 : 2);

    }

    private static (float3 Center, float Radius) Bound(MeshVertex[] vertices, int3[] triangles) {

        var min = new float3(float.MaxValue);
        var max = new float3(float.MinValue);

        foreach (var t in triangles) {

            for (var k = 0; k < 3; k++) {

                min = float3.Min(min, vertices[t[k]].Position);
                max = float3.Max(max, vertices[t[k]].Position);

            }

        }

        var center = (min + max) * 0.5f;
        var squared = 0f;

        foreach (var t in triangles) {

            for (var k = 0; k < 3; k++) {

                squared = MathF.Max(squared, (vertices[t[k]].Position - center).LengthSquared());

            }

        }

        return (center, MathF.Sqrt(squared));

    }

}
