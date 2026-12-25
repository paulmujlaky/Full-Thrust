using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Assets;

// Puts a stage's hull together as one model: kit models made as wide and as long as it needs, and plain shapes drawn from their measurements.
public static class HullBuilder {

    private sealed class Heap {

        public readonly List<MeshVertex> Vertices = [];
        public readonly List<List<uint>> Indices = [];
        public readonly List<MaterialData> Materials = [];
        public readonly List<CookedTexture> Textures = [];

        public int Material(MaterialData material) {

            var index = Materials.FindIndex(m => Same(m, material));

            if (index >= 0) {

                return index;

            }

            Materials.Add(material);
            Indices.Add([]);

            return Materials.Count - 1;

        }

        public int Texture(CookedTexture texture) {

            var index = Textures.FindIndex(t => t.Key == texture.Key);

            if (index >= 0) {

                return index;

            }

            Textures.Add(texture);

            return Textures.Count - 1;

        }

        private static bool Same(MaterialData a, MaterialData b) => a.Name == b.Name && a.BaseColor == b.BaseColor && a.Metallic == b.Metallic && a.Roughness == b.Roughness && a.BaseColorTexture == b.BaseColorTexture && a.NormalTexture == b.NormalTexture && a.DoubleSided == b.DoubleSided;

    }

    public static CookedModel Build(string name, IReadOnlyList<HullPieceData> pieces, string modelsRoot) {

        var heap = new Heap();

        foreach (var piece in pieces) {

            var path = piece.Model is { } model ? Path.Combine(modelsRoot, model) : null;

            if (path is not null && File.Exists(path)) {

                Add(heap, ModelCooker.Load(path, levels: false), piece, fit: true);

            } else if (piece.Shape is not null) {

                Add(heap, new CookedModel { Model = HullShapes.Build(piece), Textures = [], Parts = [], Levels = [], MeshParts = [] }, piece, fit: false);

            }

        }

        var indices = new List<uint>();
        var primitives = new List<PrimitiveData>();

        for (var m = 0; m < heap.Materials.Count; m++) {

            primitives.Add(new PrimitiveData(indices.Count, heap.Indices[m].Count, m));
            indices.AddRange(heap.Indices[m]);

        }

        var data = new ModelData {

            Name = name,
            Vertices = [.. heap.Vertices],
            Indices = [.. indices],
            Primitives = [.. primitives],
            Meshes = [new MeshRange(0, primitives.Count, name)],
            Instances = [new MeshInstance(0, float4x4.Identity)],
            Materials = [.. heap.Materials],

        };

        data.ComputeBounds();
        MeshCooker.Compact(data);

        var (parts, levels, meshes) = MeshCooker.Cook(data);

        return new CookedModel { Model = data, Textures = [.. heap.Textures], Parts = parts, Levels = levels, MeshParts = meshes };

    }

    // Copies one piece in, turned and set at its height; `fit` makes it as wide and as long as the piece asks for.
    private static void Add(Heap heap, CookedModel cooked, HullPieceData piece, bool fit) {

        var source = cooked.Model;
        var textures = cooked.Textures.Select(heap.Texture).ToArray();
        var materials = source.Materials.Select(m => heap.Material(Remap(m, textures))).ToArray();
        var wide = fit ? (float)piece.Wide : 1;
        var turn = floatQuat.CreateFromAxisAngle(float3.UnitY, (float)(piece.YawDeg * Math.PI / 180));

        foreach (var instance in source.Instances) {

            var mesh = source.Meshes[instance.Mesh];
            var moved = new Dictionary<uint, uint>();

            float4x4.Invert(instance.Transform, out var inverse);

            var normals = float4x4.Transpose(inverse);

            for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                var primitive = source.Primitives[p];
                var into = heap.Indices[materials[primitive.Material]];

                for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i++) {

                    var index = source.Indices[i];

                    if (!moved.TryGetValue(index, out var to)) {

                        moved[index] = to = (uint)heap.Vertices.Count;
                        heap.Vertices.Add(Place(source.Vertices[index], instance.Transform, normals));

                    }

                    into.Add(to);

                }

            }

        }

        MeshVertex Place(MeshVertex vertex, in float4x4 transform, in float4x4 normals) {

            var at = float3.Transform(vertex.Position, transform);
            var (height, steep) = fit ? Height(piece, at.Y) : (at.Y, 1);
            var normal = float3.TransformNormal(vertex.Normal, normals) / new float3(wide, steep, wide);
            var tangent = float3.TransformNormal(new float3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z), transform) * new float3(wide, steep, wide);

            vertex.Position = turn * new float3(at.X * wide, height, at.Z * wide) + new float3(0, (float)(fit ? piece.Y : piece.Y + piece.Rise), 0);
            vertex.Normal = turn * float3.NormalizeOrZero(normal);
            vertex.Tangent = new float4(turn * float3.NormalizeOrZero(tangent), vertex.Tangent.W);

            return vertex;

        }

    }

    // Where a height in the model ends up, and how much it is drawn out there.
    private static (float Height, float Steep) Height(HullPieceData piece, float height) {

        var (from, to) = (piece.From, piece.To);

        if (from.Length < 2) {

            return (height * (float)piece.Wide, (float)piece.Wide);

        }

        // Details hung below or above the hull keep their shape.
        if (height <= from[0]) {

            return ((float)(to[0] + (height - from[0]) * piece.Wide), (float)piece.Wide);

        }

        for (var i = 1; i < from.Length; i++) {

            if (height <= from[i]) {

                var steep = (to[i] - to[i - 1]) / (from[i] - from[i - 1]);

                return ((float)(to[i - 1] + (height - from[i - 1]) * steep), (float)steep);

            }

        }

        return ((float)(to[^1] + (height - from[^1]) * piece.Wide), (float)piece.Wide);

    }

    private static MaterialData Remap(MaterialData m, int[] textures) {

        int At(int index) => index >= 0 ? textures[index] : -1;

        return new MaterialData {

            Name = m.Name,
            BaseColor = m.BaseColor,
            Metallic = m.Metallic,
            Roughness = m.Roughness,
            Emissive = m.Emissive,
            NormalScale = m.NormalScale,
            OcclusionStrength = m.OcclusionStrength,
            BaseColorTexture = At(m.BaseColorTexture),
            MetallicRoughnessTexture = At(m.MetallicRoughnessTexture),
            NormalTexture = At(m.NormalTexture),
            OcclusionTexture = At(m.OcclusionTexture),
            EmissiveTexture = At(m.EmissiveTexture),
            AlphaMode = m.AlphaMode,
            AlphaCutoff = m.AlphaCutoff,
            DoubleSided = m.DoubleSided,

        };

    }

}
