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
        var frame = mesh.AddMaterial(TextureSets.Load(mesh, "frame", Folder(recipe, "frame", modelsRoot), recipe.MaxTextureSize));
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

    // A launch platform: a paved mound with banked sides, cut through by a flame trench along z whose bed parts the exhaust under the mount and climbs to the top at both ends.
    public static ModelData Platform(Recipe recipe, string modelsRoot) {

        // Metres the banks run out for each one they fall, and a kerb along the trench.
        const float Slope = 2.2f;
        const float Kerb = 0.35f;

        var mesh = new MeshBuilder();
        var tile = (float)recipe.TileMetres;
        var top = mesh.AddMaterial(TextureSets.Load(mesh, "top", Folder(recipe, "top", modelsRoot), recipe.MaxTextureSize));
        var concrete = TextureSets.Load(mesh, "wall", Folder(recipe, "wall", modelsRoot), recipe.MaxTextureSize);
        var wall = mesh.AddMaterial(concrete);
        var steel = mesh.AddMaterial(new MaterialData { Name = "rail", BaseColor = new float4(0.30f, 0.31f, 0.31f, 1), Metallic = 0.3f, Roughness = 0.6f });
        // Years of exhaust have burnt the trench darker than the walls beside it.
        var burnt = mesh.AddMaterial(new MaterialData { Name = "burnt", BaseColor = new float4(0.42f, 0.39f, 0.36f, 1), BaseColorTexture = concrete.BaseColorTexture, MetallicRoughnessTexture = concrete.MetallicRoughnessTexture, NormalTexture = concrete.NormalTexture, OcclusionTexture = concrete.OcclusionTexture });
        var slope = mesh.AddMaterial(TextureSets.Load(mesh, "bank", Folder(recipe, "bank", modelsRoot), recipe.MaxTextureSize));
        var road = mesh.AddMaterial(TextureSets.Load(mesh, "road", Folder(recipe, "road", modelsRoot), recipe.MaxTextureSize));
        var paint = mesh.AddMaterial(new MaterialData { Name = "paint", BaseColor = new float4(0.72f, 0.73f, 0.72f, 1), Metallic = 0, Roughness = 0.45f });

        var half = new float2((float)recipe.Half[0], (float)recipe.Half[1]);
        var gap = (float)recipe.TrenchHalf;
        var bed = recipe.Bed.Select(p => new float2((float)p[0], (float)p[1])).ToArray();
        var height = bed[^1].Y;
        var end = bed[^1].X;
        var bank = height * Slope;

        // Two paved halves, and the strips past the trench's ends.
        Paved(-half.X, -gap, -half.Y, half.Y);
        Paved(gap, half.X, -half.Y, half.Y);
        Paved(-gap, gap, -half.Y, -end);
        Paved(-gap, gap, end, half.Y);

        // The banks: four faces, with their corners closed.
        var inner = new float3[] { new(-half.X, height, half.Y), new(half.X, height, half.Y), new(half.X, height, -half.Y), new(-half.X, height, -half.Y) };
        var outer = new float3[] { new(-half.X - bank, 0, half.Y + bank), new(half.X + bank, 0, half.Y + bank), new(half.X + bank, 0, -half.Y - bank), new(-half.X - bank, 0, -half.Y - bank) };

        for (var i = 0; i < 4; i++) {

            var next = (i + 1) % 4;

            Face(outer[i], outer[next], inner[next], inner[i], slope);

        }

        // Walls and bed, mirrored about the middle of the trench.
        for (var side = -1; side <= 1; side += 2) {

            for (var i = 1; i < bed.Length; i++) {

                var (a, b) = (bed[i - 1], bed[i]);
                var (near, far) = side > 0 ? (a, b) : (b, a);

                Face(new float3(-gap, near.Y, side * near.X), new float3(-gap, far.Y, side * far.X), new float3(gap, far.Y, side * far.X), new float3(gap, near.Y, side * near.X), burnt);
                Face(new float3(-gap, far.Y, side * far.X), new float3(-gap, near.Y, side * near.X), new float3(-gap, height, side * near.X), new float3(-gap, height, side * far.X), burnt);
                Face(new float3(gap, near.Y, side * near.X), new float3(gap, far.Y, side * far.X), new float3(gap, height, side * far.X), new float3(gap, height, side * near.X), burnt);

            }

            mesh.Box(new float3(side > 0 ? gap : -gap - Kerb, height, -end), new float3(side > 0 ? gap + Kerb : -gap, height + Kerb, end), wall, uvMetres: tile);

            // Railings along the trench, open where the mount stands.
            foreach (var way in (ReadOnlySpan<int>)[-1, 1]) {

                var x = side * (gap + Kerb * 0.5f);
                var from = (float)recipe.Reach;
                var posts = (int)((end - from) / 2.5f);

                for (var p = 0; p <= posts; p++) {

                    var z = way * float.Lerp(from, end, (float)p / posts);

                    mesh.Strut(new float3(x, height + Kerb, z), new float3(x, height + Kerb + 1.1f, z), 0.06f, steel);

                }

                foreach (var y in (ReadOnlySpan<float>)[0.6f, 1.1f]) {

                    mesh.Strut(new float3(x, height + Kerb + y, way * from), new float3(x, height + Kerb + y, way * end), 0.05f, steel);

                }

            }

        }

        Furnish(mesh, half, height, gap, top, road, steel, paint);

        return mesh.Build(recipe.Output);

        void Paved(float x0, float x1, float z0, float z1) => Face(new float3(x0, height, z1), new float3(x1, height, z1), new float3(x1, height, z0), new float3(x0, height, z0), top);

        // Anticlockwise as seen from outside, its texture laid flat on it at its own size.
        void Face(float3 a, float3 b, float3 c, float3 d, int material) {

            var normal = float3.Normalize(float3.Cross(c - a, d - b));
            var right = float3.Normalize(MathF.Abs(normal.Y) > 0.99f ? float3.UnitX : float3.Cross(float3.UnitY, normal));
            var up = float3.Cross(normal, right);

            Span<uint> corners = stackalloc uint[4];
            Span<float3> points = [a, b, c, d];

            for (var i = 0; i < 4; i++) {

                corners[i] = mesh.Vertex(new MeshVertex(points[i], normal, new float2(float3.Dot(points[i], right), -float3.Dot(points[i], up)) / tile));

            }

            mesh.Triangle(corners[0], corners[1], corners[2], material);
            mesh.Triangle(corners[0], corners[2], corners[3], material);

        }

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
