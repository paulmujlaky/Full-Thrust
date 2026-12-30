using Brutal.Numerics;
using Brutal.StbApi;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// A patch of what lies on a forest's floor: scanned leaves curled as they dried, twigs, cones, sprigs blown down, or a cushion of moss.
public static class Litter {

    // One picture in an atlas: its corners in uv, and metres along and across it on the ground.
    private readonly record struct Cut(float2 Min, float2 Max, float Length, float Width);

    private sealed record Sheet(string Name, string Folder, Cut[] Cuts, float3 Tint);

    private static readonly Sheet Oak = new("oak", "LeafSet030", Grid(4, 4, 0.135f, 0.135f), new float3(0.62f, 0.55f, 0.5f));
    private static readonly Sheet Maple = new("maple", "LeafSet028", Grid(4, 4, 0.18f, 0.09f), new float3(0.36f, 0.3f, 0.26f));

    private static readonly Sheet Sprigs = new("sprigs", "LeafSet019", [

        new(new float2(0.35f, 0.06f), new float2(0.8f, 0.28f), 0.12f, 0.059f),
        new(new float2(0.14f, 0.31f), new float2(1, 0.61f), 0.2f, 0.07f),
        new(new float2(0.1f, 0.64f), new float2(1, 0.98f), 0.21f, 0.08f),

    ], new float3(0.5f, 0.55f, 0.4f));

    public static ModelData Build(Recipe recipe, string modelsRoot) {

        var mesh = new MeshBuilder();
        var random = new Random(recipe.Seed);
        var radius = (float)recipe.Diameter / 2;
        var near = recipe.Lod == 0;

        // Fewer, larger pieces stand for the same cover farther off.
        var (share, grown) = near ? (1f, 1f) : (0.32f, 1.6f);

        int Count(int count) => Math.Max((int)(count * share), 1);

        switch (recipe.Pattern) {

            case "broadleaf": {

                Strew(mesh, random, Material(mesh, Oak, recipe, modelsRoot), Oak.Cuts, Count(88), radius, grown, near, 1);
                Strew(mesh, random, Material(mesh, Maple, recipe, modelsRoot), Maple.Cuts, Count(22), radius, grown, near, 1);
                Twigs(mesh, random, near ? 7 : 3, radius, 0.16f, grown);

                break;

            }

            case "needle": {

                Strew(mesh, random, Material(mesh, Sprigs, recipe, modelsRoot), Sprigs.Cuts, Count(9), radius, grown, near, 0.5f);
                Strew(mesh, random, Material(mesh, Oak, recipe, modelsRoot), Oak.Cuts, Count(9), radius, grown, near, 0.9f);
                Twigs(mesh, random, near ? 16 : 6, radius, 0.2f, grown);

                if (near) {

                    Cones(mesh, random, 4, radius);

                }

                break;

            }

            case "moss": {

                Cushion(mesh, random, recipe, modelsRoot, radius, near);

                break;

            }

            default:

                throw new InvalidDataException($"{recipe.Output}: unknown litter '{recipe.Pattern}'.");

        }

        var model = mesh.Build(recipe.Output);

        model.ComputeBounds();

        return model;

    }

    // Leaves pressed in rows and columns.
    private static Cut[] Grid(int columns, int rows, float length, float width) {

        var cuts = new Cut[columns * rows];

        for (var i = 0; i < cuts.Length; i++) {

            var min = new float2(i % columns / (float)columns, i / columns / (float)rows);

            cuts[i] = new Cut(min, min + new float2(1f / columns, 1f / rows), length, width);

        }

        return cuts;

    }

    private static int Material(MeshBuilder mesh, Sheet sheet, Recipe recipe, string modelsRoot) {

        var folder = Path.Combine(modelsRoot, recipe.Source!, sheet.Folder);
        var color = Image(folder, sheet.Folder, "Color", true);
        var textures = SourceModel.Shrink([Coverage.Merge(color, Map(folder, sheet.Folder, "Opacity")), Image(folder, sheet.Folder, "NormalGL", false)], recipe.MaxTextureSize);

        return mesh.AddMaterial(new MaterialData {

            Name = "litter_" + sheet.Name,

            BaseColor = new float4(sheet.Tint, 1),
            BaseColorTexture = mesh.AddTexture(textures[0]),
            NormalTexture = mesh.AddTexture(textures[1]),

            Metallic = 0,
            Roughness = 0.85f,

            AlphaMode = AlphaMode.Mask,
            AlphaCutoff = 0.5f,
            DoubleSided = true,

        });

    }

    private static string Map(string folder, string id, string map) => Path.Combine(folder, $"{id}_2K-JPG_{map}.jpg");

    private static TextureData Image(string folder, string id, string map, bool srgb) {

        var path = Map(folder, id, map);

        using var image = Stb.Load(path, 4);

        return new TextureData { Name = Path.GetFileNameWithoutExtension(path), Width = image.Width, Height = image.Height, Pixels = image.AsSpan().ToArray(), Srgb = srgb };

    }

    private static float2 Within(Random random, float radius) {

        // Thinner towards the rim, so patches run into each other.
        var r = radius * MathF.Pow(random.NextSingle(), 0.62f);
        var (s, c) = MathF.SinCos(MathF.Tau * random.NextSingle());

        return new float2(r * c, r * s);

    }

    private static void Strew(MeshBuilder mesh, Random random, int material, Cut[] cuts, int count, float radius, float grown, bool near, float curl) {

        for (var k = 0; k < count; k++) {

            var cut = cuts[random.Next(cuts.Length)];
            var size = cut.Max - cut.Min;
            var scale = grown * (0.7f + 0.55f * random.NextSingle());
            var (length, width) = (cut.Length * scale, cut.Width * scale);
            var at = Within(random, radius);
            var turn = MathF.Tau * random.NextSingle();
            var (s, c) = MathF.SinCos(turn);
            var ahead = new float3(c, 0, s);
            var aside = new float3(-s, 0, c);

            // Most lie nearly flat on the ones below; a few stand on edge.
            var tip = (random.NextSingle() < 0.14f ? 0.75f : 0.24f) * (2 * random.NextSingle() - 1);
            var roll = 0.35f * (2 * random.NextSingle() - 1);
            var bend = curl * (0.05f + 0.22f * random.NextSingle()) * length;
            var fold = curl * (0.02f + 0.16f * random.NextSingle()) * width;
            var flip = random.NextSingle() < 0.4f ? -1f : 1f;
            var lift = 0.004f + 0.022f * random.NextSingle();
            var steps = near ? 2 : 1;
            var first = 0u;

            float Height(float u, float v) => u * length * tip + v * width * roll + flip * (bend * (4 * u * u - 0.35f) + fold * (2 * MathF.Abs(v) - 0.5f));

            var lowest = 0f;

            for (var j = 0; j <= steps; j++) {

                for (var i = 0; i <= steps; i++) {

                    lowest = MathF.Min(lowest, Height(i / (float)steps - 0.5f, j / (float)steps - 0.5f));

                }

            }

            for (var j = 0; j <= steps; j++) {

                for (var i = 0; i <= steps; i++) {

                    var u = i / (float)steps - 0.5f;
                    var v = j / (float)steps - 0.5f;
                    var position = new float3(at.X, lift - 0.7f * lowest + Height(u, v), at.Y) + ahead * (u * length) + aside * (v * width);

                    // Slopes of Height along and across the leaf.
                    var along = tip + flip * bend * 8 * u / length;
                    var across = roll + flip * fold * 2 * MathF.Sign(v) / width;
                    var normal = float3.Normalize(float3.UnitY - ahead * along - aside * across);
                    var uv = new float2(cut.Min.X + size.X * (u + 0.5f), cut.Min.Y + size.Y * (v + 0.5f));
                    var tangent = float3.Normalize(ahead + float3.UnitY * along);
                    var id = mesh.Vertex(new MeshVertex(position, normal, uv) { Tangent = new float4(tangent, -1) });

                    first = i == 0 && j == 0 ? id : first;

                }

            }

            var row = (uint)steps + 1;

            for (var j = 0u; j < steps; j++) {

                for (var i = 0u; i < steps; i++) {

                    var a = first + j * row + i;

                    mesh.Triangle(a, a + row, a + 1, material);
                    mesh.Triangle(a + 1, a + row, a + row + 1, material);

                }

            }

        }

    }

    private static int Wood(MeshBuilder mesh, string name, float3 color) => mesh.AddMaterial(new MaterialData { Name = name, BaseColor = new float4(color, 1), Metallic = 0, Roughness = 0.9f });

    // Three-sided and bent once or twice; thicker than life by a little, or they are lost.
    private static void Twigs(MeshBuilder mesh, Random random, int count, float radius, float length, float grown) {

        var material = Wood(mesh, "twig", new float3(0.085f, 0.062f, 0.045f));

        for (var k = 0; k < count; k++) {

            var at = Within(random, radius);
            var turn = MathF.Tau * random.NextSingle();
            var reach = length * grown * (0.5f + 1.3f * random.NextSingle());
            var thick = 0.0028f * grown * (0.7f + 1.1f * random.NextSingle());
            var from = new float3(at.X, 0.012f + 0.02f * random.NextSingle(), at.Y);
            var ring = Ring(from, turn, thick);

            for (var part = 0; part < 3; part++) {

                turn += 0.9f * (random.NextSingle() - 0.5f);
                thick *= 0.72f;

                var (s, c) = MathF.SinCos(turn);

                from += new float3(c * reach / 3, 0.018f * (random.NextSingle() - 0.45f), s * reach / 3);

                var next = Ring(from, turn, thick);

                for (var i = 0u; i < 3; i++) {

                    var j = (i + 1) % 3;

                    mesh.Triangle(ring + i, ring + j, next + i, material);
                    mesh.Triangle(next + i, ring + j, next + j, material);

                }

                ring = next;

            }

        }

        uint Ring(float3 center, float turn, float thick) {

            var aside = new float3(-MathF.Sin(turn), 0, MathF.Cos(turn));
            var first = 0u;

            for (var i = 0; i < 3; i++) {

                var (s, c) = MathF.SinCos(MathF.Tau * i / 3 + MathF.PI / 2);
                var way = aside * c + float3.UnitY * s;
                var id = mesh.Vertex(new MeshVertex(center + way * thick, way, float2.Zero));

                first = i == 0 ? id : first;

            }

            return first;

        }

    }

    // Spruce cones: scales wound in a spiral, as a ridged spindle lying on its side.
    private static void Cones(MeshBuilder mesh, Random random, int count, float radius) {

        const int Rings = 9;
        const int Sides = 7;

        var material = Wood(mesh, "cone", new float3(0.13f, 0.075f, 0.042f));

        for (var k = 0; k < count; k++) {

            var at = Within(random, radius);
            var (s, c) = MathF.SinCos(MathF.Tau * random.NextSingle());
            var ahead = new float3(c, 0, s);
            var aside = new float3(-s, 0, c);
            var length = 0.075f + 0.05f * random.NextSingle();
            var wide = 0.2f * length;
            var first = 0u;

            for (var i = 0; i <= Rings; i++) {

                var t = i / (float)Rings;
                var thick = wide * MathF.Pow(MathF.Sin(MathF.PI * (0.06f + 0.9f * t)), 0.7f) * (i % 2 == 0 ? 0.74f : 1.08f);

                for (var j = 0; j < Sides; j++) {

                    var (sin, cos) = MathF.SinCos(MathF.Tau * (j + 0.5f * (i % 2)) / Sides);
                    var way = aside * cos + float3.UnitY * sin;
                    var id = mesh.Vertex(new MeshVertex(new float3(at.X, 0.8f * wide + 0.01f, at.Y) + ahead * ((t - 0.5f) * length) + way * thick, float3.Normalize(way + ahead * (i % 2 == 0 ? -0.7f : 0.5f)), float2.Zero));

                    first = i == 0 && j == 0 ? id : first;

                }

            }

            for (var i = 0u; i < Rings; i++) {

                for (var j = 0u; j < Sides; j++) {

                    var a = first + i * Sides + j;
                    var b = first + i * Sides + (j + 1) % Sides;

                    mesh.Triangle(a, b, a + Sides, material);
                    mesh.Triangle(a + Sides, b, b + Sides, material);

                }

            }

        }

    }

    // A low dome under the ground's own moss, furred with scanned shoots.
    private static void Cushion(MeshBuilder mesh, Random random, Recipe recipe, string modelsRoot, float radius, bool near) {

        const int Sides = 18;

        var rings = near ? 6 : 3;
        var height = (float)recipe.Length;
        var ground = TextureSets.Load(mesh, "moss_ground", Path.Combine(modelsRoot, recipe.Materials["ground"]), recipe.MaxTextureSize);

        ground.Metallic = 0;
        ground.BaseColor = new float4(0.24f, 0.36f, 0.16f, 1);
        ground.OcclusionTexture = -1;

        var material = mesh.AddMaterial(ground);
        var lumps = new float[Sides];

        for (var j = 0; j < Sides; j++) {

            lumps[j] = 0.78f + 0.22f * random.NextSingle();

        }

        // Metres the ground's own picture spans.
        float2 Uv(float x, float z) => new float2(x, z) / (float)recipe.TileMetres;

        float3 Dome(float r, float turn) {

            var j = turn / MathF.Tau * Sides % Sides;
            var reach = float.Lerp(lumps[(int)j], lumps[((int)j + 1) % Sides], j - (int)j);
            var (s, c) = MathF.SinCos(turn);
            var bumps = 1 + 0.25f * MathF.Sin(9 * r * c + recipe.Seed) * MathF.Sin(8 * r * s + 1.7f * recipe.Seed);

            return new float3(r * radius * reach * c, height * (MathF.Pow(1 - r * r, 0.8f) * bumps - 0.08f), r * radius * reach * s);

        }

        float3 Up(float r, float turn) {

            var a = Dome(MathF.Min(r + 0.03f, 1), turn) - Dome(MathF.Max(r - 0.03f, 0), turn);
            var b = Dome(MathF.Max(r, 0.05f), turn + 0.05f) - Dome(MathF.Max(r, 0.05f), turn + MathF.Tau - 0.05f);
            var n = float3.NormalizeOrZero(float3.Cross(b, a));

            return n == float3.Zero ? float3.UnitY : n.Y < 0 ? -n : n;

        }

        var top = Dome(0, 0);
        var peak = mesh.Vertex(new MeshVertex(top, float3.UnitY, Uv(0, 0)));
        var first = peak + 1;

        for (var i = 1; i <= rings; i++) {

            for (var j = 0; j < Sides; j++) {

                var turn = MathF.Tau * j / Sides;
                var p = Dome(i / (float)rings, turn);

                mesh.Vertex(new MeshVertex(p, Up(i / (float)rings, turn), Uv(p.X, p.Z)));

            }

        }

        for (var j = 0u; j < Sides; j++) {

            var k = (j + 1) % Sides;

            mesh.Triangle(peak, first + k, first + j, material);

            for (var i = 0u; i + 1 < rings; i++) {

                var a = first + i * Sides;

                mesh.Triangle(a + j, a + k, a + Sides + j, material);
                mesh.Triangle(a + Sides + j, a + k, a + Sides + k, material);

            }

        }

        if (!near) {

            return;

        }

        var shoots = Path.Combine(modelsRoot, recipe.Source!);
        var color = Shoot(shoots, "diff", true);

        var fur = mesh.AddMaterial(new MaterialData {

            Name = "moss_shoots",

            BaseColor = new float4(0.5f, 0.64f, 0.38f, 1),
            BaseColorTexture = mesh.AddTexture(SourceModel.Shrink([Coverage.Merge(color, Path.Combine(shoots, "moss_01_alpha_1k.png"))], 512)[0]),

            Metallic = 0,
            Roughness = 0.9f,

            AlphaMode = AlphaMode.Mask,
            AlphaCutoff = 0.4f,
            DoubleSided = true,

        });

        // The four leafy shoots along the foot of the atlas.
        ReadOnlySpan<Cut> cuts = [new(new float2(0.05f, 0.63f), new float2(0.21f, 0.86f), 0.04f, 0.028f), new(new float2(0.25f, 0.63f), new float2(0.43f, 0.9f), 0.045f, 0.03f), new(new float2(0.48f, 0.61f), new float2(0.62f, 0.9f), 0.045f, 0.022f), new(new float2(0.72f, 0.63f), new float2(0.88f, 0.9f), 0.045f, 0.027f)];

        for (var k = 0; k < 230; k++) {

            var cut = cuts[random.Next(cuts.Length)];
            var r = MathF.Sqrt(random.NextSingle()) * 0.97f;
            var turn = MathF.Tau * random.NextSingle();
            var foot = Dome(r, turn);
            var up = Up(r, turn);
            var (s, c) = MathF.SinCos(MathF.Tau * random.NextSingle());
            var aside = new float3(c, 0, s);
            var size = 0.8f + 0.7f * random.NextSingle();
            var (tall, half) = (cut.Length * size, 0.5f * cut.Width * size);
            var way = float3.Normalize(up + 0.5f * new float3(random.NextSingle() - 0.5f, 0, random.NextSingle() - 0.5f));
            var low = foot - way * (0.3f * tall);
            var high = low + way * tall;

            // Lit with the cushion, not as a card.
            var a = mesh.Vertex(new MeshVertex(low - aside * half, up, new float2(cut.Min.X, cut.Max.Y)));

            mesh.Vertex(new MeshVertex(low + aside * half, up, new float2(cut.Max.X, cut.Max.Y)));
            mesh.Vertex(new MeshVertex(high + aside * half, up, new float2(cut.Max.X, cut.Min.Y)));
            mesh.Vertex(new MeshVertex(high - aside * half, up, new float2(cut.Min.X, cut.Min.Y)));

            mesh.Triangle(a, a + 1, a + 2, fur);
            mesh.Triangle(a, a + 2, a + 3, fur);

        }

    }

    private static TextureData Shoot(string folder, string map, bool srgb) {

        var path = Path.Combine(folder, $"moss_01_{map}_1k.jpg");

        using var image = Stb.Load(path, 4);

        return new TextureData { Name = Path.GetFileNameWithoutExtension(path), Width = image.Width, Height = image.Height, Pixels = image.AsSpan().ToArray(), Srgb = srgb };

    }

}
