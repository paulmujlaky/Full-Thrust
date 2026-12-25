using System.Runtime.InteropServices;
using System.Text;
using Brutal.Numerics;
using FullThrust.Core.Rendering;

namespace FullThrust.Assets;

// A model ready for the GPU. The model's own textures are empty; its materials index Textures here.
public sealed class CookedModel {

    public required ModelData Model { get; init; }

    public required CookedTexture[] Textures { get; init; }

    public required MeshPart[] Parts { get; init; }
    public required PartLevel[] Levels { get; init; }

    // Each mesh's run of Parts.
    public required PartRange[] MeshParts { get; init; }

}

// Loads models through the derived cache, reading the glTF only when it has changed.
public static class ModelCooker {

    // Part of every key: raise it when the output or its layout changes.
    private const string Version = "6";

    // Levels are only worth cooking for models drawn through the model library; ground scatter carries its own.
    public static CookedModel Load(string path, bool levels) {

        var name = $"models/{Path.GetFileNameWithoutExtension(path)}";
        var key = DerivedCache.Key(Version, levels.ToString(), DerivedCache.Stamp(path));

        if (DerivedCache.Read(name, key) is { } cached) {

            var model = Read(cached);

            if (model.Textures.All(t => t.Available)) {

                return model;

            }

        }

        var cooked = Cook(GltfModelLoader.Load(path), levels);

        DerivedCache.Write(name, key, Write(cooked));

        return cooked;

    }

    // A catalog entry's model: its file, the hull its pieces make, or what stands in for a file that is not there. Null when there is nothing to show for it.
    public static CookedModel? Load(ModelDefinition definition, string modelsRoot) {

        if (definition.Pieces is { } pieces) {

            return HullBuilder.Build(definition.File, pieces, modelsRoot);

        }

        var path = Path.Combine(modelsRoot, definition.File);

        if (File.Exists(path)) {

            return Load(path, levels: true);

        }

        return definition.Spare is { } spare ? HullBuilder.Build(definition.File, [spare], modelsRoot) : null;

    }

    public static CookedModel Cook(ModelData model, bool levels) {

        var normals = model.Materials.Select(m => m.NormalTexture).ToHashSet();
        var others = model.Materials.SelectMany(m => new[] { m.BaseColorTexture, m.MetallicRoughnessTexture, m.OcclusionTexture, m.EmissiveTexture }).ToHashSet();
        var textures = new CookedTexture[model.Textures.Length];

        for (var i = 0; i < textures.Length; i++) {

            textures[i] = TextureCooker.Cook(model.Textures[i], normals.Contains(i) && !others.Contains(i));

        }

        model.Textures = [];

        MeshCooker.Compact(model);

        var (parts, runs, meshes) = levels ? MeshCooker.Cook(model) : ([], [], []);

        return new CookedModel { Model = model, Textures = textures, Parts = parts, Levels = runs, MeshParts = meshes };

    }

    private static byte[] Write(CookedModel cooked) {

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);

        var model = cooked.Model;

        writer.Write(model.Name);
        WriteArray(writer, model.Vertices);
        WriteArray(writer, model.Indices);
        WriteArray(writer, model.Primitives);
        WriteArray(writer, model.Instances);
        WriteArray<float3>(writer, [model.BoundsMin, model.BoundsMax]);

        writer.Write(model.Meshes.Length);

        foreach (var mesh in model.Meshes) {

            writer.Write(mesh.FirstPrimitive);
            writer.Write(mesh.PrimitiveCount);
            writer.Write(mesh.Name);

        }

        writer.Write(model.Materials.Length);

        foreach (var material in model.Materials) {

            writer.Write(material.Name);
            WriteArray<float4>(writer, [material.BaseColor, new float4(material.Emissive, material.NormalScale), new float4(material.Metallic, material.Roughness, material.OcclusionStrength, material.AlphaCutoff)]);
            WriteArray(writer, [material.BaseColorTexture, material.MetallicRoughnessTexture, material.NormalTexture, material.OcclusionTexture, material.EmissiveTexture, (int)material.AlphaMode, material.DoubleSided ? 1 : 0]);

        }

        writer.Write(cooked.Textures.Length);

        foreach (var texture in cooked.Textures) {

            writer.Write(texture.Key);
            writer.Write(texture.Name);
            WriteArray(writer, [texture.Width, texture.Height, texture.MipLevels, (int)texture.Encoding]);
            WriteArray<float3>(writer, [texture.Mean]);

        }

        WriteArray(writer, cooked.Parts);
        WriteArray(writer, cooked.Levels);
        WriteArray(writer, cooked.MeshParts);

        writer.Flush();

        return stream.ToArray();

    }

    private static CookedModel Read(byte[] bytes) {

        using var reader = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);

        var model = new ModelData {

            Name = reader.ReadString(),

            Vertices = ReadArray<MeshVertex>(reader),
            Indices = ReadArray<uint>(reader),
            Primitives = ReadArray<PrimitiveData>(reader),
            Instances = ReadArray<MeshInstance>(reader),

        };

        var bounds = ReadArray<float3>(reader);

        model.BoundsMin = bounds[0];
        model.BoundsMax = bounds[1];

        model.Meshes = new MeshRange[reader.ReadInt32()];

        for (var i = 0; i < model.Meshes.Length; i++) {

            model.Meshes[i] = new MeshRange(reader.ReadInt32(), reader.ReadInt32(), reader.ReadString());

        }

        model.Materials = new MaterialData[reader.ReadInt32()];

        for (var i = 0; i < model.Materials.Length; i++) {

            var name = reader.ReadString();
            var values = ReadArray<float4>(reader);
            var numbers = ReadArray<int>(reader);

            model.Materials[i] = new MaterialData {

                Name = name,
                BaseColor = values[0],
                Emissive = new float3(values[1].X, values[1].Y, values[1].Z),
                NormalScale = values[1].W,

                Metallic = values[2].X,
                Roughness = values[2].Y,
                OcclusionStrength = values[2].Z,
                AlphaCutoff = values[2].W,

                BaseColorTexture = numbers[0],
                MetallicRoughnessTexture = numbers[1],
                NormalTexture = numbers[2],
                OcclusionTexture = numbers[3],
                EmissiveTexture = numbers[4],

                AlphaMode = (AlphaMode)numbers[5],
                DoubleSided = numbers[6] != 0,

            };

        }

        var textures = new CookedTexture[reader.ReadInt32()];

        for (var i = 0; i < textures.Length; i++) {

            var key = reader.ReadString();
            var name = reader.ReadString();
            var numbers = ReadArray<int>(reader);

            textures[i] = new CookedTexture {

                Key = key,
                Name = name,

                Width = numbers[0],
                Height = numbers[1],
                MipLevels = numbers[2],

                Encoding = (TextureEncoding)numbers[3],
                Mean = ReadArray<float3>(reader)[0],

            };

        }

        return new CookedModel {

            Model = model,
            Textures = textures,

            Parts = ReadArray<MeshPart>(reader),
            Levels = ReadArray<PartLevel>(reader),
            MeshParts = ReadArray<PartRange>(reader),

        };

    }

    private static void WriteArray<T>(BinaryWriter writer, ReadOnlySpan<T> values) where T : unmanaged {

        writer.Write(values.Length);
        writer.Write(MemoryMarshal.AsBytes(values));

    }

    private static void WriteArray<T>(BinaryWriter writer, T[] values) where T : unmanaged => WriteArray(writer, new ReadOnlySpan<T>(values));

    private static T[] ReadArray<T>(BinaryReader reader) where T : unmanaged {

        var values = new T[reader.ReadInt32()];

        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));

        return values;

    }

}
