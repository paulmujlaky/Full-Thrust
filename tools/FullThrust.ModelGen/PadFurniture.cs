using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// What stands on and beside a launch platform.
public static partial class Structures {

    // Wires from tower to tower round a pad, `half` its sides, sagging between their tops.
    public static ModelData Cables(Recipe recipe) {

        const int Steps = 14;

        var mesh = new MeshBuilder();
        var steel = mesh.AddMaterial(new MaterialData { Name = "wire", BaseColor = new float4(0.12f, 0.12f, 0.12f, 1), Metallic = 0, Roughness = 0.6f });
        var (x, z, high) = ((float)recipe.Half[0], (float)recipe.Half[1], (float)recipe.Length);

        Span<float3> tops = [new(-x, high, -z), new(x, high, -z), new(x, high, z), new(-x, high, z)];

        for (var side = 0; side < tops.Length; side++) {

            var (from, to) = (tops[side], tops[(side + 1) % tops.Length]);
            var last = from;

            for (var i = 1; i <= Steps; i++) {

                var share = (float)i / Steps;
                var next = float3.Lerp(from, to, share) - Up(16 * share * (1 - share));

                mesh.Strut(last, next, 0.09f, steel);
                last = next;

            }

        }

        return mesh.Build(recipe.Output);

    }

}
