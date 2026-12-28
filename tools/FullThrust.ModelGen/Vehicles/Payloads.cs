using System.Buffers.Binary;
using System.Text.Json;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// What the Shuttle visits and carries: NASA's own models of the space station, Hubble and satellites, brought to the state they flew in and taken apart into what moves,
// and the Inertial Upper Stage from Bluedog Design Bureau.
public sealed partial class Payloads {

    private readonly string _nasa;
    private readonly string _bluedog;
    private readonly PartWriter _parts;

    private Payloads(string external, string modelsRoot) {

        _nasa = Path.Combine(external, "nasa-3d");
        _bluedog = Path.Combine(external, "bdb-ius");
        _parts = new PartWriter(modelsRoot, _ => false);

    }

    public static void Build(string external, string modelsRoot, string only) {

        var payloads = new Payloads(external, modelsRoot);

        foreach (var (name, build) in new (string, Action)[] { ("iss", payloads.Station), ("hubble", payloads.Hubble), ("satellites", payloads.Satellites) }) {

            if (only == "" || only == name) {

                build();

            }

        }

    }

    // A glTF scene with the names of its nodes from the root down, one for each of the model's instances.
    private sealed class Scene {

        public ModelData Model { get; }

        public string[] Paths { get; }

        public Scene(string path) {

            Model = GltfModelLoader.Load(path);

            using var file = File.OpenRead(path);

            var head = new byte[20];

            file.ReadExactly(head);

            var text = new byte[BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(12))];

            file.ReadExactly(text);

            using var json = JsonDocument.Parse(text);

            var root = json.RootElement;
            var nodes = root.GetProperty("nodes"u8);
            var paths = new List<string>();

            void Visit(int index, string parent) {

                var node = nodes[index];
                var name = $"{parent}/{(node.TryGetProperty("name"u8, out var given) ? given.GetString() : "")}";

                if (node.TryGetProperty("mesh"u8, out _)) {

                    paths.Add(name);

                }

                if (node.TryGetProperty("children"u8, out var children)) {

                    foreach (var child in children.EnumerateArray()) {

                        Visit(child.GetInt32(), name);

                    }

                }

            }

            foreach (var index in root.GetProperty("scenes"u8)[root.TryGetProperty("scene"u8, out var scene) ? scene.GetInt32() : 0].GetProperty("nodes"u8).EnumerateArray()) {

                Visit(index.GetInt32(), "");

            }

            Paths = [.. paths];

        }

    }

    // One mesh of what `place` puts somewhere, by the nodes' names, with a primitive for each material. `keep` picks among its triangles by their corners.
    private static ModelData Gather(Scene scene, Func<string, float4x4?> place, Func<float3, float3, float3, string, bool>? keep = null) {

        var source = scene.Model;
        var vertices = new List<MeshVertex>();
        var byMaterial = new SortedDictionary<int, List<uint>>();

        for (var i = 0; i < source.Instances.Length; i++) {

            if (place(scene.Paths[i]) is not { } to) {

                continue;

            }

            var whole = source.Instances[i].Transform * to;
            var mesh = source.Meshes[source.Instances[i].Mesh];

            for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                var primitive = source.Primitives[p];
                var moved = new Dictionary<uint, uint>();

                if (!byMaterial.TryGetValue(primitive.Material, out var indices)) {

                    byMaterial[primitive.Material] = indices = [];

                }

                for (var t = primitive.FirstIndex; t + 2 < primitive.FirstIndex + primitive.IndexCount; t += 3) {

                    var corners = new[] { source.Indices[t], source.Indices[t + 1], source.Indices[t + 2] };
                    var points = corners.Select(c => float3.Transform(source.Vertices[c].Position, whole)).ToArray();

                    if (keep is not null && !keep(points[0], points[1], points[2], source.Materials[primitive.Material].Name)) {

                        continue;

                    }

                    // Faces turn to where their normals point, which also undoes a mirroring.
                    var normal = corners.Aggregate(float3.Zero, (sum, c) => sum + float3.TransformNormal(source.Vertices[c].Normal, whole));

                    if (float3.Dot(float3.Cross(points[1] - points[0], points[2] - points[0]), normal) < 0) {

                        (corners[1], corners[2]) = (corners[2], corners[1]);

                    }

                    foreach (var corner in corners) {

                        if (!moved.TryGetValue(corner, out var index)) {

                            var vertex = source.Vertices[corner];

                            vertex.Position = float3.Transform(vertex.Position, whole);
                            vertex.Normal = float3.NormalizeOrZero(float3.TransformNormal(vertex.Normal, whole));
                            moved[corner] = index = (uint)vertices.Count;
                            vertices.Add(vertex);

                        }

                        indices.Add(index);

                    }

                }

            }

        }

        return Assemble(vertices, byMaterial.Where(m => m.Value.Count > 0).Select(m => (m.Key, m.Value)), source.Materials, source.Textures);

    }

    private static ModelData Assemble(List<MeshVertex> vertices, IEnumerable<(int Material, List<uint> Indices)> groups, MaterialData[] materials, TextureData[] textures) {

        var indices = new List<uint>();
        var primitives = new List<PrimitiveData>();

        foreach (var (material, group) in groups) {

            primitives.Add(new PrimitiveData(indices.Count, group.Count, material));
            indices.AddRange(group);

        }

        return new ModelData {

            Vertices = [.. vertices],
            Indices = [.. indices],

            Primitives = [.. primitives],
            Meshes = [new MeshRange(0, primitives.Count, "")],
            Instances = [new MeshInstance(0, float4x4.Identity)],

            Materials = materials,
            Textures = textures,

        };

    }

    // Several models as one, sharing the materials and textures that are the same objects.
    private static ModelData Join(params ModelData[] models) {

        var materials = models.SelectMany(m => m.Materials).Distinct().ToList();
        var textures = models.SelectMany(m => m.Textures).Distinct().ToList();
        var vertices = new List<MeshVertex>();
        var groups = new SortedDictionary<int, List<uint>>();

        foreach (var model in models) {

            var first = (uint)vertices.Count;

            vertices.AddRange(model.Vertices);

            foreach (var primitive in model.Primitives) {

                var material = materials.IndexOf(model.Materials[primitive.Material]);

                if (!groups.TryGetValue(material, out var group)) {

                    groups[material] = group = [];

                }

                foreach (var index in model.Indices.AsSpan(primitive.FirstIndex, primitive.IndexCount)) {

                    group.Add(index + first);

                }

            }

        }

        if (models.Any(m => m.Textures.Length > 0) && models.Any(m => !m.Textures.SequenceEqual(models[0].Textures))) {

            var renumbered = new Dictionary<MaterialData, MaterialData>();

            foreach (var model in models) {

                foreach (var material in model.Materials) {

                    renumbered.TryAdd(material, Copy(material, index => index < 0 ? -1 : textures.IndexOf(model.Textures[index])));

                }

            }

            materials = [.. materials.Select(m => renumbered[m])];

        }

        return Assemble(vertices, groups.Select(g => (g.Key, g.Value)), [.. materials], [.. textures]);

    }

    private static MaterialData Copy(MaterialData from, Func<int, int> texture) => new() {

        Name = from.Name,
        BaseColor = from.BaseColor,
        Metallic = from.Metallic,
        Roughness = from.Roughness,
        Emissive = from.Emissive,

        NormalScale = from.NormalScale,
        OcclusionStrength = from.OcclusionStrength,

        BaseColorTexture = texture(from.BaseColorTexture),
        MetallicRoughnessTexture = texture(from.MetallicRoughnessTexture),
        NormalTexture = texture(from.NormalTexture),
        OcclusionTexture = texture(from.OcclusionTexture),
        EmissiveTexture = texture(from.EmissiveTexture),

        AlphaMode = from.AlphaMode,
        AlphaCutoff = from.AlphaCutoff,
        DoubleSided = from.DoubleSided,

    };

    private static ModelData Placed(ModelData model, float4x4 place) {

        var vertices = model.Vertices.Select(v => v with {

            Position = float3.Transform(v.Position, place),
            Normal = float3.NormalizeOrZero(float3.TransformNormal(v.Normal, place)),
            Tangent = new float4(float3.NormalizeOrZero(float3.TransformNormal(new float3(v.Tangent.X, v.Tangent.Y, v.Tangent.Z), place)), v.Tangent.W),

        });

        return new ModelData { Vertices = [.. vertices], Indices = [.. model.Indices], Primitives = model.Primitives, Meshes = model.Meshes, Instances = model.Instances, Materials = model.Materials, Textures = model.Textures };

    }

    // Down to a number of triangles, with loose pieces under `smallest` left out and `cell` the distance at which corners are taken for one.
    private static void Thin(ModelData model, int triangles, float smallest, float cell = 0.003f, float stray = 0.02f, float crease = 38) {

        MeshCleaner.Weld(model, smallest, 7, cell);

        if (model.TriangleCount > triangles) {

            Slimmer.Reduce(model, triangles, cell, stray);

        }

        MeshCleaner.Crease(model, crease);

    }

    // Lays a pattern that has only bumps over its surfaces in metres, from whichever of the three sides each faces most.
    private static void Blanket(ModelData model, Func<MaterialData, bool> which, float metres) {

        var vertices = model.Vertices.ToList();

        foreach (var primitive in model.Primitives.Where(p => which(model.Materials[p.Material]))) {

            var made = new Dictionary<(uint, int), uint>();

            for (var t = primitive.FirstIndex; t + 2 < primitive.FirstIndex + primitive.IndexCount; t += 3) {

                var a = vertices[(int)model.Indices[t]].Position;
                var face = float3.Cross(vertices[(int)model.Indices[t + 1]].Position - a, vertices[(int)model.Indices[t + 2]].Position - a);
                var (x, y, z) = (MathF.Abs(face.X), MathF.Abs(face.Y), MathF.Abs(face.Z));
                var side = x >= y && x >= z ? 0 : y >= z ? 1 : 2;

                for (var k = 0; k < 3; k++) {

                    var from = model.Indices[t + k];

                    if (!made.TryGetValue((from, side), out var index)) {

                        var vertex = vertices[(int)from];
                        var p = vertex.Position / metres;

                        vertex.Uv = side == 0 ? new float2(p.Y, p.Z) : side == 1 ? new float2(p.X, p.Z) : new float2(p.X, p.Y);
                        made[(from, side)] = index = (uint)vertices.Count;
                        vertices.Add(vertex);

                    }

                    model.Indices[t + k] = index;

                }

            }

        }

        model.Vertices = [.. vertices];

        foreach (var primitive in model.Primitives.Where(p => which(model.Materials[p.Material]))) {

            MeshMath.ComputeTangents(model.Vertices, model.Indices.AsSpan(primitive.FirstIndex, primitive.IndexCount));

        }

    }

    // Cut-outs where a picture's holes fall on a surface, solid elsewhere.
    private static ModelData Solid(ModelData model) {

        const int Steps = 8;
        const byte Clear = 128;

        var materials = model.Materials.ToList();
        var groups = new List<(int, List<uint>)>();

        foreach (var primitive in model.Primitives) {

            var material = model.Materials[primitive.Material];
            var solid = new List<uint>();
            var cut = new List<uint>();
            var picture = material.AlphaMode == AlphaMode.Opaque || material.BaseColorTexture < 0 ? null : model.Textures[material.BaseColorTexture];

            bool Holes(float2 a, float2 b, float2 c) {

                for (var i = 1; i < Steps; i++) {

                    for (var j = 1; i + j < Steps; j++) {

                        var uv = a + (b - a) * ((float)i / Steps) + (c - a) * ((float)j / Steps);
                        var x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * picture!.Width), 0, picture.Width - 1);
                        var y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * picture.Height), 0, picture.Height - 1);

                        if (picture.Pixels[(y * picture.Width + x) * 4 + 3] < Clear) {

                            return true;

                        }

                    }

                }

                return false;

            }

            for (var t = primitive.FirstIndex; t + 2 < primitive.FirstIndex + primitive.IndexCount; t += 3) {

                var corners = model.Indices.AsSpan(t, 3);
                var holed = picture is not null && Holes(model.Vertices[corners[0]].Uv, model.Vertices[corners[1]].Uv, model.Vertices[corners[2]].Uv);

                (holed ? cut : solid).AddRange(corners);

            }

            foreach (var (part, mode) in new[] { (solid, AlphaMode.Opaque), (cut, AlphaMode.Mask) }) {

                if (part.Count == 0) {

                    continue;

                }

                var made = Copy(material, i => i);

                made.AlphaMode = mode;
                made.DoubleSided = mode == AlphaMode.Mask;
                groups.Add((materials.Count, part));
                materials.Add(made);

            }

        }

        return Assemble([.. model.Vertices], groups, [.. materials], model.Textures);

    }

    // Writes a model with only the materials and pictures it uses.
    private void Save(string name, ModelData model, int pictures = 1024) {

        var used = model.Primitives.Select(p => p.Material).Distinct().ToList();
        var textures = new List<int>();

        int Texture(int index) {

            if (index < 0) {

                return -1;

            }

            if (!textures.Contains(index)) {

                textures.Add(index);

            }

            return textures.IndexOf(index);

        }

        var materials = used.Select(m => Copy(model.Materials[m], Texture)).ToArray();
        var kept = new HashSet<uint>(model.Indices).Order().ToArray();
        var moved = kept.Select((index, i) => (index, i)).ToDictionary(k => k.index, k => (uint)k.i);

        _parts.Save(name, new ModelData {

            Name = Path.GetFileName(name),
            Vertices = [.. kept.Select(i => model.Vertices[i])],
            Indices = [.. model.Indices.Select(i => moved[i])],

            Primitives = [.. model.Primitives.Select(p => p with { Material = used.IndexOf(p.Material) })],
            Meshes = [new MeshRange(0, model.Primitives.Length, Path.GetFileName(name))],
            Instances = [new MeshInstance(0, float4x4.Identity)],

            Materials = materials,
            Textures = SourceModel.Shrink([.. textures.Select(t => model.Textures[t])], pictures),

        });

    }

    private static float Radians(float degrees) => degrees * MathF.PI / 180;

    private static float4x4 Moved(float x, float y, float z) => float4x4.CreateTranslation(new float3(x, y, z));

}
