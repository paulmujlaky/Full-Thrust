using Brutal.Numerics;
using Brutal.StbApi;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Third-party models brought into part space: node transforms baked, turned nose up, cropped, decimated and fitted to the part.
public static class SourceModel {

    public static ModelData Import(Recipe recipe, string modelsRoot) {

        var path = Path.Combine(modelsRoot, recipe.Source!);
        var standIn = recipe.StandIn is not null && !File.Exists(path);

        if (standIn) {

            path = Path.Combine(modelsRoot, recipe.StandIn!);
            Console.WriteLine($"{recipe.Output}: {recipe.Source} is missing, made from {recipe.StandIn}.");

        }

        var source = GltfModelLoader.Load(path);
        var rotation = Rotation(recipe.SourceUp, recipe.SourceRotationDeg);
        var low = Bound(recipe.CropMin, recipe.CropMinY, float.NegativeInfinity);
        var high = Bound(recipe.CropMax, recipe.CropMaxY, float.PositiveInfinity);

        var vertices = new List<MeshVertex>();
        var indices = new List<uint>();
        var primitives = new List<PrimitiveData>();
        var meshes = new List<MeshRange>();

        foreach (var instance in source.Instances) {

            var range = source.Meshes[instance.Mesh];

            var kept = standIn || recipe.KeepMeshes.Count == 0 || recipe.KeepMeshes.Exists(name => range.Name.Contains(name, StringComparison.OrdinalIgnoreCase));

            if (!kept || recipe.DropMeshes.Exists(name => range.Name.Contains(name, StringComparison.OrdinalIgnoreCase))) {

                continue;

            }

            var transform = instance.Transform * rotation;
            var remap = new Dictionary<uint, uint>();
            var first = primitives.Count;

            for (var p = range.FirstPrimitive; p < range.FirstPrimitive + range.PrimitiveCount; p++) {

                var primitive = source.Primitives[p];

                if (recipe.DropMaterials.Exists(name => source.Materials[primitive.Material].Name.Contains(name, StringComparison.OrdinalIgnoreCase))) {

                    continue;

                }

                var start = indices.Count;

                for (var i = primitive.FirstIndex; i + 2 < primitive.FirstIndex + primitive.IndexCount; i += 3) {

                    var centroid = float3.Zero;

                    for (var k = 0; k < 3; k++) {

                        centroid += float3.Transform(source.Vertices[source.Indices[i + k]].Position, transform) / 3;

                    }

                    if (centroid.X < low.X || centroid.Y < low.Y || centroid.Z < low.Z || centroid.X > high.X || centroid.Y > high.Y || centroid.Z > high.Z) {

                        continue;

                    }

                    for (var k = 0; k < 3; k++) {

                        var index = source.Indices[i + k];

                        if (!remap.TryGetValue(index, out var mapped)) {

                            mapped = (uint)vertices.Count;
                            remap[index] = mapped;
                            vertices.Add(Transform(source.Vertices[index], transform));

                        }

                        indices.Add(mapped);

                    }

                }

                if (indices.Count > start) {

                    primitives.Add(new PrimitiveData(start, indices.Count - start, primitive.Material));

                }

            }

            if (primitives.Count > first) {

                meshes.Add(new MeshRange(first, primitives.Count - first, range.Name));

            }

        }

        var model = new ModelData {

            Name = recipe.Output,
            Vertices = vertices.ToArray(),
            Indices = indices.ToArray(),
            Primitives = primitives.ToArray(),
            Meshes = meshes.ToArray(),
            Instances = Enumerable.Range(0, meshes.Count).Select(m => new MeshInstance(m, float4x4.Identity)).ToArray(),
            Materials = source.Materials,
            Textures = Shrink(standIn ? source.Textures : WithAlpha(source, recipe, modelsRoot), recipe.MaxTextureSize),

        };

        var over = recipe.Decimate > 0 && model.TriangleCount > recipe.Decimate;

        if (over && recipe.Blades is null) {

            Decimator.Reduce(model, recipe.Decimate);

        }

        model.ComputeBounds();
        Fit(model, recipe);

        // Fitted first, so every level of a tuft keeps the size of the whole one.
        if (over && recipe.Blades is not null) {

            switch (recipe.Blades) {

                case "thin":

                    Blades.Thin(model, recipe.Decimate);

                    break;

                case "redraw":

                    Console.WriteLine($"{recipe.Output}: blades {Blades.Redraw(model, recipe.Decimate):F2} times as wide.");

                    break;

                default:

                    throw new InvalidDataException($"{recipe.Output}: unknown blades '{recipe.Blades}'.");

            }

            model.ComputeBounds();

        }

        if (recipe.Stray > 0) {

            Slim(model, recipe.Decimate, (float)recipe.Stray);

        }

        return model;

    }

    // For what Decimator leaves far over budget because its open borders and texture seams hold it in place. No surface moves further than about `stray` metres, and cut-out cards stay whole.
    public static void Slim(ModelData model, int target, float stray) {

        const float Cell = 0.0005f;

        var cards = model.Primitives.Where(p => model.Materials[p.Material].AlphaMode != AlphaMode.Opaque).ToArray();
        var solid = new ModelData { Vertices = model.Vertices, Indices = model.Indices, Primitives = [.. model.Primitives.Except(cards)], Meshes = model.Meshes, Materials = model.Materials, Textures = model.Textures };

        if (target <= 0 || solid.Primitives.Sum(p => p.IndexCount / 3) <= target) {

            return;

        }

        MeshCleaner.Weld(solid, 0, 0, Cell);
        Slimmer.Reduce(solid, target, Cell, stray, prune: false);

        var indices = solid.Indices.ToList();
        var primitives = solid.Primitives.ToList();

        foreach (var card in cards) {

            primitives.Add(new PrimitiveData(indices.Count, card.IndexCount, card.Material));
            indices.AddRange(model.Indices.AsSpan(card.FirstIndex, card.IndexCount));

        }

        model.Indices = [.. indices];
        model.Primitives = [.. primitives];
        model.Meshes = [new MeshRange(0, primitives.Count, model.Meshes[0].Name)];
        model.Instances = [new MeshInstance(0, float4x4.Identity)];

        MeshCooker.Compact(model);
        model.ComputeBounds();

    }

    private static TextureData[] WithAlpha(ModelData source, Recipe recipe, string modelsRoot) {

        if (recipe.Alpha is null) {

            return source.Textures;

        }

        var textures = (TextureData[])source.Textures.Clone();
        var path = Path.Combine(modelsRoot, recipe.Alpha);

        foreach (var material in source.Materials) {

            if (material.AlphaMode != AlphaMode.Opaque && material.BaseColorTexture >= 0) {

                textures[material.BaseColorTexture] = Coverage.Merge(source.Textures[material.BaseColorTexture], path);
                material.AlphaMode = AlphaMode.Mask;
                material.AlphaCutoff = 0.5f;

            }

        }

        return textures;

    }

    public static float4x4 Rotation(double[]? up, double[] degrees) {

        var upright = up is { Length: >= 3 } ? float4x4.CreateFromQuaternion(Generators.FromTo(float3.NormalizeOrZero(new float3((float)up[0], (float)up[1], (float)up[2])), float3.UnitY)) : float4x4.Identity;

        return upright * float4x4.CreateRotationX((float)(degrees[0] * Math.PI / 180)) * float4x4.CreateRotationY((float)(degrees[1] * Math.PI / 180)) * float4x4.CreateRotationZ((float)(degrees[2] * Math.PI / 180));

    }

    // Centres the model on its bounds and scales it to the recipe's diameter and length.
    private static void Fit(ModelData model, Recipe recipe) {

        var fit = recipe.Fit.ToLowerInvariant();

        if (fit == "none") {

            return;

        }

        var size = model.BoundsMax - model.BoundsMin;
        var center = (model.BoundsMin + model.BoundsMax) * 0.5f;

        if (recipe.SourceDiameter > 0) {

            size = new float3((float)recipe.SourceDiameter, size.Y, (float)recipe.SourceDiameter);
            center = recipe.SourceAxis is { Length: >= 2 } axis ? new float3((float)axis[0], center.Y, (float)axis[1]) : center;

        }

        // Scatter props stand on their lowest point, sized by their widest horizontal extent or else their height.
        if (fit == "ground") {

            center = new float3(center.X, model.BoundsMin.Y, center.Z);

            var across = MathF.Max(size.X, size.Z);
            var uniform = recipe.Diameter > 0 && across > 0 ? (float)recipe.Diameter / across : recipe.Length > 0 && size.Y > 0 ? (float)recipe.Length / size.Y : 1;

            Rescale(model, center, new float3(uniform));

            return;

        }

        var target = new float3((float)recipe.Diameter, (float)recipe.Length, (float)recipe.Diameter);
        var ratio = target / size;

        var scale = fit switch {

            "stretch" => ratio,
            "uniform" => new float3(MathF.Min(ratio.X, MathF.Min(ratio.Y, ratio.Z))),
            "length" => new float3(ratio.Y),
            _ => throw new InvalidDataException($"{recipe.Output}: unknown fit '{recipe.Fit}'."),

        };

        Rescale(model, center, scale);

    }

    private static void Rescale(ModelData model, float3 center, float3 scale) {

        for (var i = 0; i < model.Vertices.Length; i++) {

            ref var vertex = ref model.Vertices[i];

            vertex.Position = (vertex.Position - center) * scale;
            vertex.Normal = float3.NormalizeOrZero(vertex.Normal / scale);

            var tangent = float3.NormalizeOrZero(new float3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z) * scale);

            vertex.Tangent = new float4(tangent, vertex.Tangent.W);

        }

        model.ComputeBounds();

    }

    public static TextureData[] Shrink(TextureData[] textures, int limit) {

        if (limit <= 0) {

            return textures;

        }

        return textures.Select(texture => {

            var jpeg = texture.Jpeg is not null;
            var shrunk = false;

            while (Math.Max(texture.Width, texture.Height) > limit && texture.Width > 1 && texture.Height > 1) {

                texture = Halve(texture);
                shrunk = true;

            }

            if (shrunk && jpeg) {

                texture.Jpeg = EncodeJpeg(texture);

            }

            return texture;

        }).ToArray();

    }

    public static byte[] EncodeJpeg(TextureData texture) {

        var path = Path.Combine(Path.GetTempPath(), $"modelgen-{Guid.NewGuid():N}.jpg");

        try {

            if (!Stb.WriteJpg(path, texture.Width, texture.Height, 4, texture.Pixels, 92)) {

                throw new IOException($"Could not encode {texture.Name} as JPEG.");

            }

            return File.ReadAllBytes(path);

        } finally {

            File.Delete(path);

        }

    }

    // Box filter in linear space for data maps; colour maps average in sRGB, which is close enough for a 2x step.
    private static TextureData Halve(TextureData texture) {

        var width = texture.Width / 2;
        var height = texture.Height / 2;
        var pixels = new byte[width * height * 4];

        for (var y = 0; y < height; y++) {

            for (var x = 0; x < width; x++) {

                for (var c = 0; c < 4; c++) {

                    var sum = 0;

                    for (var k = 0; k < 4; k++) {

                        sum += texture.Pixels[((y * 2 + k / 2) * texture.Width + x * 2 + k % 2) * 4 + c];

                    }

                    pixels[(y * width + x) * 4 + c] = (byte)((sum + 2) / 4);

                }

            }

        }

        return new TextureData { Name = texture.Name, Width = width, Height = height, Pixels = pixels, Srgb = texture.Srgb };

    }

    private static MeshVertex Transform(MeshVertex vertex, float4x4 transform) {

        var tangent = float3.TransformNormal(new float3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z), transform);

        vertex.Position = float3.Transform(vertex.Position, transform);
        vertex.Normal = float3.NormalizeOrZero(float3.TransformNormal(vertex.Normal, transform));
        vertex.Tangent = new float4(tangent.LengthSquared() > 0 ? float3.NormalizeOrZero(tangent) : float3.UnitX, vertex.Tangent.W);

        return vertex;

    }

    private static float3 Bound(double[]? box, double y, float fallback) {

        if (box is { Length: >= 3 }) {

            return new float3((float)box[0], (float)box[1], (float)box[2]);

        }

        return new float3(fallback, double.IsInfinity(y) ? fallback : (float)y, fallback);

    }

}
