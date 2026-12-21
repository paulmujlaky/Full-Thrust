using Brutal.StbApi;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Poly Haven texture sets, as tools/Fetch-PolyHavenTextures.ps1 saves them: <id>/<id>_<map>_<resolution>.jpg.
public static class TextureSets {

    public static MaterialData Load(MeshBuilder mesh, string name, string folder, int maxTextureSize) {

        var textures = SourceModel.Shrink([Decode(folder, "diff", true), Decode(folder, "arm", false), Decode(folder, "nor_gl", false)], maxTextureSize);

        var material = new MaterialData {

            Name = name,

            BaseColorTexture = mesh.AddTexture(textures[0]),
            MetallicRoughnessTexture = mesh.AddTexture(textures[1]),
            NormalTexture = mesh.AddTexture(textures[2]),

        };

        // Poly Haven's ARM packs occlusion, roughness and metal in the channels glTF reads them from.
        material.OcclusionTexture = material.MetallicRoughnessTexture;

        return material;

    }

    private static TextureData Decode(string folder, string map, bool srgb) {

        var id = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var prefix = $"{id}_{map}_";

        // The largest resolution fetched wins; recipes cap it with maxTextureSize.
        var path = Directory.GetFiles(folder, $"{prefix}*k.jpg").MaxBy(p => int.Parse(Path.GetFileNameWithoutExtension(p)[prefix.Length..^1])) ?? throw new FileNotFoundException($"No {map} map in {folder}; fetch it with tools/Fetch-PolyHavenTextures.ps1.");

        using var image = Stb.Load(path, 4);

        return new TextureData {

            Name = Path.GetFileNameWithoutExtension(path),

            Width = image.Width,
            Height = image.Height,
            Pixels = image.AsSpan().ToArray(),

            Srgb = srgb,
            Jpeg = File.ReadAllBytes(path),

        };

    }

}
