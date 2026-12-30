using Brutal.StbApi;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Texture sets as they are downloaded: Poly Haven's <id>/<id>_<map>_<resolution>.jpg, and ambientCG's <id>/<id>_<resolution>-JPG_<Map>.jpg.
public static class TextureSets {

    public static MaterialData Load(MeshBuilder mesh, string name, string folder, int maxTextureSize) {

        var textures = SourceModel.Shrink(Read(folder), maxTextureSize);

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

    // What the colour of a neutral set averages to, linear.
    public const float NeutralMean = 0.5f;

    // The same without any colour of its own, for materials that bring theirs: only how much brighter or darker than its mean each place is.
    public static MaterialData LoadNeutral(MeshBuilder mesh, string name, string folder, int maxTextureSize, float contrast = 1) {

        var textures = SourceModel.Shrink(Read(folder), maxTextureSize);
        var color = textures[0];
        var bright = new float[color.Pixels.Length / 4];

        static float Linear(byte value) => MathF.Pow(value / 255f, 2.2f);

        for (var i = 0; i < bright.Length; i++) {

            bright[i] = 0.2126f * Linear(color.Pixels[i * 4]) + 0.7152f * Linear(color.Pixels[i * 4 + 1]) + 0.0722f * Linear(color.Pixels[i * 4 + 2]);

        }

        var mean = bright.Average();
        var pixels = new byte[color.Pixels.Length];

        for (var i = 0; i < bright.Length; i++) {

            pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = (byte)MathF.Round(255 * MathF.Pow(Math.Clamp((1 + (bright[i] / mean - 1) * contrast) * NeutralMean, 0, 1), 1 / 2.2f));
            pixels[i * 4 + 3] = 255;

        }

        var surface = mesh.AddTexture(textures[1]);

        return new MaterialData {

            Name = name,

            BaseColorTexture = mesh.AddTexture(new TextureData { Name = color.Name + "_neutral", Width = color.Width, Height = color.Height, Pixels = pixels, Srgb = true }),
            MetallicRoughnessTexture = surface,
            OcclusionTexture = surface,
            NormalTexture = mesh.AddTexture(textures[2]),

        };

    }

    // Colour, then occlusion, roughness and metal in one, then normals.
    private static TextureData[] Read(string folder) {

        if (Directory.GetFiles(folder, "*_Color.jpg") is not [var path]) {

            return [Decode(folder, "diff", true), Decode(folder, "arm", false), Decode(folder, "nor_gl", false)];

        }

        TextureData Map(string name, bool srgb) => Image(path.Replace("_Color.jpg", $"_{name}.jpg"), srgb);

        var rough = Map("Roughness", false);
        var metal = File.Exists(path.Replace("_Color.jpg", "_Metalness.jpg")) ? Map("Metalness", false) : null;

        for (var i = 0; i < rough.Pixels.Length; i += 4) {

            rough.Pixels[i] = 255;
            rough.Pixels[i + 2] = metal?.Pixels[i] ?? 0;

        }

        rough.Jpeg = SourceModel.EncodeJpeg(rough);

        return [Map("Color", true), rough, Map("NormalGL", false)];

    }

    private static TextureData Decode(string folder, string map, bool srgb) {

        var id = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var prefix = $"{id}_{map}_";

        // The largest resolution fetched wins; recipes cap it with maxTextureSize.
        var path = Directory.GetFiles(folder, $"{prefix}*k.jpg").MaxBy(p => int.Parse(Path.GetFileNameWithoutExtension(p)[prefix.Length..^1])) ?? throw new FileNotFoundException($"No {map} map in {folder}; fetch it with tools/Fetch-PolyHavenTextures.ps1.");

        return Image(path, srgb);

    }

    private static TextureData Image(string path, bool srgb) {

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
