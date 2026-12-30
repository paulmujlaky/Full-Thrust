using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Site structures framed from struts and slabs and skinned with photographed texture sets; origin at the base centre, +X towards the pad.
public static partial class Structures {

    private const float Column = 0.6f;
    private const float Girt = 0.35f;
    private const float Brace = 0.2f;

    public static ModelData Tower(Recipe recipe, string modelsRoot) {

        var mesh = new MeshBuilder();
        var tile = (float)recipe.TileMetres;
        var frame = mesh.AddMaterial(new MaterialData { Name = "frame", BaseColor = new float4(0.40f, 0.41f, 0.41f, 1), Metallic = 0.1f, Roughness = 0.55f });
        var deck = mesh.AddMaterial(TextureSets.Load(mesh, "deck", Folder(recipe, "deck", modelsRoot), recipe.MaxTextureSize));

        var height = (float)recipe.Length;
        var half = (float)recipe.Diameter / 2;
        var spacing = (float)recipe.DeckSpacing;

        // Bays a little shorter than they are wide keep the bracing near 45 degrees.
        var bays = Math.Max(1, (int)MathF.Round(height / (half * 1.5f)));

        Span<float3> corners = [new(-half, 0, -half), new(half, 0, -half), new(half, 0, half), new(-half, 0, half)];

        foreach (var corner in corners) {

            mesh.Strut(corner, corner + Up(height), Column, frame, tile);

        }

        for (var bay = 1; bay <= bays; bay++) {

            var top = height * bay / bays;
            var bottom = height * (bay - 1) / bays;

            for (var c = 0; c < corners.Length; c++) {

                var a = corners[c];
                var b = corners[(c + 1) % corners.Length];

                mesh.Strut(a + Up(top), b + Up(top), Girt, frame, tile);
                mesh.Strut(a + Up(bottom), b + Up(top), Brace, frame, tile);
                mesh.Strut(b + Up(bottom), a + Up(top), Brace, frame, tile);

            }

        }

        if (spacing > 0) {

            for (var y = spacing; y <= height + 0.01f; y += spacing) {

                Deck(mesh, Up(y), half + 1, half + 1, deck, frame, tile);

            }

        }

        if (recipe.Reach > 0) {

            var level = spacing > 0 ? MathF.Floor(height * 0.75f / spacing) * spacing : height * 0.75f;
            var start = half + 1;
            var end = start + (float)recipe.Reach;

            Deck(mesh, new float3((start + end) / 2, level, 0), (end - start) / 2, 0.9f, deck, frame, tile);

            foreach (var side in (ReadOnlySpan<float>)[-0.8f, 0.8f]) {

                mesh.Strut(new float3(half, level - 6, side), new float3(start + (end - start) * 0.6f, level - 0.25f, side), Girt, frame, tile);

            }

        }

        mesh.Cylinder(0.2f, height, height * 1.25f, frame, 12);

        return mesh.Build(recipe.Output);

    }

    // A plated floor with posts and two rails around its edge.
    private static void Deck(MeshBuilder mesh, float3 center, float halfWidth, float halfDepth, int floor, int rail, float tile) {

        mesh.Box(center + new float3(-halfWidth, -0.25f, -halfDepth), center + new float3(halfWidth, 0, halfDepth), floor, uvMetres: tile);

        Span<float3> corners = [new(-halfWidth, 0, -halfDepth), new(halfWidth, 0, -halfDepth), new(halfWidth, 0, halfDepth), new(-halfWidth, 0, halfDepth)];

        for (var side = 0; side < corners.Length; side++) {

            var start = center + corners[side];
            var end = center + corners[(side + 1) % corners.Length];
            var posts = (int)MathF.Ceiling((end - start).Length() / 2);

            for (var post = 0; post < posts; post++) {

                var foot = start + (end - start) * ((float)post / posts);

                mesh.Strut(foot, foot + Up(1.1f), 0.07f, rail, tile);

            }

            mesh.Strut(start + Up(0.55f), end + Up(0.55f), 0.06f, rail, tile);
            mesh.Strut(start + Up(1.1f), end + Up(1.1f), 0.08f, rail, tile);

        }

    }

    private static float3 Up(float y) => new(0, y, 0);

    private static string Folder(Recipe recipe, string slot, string modelsRoot) {

        if (!recipe.Materials.TryGetValue(slot, out var folder)) {

            throw new InvalidDataException($"{recipe.Output}: no '{slot}' texture set in materials.");

        }

        return Path.Combine(modelsRoot, folder);

    }

}
