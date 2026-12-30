using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Scatter models, each centred on its origin, up towards +Y, sized in metres.
public static class Generators {

    public static ModelData Build(Recipe recipe, string modelsRoot) {

        return recipe.Type.ToLowerInvariant() switch {

            "crop" => SourceModel.Import(recipe, modelsRoot),
            "plant" => Botanical.Build(recipe),
            "scanned-tree" => TreeScan.Build(recipe, modelsRoot),
            "formation" => Formation.Build(recipe, modelsRoot),
            "litter" => Litter.Build(recipe, modelsRoot),
            "tower" => Structures.Tower(recipe, modelsRoot),
            "cables" => Structures.Cables(recipe),
            "hall-floor" => Hall.Floor(recipe, modelsRoot),
            "hall-wall" => Hall.Wall(recipe, modelsRoot),
            "skin" => Hall.Skin(recipe, modelsRoot),
            _ => throw new InvalidDataException($"{recipe.Output}: unknown recipe type '{recipe.Type}'."),

        };

    }

    public static floatQuat FromTo(float3 from, float3 to) {

        var dot = float3.Dot(from, to);

        if (dot < -0.9999f) {

            return floatQuat.CreateFromAxisAngle(float3.UnitX, MathF.PI);

        }

        var cross = float3.Cross(from, to);

        return floatQuat.Normalize(new floatQuat(cross.X, cross.Y, cross.Z, 1 + dot));

    }

}
