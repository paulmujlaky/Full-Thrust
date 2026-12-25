using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// What stands on and beside a launch platform.
public static partial class Structures {

    // Of the ramp and the road it leads to: half their width, how far from the middle the ramp ends, and the road.
    private const float RoadHalf = 7;
    private const float RampFoot = 100;
    private const float RoadEnd = 150;

    // The deluge's pipes along the trench: how far they run past its walls and along it, and their height over the paving.
    private const float MainOff = 2.4f;
    private const float MainEnd = 41;
    private const float MainRise = 0.75f;
    private const float MainRadius = 0.42f;

    private static void Furnish(MeshBuilder mesh, float2 half, float height, float gap, int top, int road, int steel, int paint) {

        Ramp(mesh, half.X, height, road, steel);

        for (var side = -1; side <= 1; side += 2) {

            var x = side * (gap + MainOff);
            var y = height + MainRise;

            mesh.Pipe(new float3(x, y, -MainEnd), new float3(x, y, MainEnd), MainRadius, paint, 16);

            foreach (var end in (ReadOnlySpan<float>)[-MainEnd, MainEnd]) {

                mesh.Pipe(new float3(x, y, end), new float3(x, y, end + MathF.Sign(end) * 0.25f), MainRadius * 1.25f, paint, 16);
                mesh.Cylinder(MainRadius * 1.25f, 0, 0.05f, paint, 16, float4x4.CreateRotationX(MathF.Sign(end) * MathF.PI / 2) * float4x4.CreateTranslation(x, y, end + MathF.Sign(end) * 0.25f));

            }

            for (var z = -40f; z <= 40; z += 5) {

                mesh.Box(new float3(x - 0.55f, height, z - 0.2f), new float3(x + 0.55f, height + MainRise - MainRadius * 0.6f, z + 0.2f), top);

                // Branches over the kerb and down into the trench, clear of the mount.
                if (MathF.Abs(z) < 12) {

                    continue;

                }

                var over = new float3(side * (gap - 0.5f), y + 0.5f, z + 1);

                mesh.Pipe(new float3(x, y, z + 1), over, 0.17f, paint);
                mesh.Pipe(over, new float3(side * (gap - 0.9f), height - 1.1f, z + 1), 0.17f, paint);

            }

            // The feed, across the paving and down the bank.
            mesh.Pipe(new float3(x, y, side * 30), new float3(side * (half.X + 1), y, side * 30), MainRadius, paint, 16);
            mesh.Pipe(new float3(side * (half.X + 1), y, side * 30), new float3(side * (half.X + height * 2.2f + 3), 0.4f, side * 30), MainRadius, paint, 16);
            mesh.Pipe(new float3(side * (half.X + height * 2.2f + 3), 0.4f, side * 30), new float3(side * 95, 0.4f, side * 30), MainRadius, paint, 16);

            for (var across = gap + 8; across < half.X; across += 7) {

                mesh.Box(new float3(side * across - 0.2f, height, side * 30 - 0.55f), new float3(side * across + 0.2f, height + MainRise - MainRadius * 0.6f, side * 30 + 0.55f), top);

            }

        }

        // Equipment rooms, with a door and air conditioning.
        foreach (var (x, z, turned) in (ReadOnlySpan<(float, float, bool)>)[(-47, 38, false), (-38, 52, false), (38, -48, true), (30, 58, true)]) {

            var (w, d) = turned ? (5f, 3f) : (3f, 5f);

            mesh.Box(new float3(x - w, height, z - d), new float3(x + w, height + 3.4f, z + d), top, uvMetres: 3);
            mesh.Box(new float3(x - w - 0.2f, height + 3.4f, z - d - 0.2f), new float3(x + w + 0.2f, height + 3.65f, z + d + 0.2f), paint);
            mesh.Box(new float3(x - 0.9f, height + 3.65f, z - 0.9f), new float3(x + 0.9f, height + 4.9f, z + 0.9f), steel);
            mesh.Box(new float3(x + w, height, z - 0.6f), new float3(x + w + 0.06f, height + 2.2f, z + 0.6f), steel);

        }

        // Floodlights look in from the edge.
        foreach (var (x, z) in (ReadOnlySpan<(float, float)>)[(-56, -30), (-56, 24), (56, -30), (56, 30), (-28, 64), (28, -64)]) {

            var foot = new float3(x, height, z);

            mesh.Pipe(foot, foot + Up(14), 0.16f, paint, 8);
            mesh.Box(foot + new float3(-0.5f, 0, -0.5f), foot + new float3(0.5f, 0.6f, 0.5f), top);
            mesh.Box(foot + new float3(-1.4f, 13.6f, -0.12f), foot + new float3(1.4f, 14.6f, 0.12f), steel);

        }

        Fence(mesh, half, height, steel);

    }

    // From the paving down to the road that leads to the hangar.
    private static void Ramp(MeshBuilder mesh, float edge, float height, int road, int rail) {

        const float Thick = 0.35f;

        var steps = 12;

        // Eased at both ends, so that nothing long grounds on it.
        float Height(int i) => float.Lerp(height + 0.02f, Thick, Smooth((float)i / steps));
        float Along(int i) => float.Lerp(edge - 4, RampFoot, (float)i / steps);

        for (var i = 0; i < steps; i++) {

            var (a, b) = (new float3(Along(i), Height(i), 0), new float3(Along(i + 1), Height(i + 1), 0));
            var wide = new float3(0, 0, RoadHalf);

            mesh.Quad(a + wide, b + wide, b - wide, a - wide, road, a.X / 5, b.X / 5);

            foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

                var (p, q) = (a + wide * side, b + wide * side);
                var (low, far) = (new float3(p.X, 0, p.Z), new float3(q.X, 0, q.Z));

                if (side > 0) {

                    mesh.Quad(low, far, q, p, road, 0, 1);

                } else {

                    mesh.Quad(far, low, p, q, road, 0, 1);

                }

                mesh.Strut(p, p + Up(1.1f), 0.07f, rail);
                mesh.Strut(p + Up(1.1f), q + Up(1.1f), 0.07f, rail);
                mesh.Strut(p + Up(0.6f), q + Up(0.6f), 0.05f, rail);

            }

        }

        mesh.Box(new float3(RampFoot, -1, -RoadHalf), new float3(RoadEnd, Thick, RoadHalf), road, uvMetres: 5);

    }

    // Railings round the edge of the paving, open at the ramp.
    private static void Fence(MeshBuilder mesh, float2 half, float height, int rail) {

        var (x, z) = (half.X - 0.4f, half.Y - 0.4f);

        Span<(float3 From, float3 To)> runs = [

            (new(-x, height, -z), new(x, height, -z)), (new(-x, height, z), new(x, height, z)), (new(-x, height, -z), new(-x, height, z)),
            (new(x, height, -z), new(x, height, -RoadHalf)), (new(x, height, RoadHalf), new(x, height, z)),

        ];

        foreach (var (from, to) in runs) {

            var posts = (int)((to - from).Length() / 3);

            for (var i = 0; i <= posts; i++) {

                var foot = float3.Lerp(from, to, (float)i / posts);

                mesh.Strut(foot, foot + Up(1.1f), 0.07f, rail);

            }

            mesh.Strut(from + Up(0.6f), to + Up(0.6f), 0.05f, rail);
            mesh.Strut(from + Up(1.1f), to + Up(1.1f), 0.07f, rail);

        }

    }

    // Where vehicles are put together: a long hall with a low roof along x, its open end towards -X.
    public static ModelData Hall(Recipe recipe, string modelsRoot) {

        const float Eaves = 0.78f;
        const float Bay = 6;

        var mesh = new MeshBuilder();
        var tile = (float)recipe.TileMetres;
        var skin = mesh.AddMaterial(TextureSets.Load(mesh, "skin", Folder(recipe, "skin", modelsRoot), recipe.MaxTextureSize));
        var floor = mesh.AddMaterial(TextureSets.Load(mesh, "floor", Folder(recipe, "floor", modelsRoot), recipe.MaxTextureSize));
        var trim = mesh.AddMaterial(new MaterialData { Name = "trim", BaseColor = new float4(0.05f, 0.055f, 0.065f, 1), Metallic = 0, Roughness = 0.6f });

        var (length, wide, high) = ((float)recipe.Length / 2, (float)recipe.Half[0], (float)recipe.Half[1]);
        var eaves = high * Eaves;

        mesh.Box(new float3(-length - 14, -1, -wide - 6), new float3(length + 4, 0.3f, wide + 6), floor, uvMetres: 4);
        mesh.Box(new float3(-length, 0.3f, -wide), new float3(length, eaves, wide), skin, uvMetres: tile);

        foreach (var side in (ReadOnlySpan<int>)[-1, 1]) {

            var (low, ridge) = (side * (wide + 0.8f), high);
            var (a, b) = (new float3(side * -length, eaves, low), new float3(side * length, eaves, low));
            var up = new float3(0, ridge - eaves, -low);

            mesh.Quad(a, b, b + up, a + up, skin, 0, wide / tile);

            for (var x = -length + Bay; x < length; x += Bay) {

                mesh.Box(new float3(x - 0.2f, 0.3f, side > 0 ? wide : -wide - 0.35f), new float3(x + 0.2f, eaves, side > 0 ? wide + 0.35f : -wide), trim);

            }

            // The gable at either end.
            var end = side * length;
            var first = mesh.Vertex(new MeshVertex(new float3(end, eaves, -wide * side), new float3(side, 0, 0), new float2(-wide, 0) / tile));

            mesh.Vertex(new MeshVertex(new float3(end, eaves, wide * side), new float3(side, 0, 0), new float2(wide, 0) / tile));
            mesh.Vertex(new MeshVertex(new float3(end, high, 0), new float3(side, 0, 0), new float2(0, eaves - high) / tile));
            mesh.Triangle(first, first + 2, first + 1, skin);

        }

        // The door, a row of windows, and a band under the roof.
        mesh.Box(new float3(-length - 0.12f, 0.3f, -wide * 0.62f), new float3(-length, eaves * 0.86f, wide * 0.62f), trim);
        mesh.Box(new float3(-length - 0.05f, eaves - 0.9f, -wide - 0.05f), new float3(length + 0.05f, eaves, wide + 0.05f), trim);

        return mesh.Build(recipe.Output);

    }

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

    private static float Smooth(float x) => x * x * (3 - 2 * x);

}
