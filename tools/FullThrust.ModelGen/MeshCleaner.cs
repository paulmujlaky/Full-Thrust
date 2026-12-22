using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Prepares hard-edged surfaces for decimation: every edge splits its vertices by normal, which would pin them all in place.
public static class MeshCleaner {

    private const float Grid = 2000;
    private const float UvGrid = 8192;

    // Joins vertices that share a place, texture coordinate and material, and drops loose pieces smaller than `smallest`.
    // Pieces whose texture strays less than `uniform` (0 to 255) from one colour are given that colour throughout, which frees their seams.
    public static void Weld(ModelData model, float smallest, float uniform, float cell) {

        Join(model, 1 / cell);

        var pieces = Pieces(model);

        Flatten(model, pieces, uniform);
        Join(model, 1 / cell);
        DropSmall(model, pieces, smallest);

    }

    private static void Join(ModelData model, float grid) {

        var joined = new Dictionary<(int, int, int, int, int, int), uint>();
        var indices = new List<uint>(model.Indices.Length);
        var corner = new uint[3];
        var faces = new HashSet<(uint, uint, uint)>();

        Rebuild(model, indices, primitive => {

            var textured = model.Materials[primitive.Material].BaseColorTexture >= 0;

            for (var i = primitive.FirstIndex; i + 2 < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                for (var k = 0; k < 3; k++) {

                    ref var vertex = ref model.Vertices[model.Indices[i + k]];

                    if (!textured) {

                        vertex.Uv = default;

                    }

                    var p = vertex.Position * grid;
                    var uv = vertex.Uv * UvGrid;
                    var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z), (int)MathF.Round(uv.X), (int)MathF.Round(uv.Y), primitive.Material);

                    if (!joined.TryGetValue(key, out corner[k])) {

                        joined[key] = corner[k] = model.Indices[i + k];

                    }

                }

                // Some meshes are stored twice over in the same place.
                var lowest = Array.IndexOf(corner, corner.Min());
                var seen = !faces.Add((corner[lowest], corner[(lowest + 1) % 3], corner[(lowest + 2) % 3]));

                if (!seen && corner[0] != corner[1] && corner[1] != corner[2] && corner[2] != corner[0]) {

                    indices.AddRange(corner);

                }

            }

        });

    }

    private static void Flatten(ModelData model, uint[] pieces, float uniform) {

        float3 Sample(MaterialData material, float2 uv) {

            var texture = model.Textures[material.BaseColorTexture];
            var x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * texture.Width), 0, texture.Width - 1);
            var y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * texture.Height), 0, texture.Height - 1);
            var i = (y * texture.Width + x) * 4;

            return new float3(texture.Pixels[i], texture.Pixels[i + 1], texture.Pixels[i + 2]);

        }

        foreach (var primitive in model.Primitives) {

            var material = model.Materials[primitive.Material];

            if (material.BaseColorTexture < 0 || material.AlphaMode != AlphaMode.Opaque) {

                continue;

            }

            var samples = new Dictionary<uint, List<(float2 Uv, float3 Color)>>();
            var corners = model.Indices.AsSpan(primitive.FirstIndex, primitive.IndexCount).ToArray();

            for (var i = 0; i + 2 < corners.Length; i += 3) {

                var a = model.Vertices[corners[i]].Uv;
                var center = (a + model.Vertices[corners[i + 1]].Uv + model.Vertices[corners[i + 2]].Uv) / 3;

                if (!samples.TryGetValue(pieces[corners[i]], out var list)) {

                    samples[pieces[corners[i]]] = list = [];

                }

                list.Add((a, Sample(material, a)));
                list.Add((center, Sample(material, center)));

            }

            var flat = new Dictionary<uint, float2>();

            foreach (var (piece, list) in samples) {

                var mean = list.Aggregate(float3.Zero, (sum, s) => sum + s.Color) / list.Count;
                var spread = MathF.Sqrt(list.Sum(s => (s.Color - mean).LengthSquared()) / list.Count);

                if (spread < uniform) {

                    flat[piece] = list.MinBy(s => (s.Color - mean).LengthSquared()).Uv;

                }

            }

            foreach (var index in corners) {

                if (flat.TryGetValue(pieces[index], out var uv)) {

                    model.Vertices[index].Uv = uv;

                }

            }

        }

    }

    // The connected piece each vertex belongs to, named by one of its vertices.
    private static uint[] Pieces(ModelData model) {

        var parent = new uint[model.Vertices.Length];

        for (var i = 0; i < parent.Length; i++) {

            parent[i] = (uint)i;

        }

        uint Root(uint v) {

            while (parent[v] != v) {

                parent[v] = parent[parent[v]];
                v = parent[v];

            }

            return v;

        }

        // Pieces are told apart by place alone, so texture seams do not split them.
        var places = new Dictionary<(int, int, int), uint>();

        foreach (var index in model.Indices) {

            var p = model.Vertices[index].Position * Grid;
            var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));

            if (places.TryGetValue(key, out var same)) {

                parent[Root(index)] = Root(same);

            } else {

                places[key] = index;

            }

        }

        for (var i = 0; i + 2 < model.Indices.Length; i += 3) {

            parent[Root(model.Indices[i + 1])] = Root(model.Indices[i]);
            parent[Root(model.Indices[i + 2])] = Root(model.Indices[i]);

        }

        for (var i = 0; i < parent.Length; i++) {

            parent[i] = Root((uint)i);

        }

        return parent;

    }

    private static void DropSmall(ModelData model, uint[] pieces, float smallest) {

        var bounds = new Dictionary<uint, (float3 Min, float3 Max)>();

        foreach (var index in model.Indices) {

            var root = pieces[index];
            var p = model.Vertices[index].Position;

            bounds[root] = bounds.TryGetValue(root, out var box) ? (float3.Min(box.Min, p), float3.Max(box.Max, p)) : (p, p);

        }

        var indices = new List<uint>(model.Indices.Length);

        Rebuild(model, indices, primitive => {

            for (var i = primitive.FirstIndex; i + 2 < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                var (min, max) = bounds[pieces[model.Indices[i]]];

                if ((max - min).Length() >= smallest) {

                    indices.AddRange(model.Indices.AsSpan(i, 3));

                }

            }

        });

    }

    // Gives surfaces their normals and tangents back, smooth across edges gentler than `degrees`.
    public static void Crease(ModelData model, float degrees) {

        var limit = MathF.Cos(degrees * MathF.PI / 180);
        var vertices = new List<MeshVertex>();
        var indices = new List<uint>(model.Indices.Length);

        Rebuild(model, indices, primitive => {

            var around = new Dictionary<(float, float, float), List<float3>>();
            var made = new Dictionary<(uint, int, int, int), uint>();
            var end = primitive.FirstIndex + primitive.IndexCount;

            (float, float, float) Place(int i) {

                var p = model.Vertices[model.Indices[i]].Position;

                return (p.X, p.Y, p.Z);

            }

            float3 Face(int i) {

                var a = model.Vertices[model.Indices[i]].Position;

                return float3.Cross(model.Vertices[model.Indices[i + 1]].Position - a, model.Vertices[model.Indices[i + 2]].Position - a);

            }

            for (var i = primitive.FirstIndex; i + 2 < end; i += 3) {

                var face = Face(i);

                for (var k = 0; k < 3; k++) {

                    if (!around.TryGetValue(Place(i + k), out var faces)) {

                        around[Place(i + k)] = faces = [];

                    }

                    faces.Add(face);

                }

            }

            for (var i = primitive.FirstIndex; i + 2 < end; i += 3) {

                var own = float3.NormalizeOrZero(Face(i));

                for (var k = 0; k < 3; k++) {

                    var source = model.Indices[i + k];
                    var normal = float3.Zero;

                    foreach (var face in around[Place(i + k)]) {

                        if (float3.Dot(float3.NormalizeOrZero(face), own) >= limit) {

                            normal += face;

                        }

                    }

                    normal = float3.NormalizeOrZero(normal);

                    if (normal == float3.Zero) {

                        normal = float3.UnitY;

                    }

                    var key = (source, (int)MathF.Round(normal.X * 100), (int)MathF.Round(normal.Y * 100), (int)MathF.Round(normal.Z * 100));

                    if (!made.TryGetValue(key, out var index)) {

                        made[key] = index = (uint)vertices.Count;
                        vertices.Add(new MeshVertex(model.Vertices[source].Position, normal, model.Vertices[source].Uv));

                    }

                    indices.Add(index);

                }

            }

        });

        model.Vertices = vertices.ToArray();

        foreach (var primitive in model.Primitives) {

            MeshMath.ComputeTangents(model.Vertices, model.Indices.AsSpan(primitive.FirstIndex, primitive.IndexCount));

        }

    }

    // Runs `write` for each primitive and points it at the indices that were added.
    private static void Rebuild(ModelData model, List<uint> indices, Action<PrimitiveData> write) {

        var primitives = new PrimitiveData[model.Primitives.Length];

        for (var p = 0; p < primitives.Length; p++) {

            var start = indices.Count;

            write(model.Primitives[p]);
            primitives[p] = new PrimitiveData(start, indices.Count - start, model.Primitives[p].Material);

        }

        model.Primitives = primitives;
        model.Indices = indices.ToArray();

    }

}
