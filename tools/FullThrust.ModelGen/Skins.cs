using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// A panel with a skin and nothing else, for its material: the game puts it on hulls of its own.
public static class Skins {

    public static ModelData Build(Recipe recipe, string modelsRoot) {

        var mesh = new MeshBuilder();
        var folder = Path.Combine(modelsRoot, recipe.Source!);
        var color = recipe.Tint is [var red, var green, var blue] ? new float3((float)red, (float)green, (float)blue) : float3.One;
        var skin = TextureSets.LoadNeutral(mesh, Path.GetFileNameWithoutExtension(recipe.Output), folder, recipe.MaxTextureSize, (float)recipe.Contrast);

        skin.BaseColor = new float4(color / TextureSets.NeutralMean, 1);
        skin.Metallic = 1;
        skin.Roughness = (float)recipe.Roughness;
        skin.NormalScale = (float)recipe.Relief;

        var material = mesh.AddMaterial(skin);

        uint Corner(float x, float y) => mesh.Vertex(new MeshVertex(new float3(x, y, 0), float3.UnitZ, new float2(x, -y)));

        var (a, b, c, d) = (Corner(-1, -1), Corner(1, -1), Corner(1, 1), Corner(-1, 1));

        mesh.Triangle(a, b, c, material);
        mesh.Triangle(a, c, d, material);

        return mesh.Build(recipe.Output);

    }

}
