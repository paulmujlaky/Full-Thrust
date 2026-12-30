using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// The hall that rockets are put together in, as a floor with its roof and walls that stand on their own, so that the game can leave out the one it looks through. Origin in the middle of the floor.
public static class Hall {

    private const float ColumnStep = 17;
    private const float DeckStep = 22;
    private const float DeckDepth = 5;
    private const float Base = 4;

    // `length` is the height and `diameter` the width.
    public static ModelData Floor(Recipe recipe, string modelsRoot) {

        var mesh = new MeshBuilder();
        var half = (float)recipe.Diameter / 2;
        var height = (float)recipe.Length;

        var floor = Set(mesh, recipe, modelsRoot, "floor", new float3(0.30f, 0.30f, 0.295f), 0.4f);
        var frame = Paint(mesh, "frame", new float3(0.46f, 0.47f, 0.48f));
        var yellow = Paint(mesh, "line", new float3(0.78f, 0.50f, 0.05f));
        var steel = mesh.AddMaterial(new MaterialData { Name = "turntable", BaseColor = new float4(0.30f, 0.30f, 0.31f, 1), Metallic = 0.8f, Roughness = 0.5f });
        var roof = Paint(mesh, "roof", new float3(0.30f, 0.31f, 0.32f));
        var lamp = Lamp(mesh);

        Panel(mesh, new float3(0, 0, 0), new float3(half, 0, 0), new float3(0, 0, -half), floor, 5);
        Panel(mesh, new float3(0, height, 0), new float3(half, 0, 0), new float3(0, 0, half), roof, 5);

        // The round table in the middle, and lines about it.
        var round = LatheOptions.Default;

        round.Segments = 128;
        round.SmoothAngleDeg = 10;

        mesh.Lathe([new(8, 0), new(7.9f, 0.12f), new(0, 0.12f)], steel, round);
        Ring(9.2f, 9.5f);
        Ring(17.0f, 17.2f);

        foreach (var side in (ReadOnlySpan<float>)[-1, 1]) {

            mesh.Box(new float3(side * 4.4f - 0.1f, 0, 17.2f), new float3(side * 4.4f + 0.1f, 0.012f, half), yellow);
            mesh.Box(new float3(side * 0.8f - 0.06f, 0, 17.2f), new float3(side * 0.8f + 0.06f, 0.02f, half), steel);

        }

        for (var z = -half + ColumnStep / 2; z < half; z += ColumnStep) {

            Truss(z);

        }

        for (var x = -half + ColumnStep; x < half - 1; x += ColumnStep) {

            for (var z = -half + ColumnStep; z < half - 1; z += ColumnStep) {

                mesh.Box(new float3(x - 1.2f, height - 6.4f, z - 1.2f), new float3(x + 1.2f, height - 6.1f, z + 1.2f), lamp);

            }

        }

        return mesh.Build(recipe.Output);

        void Ring(float inner, float outer) => mesh.Lathe([new(outer, 0.012f), new(inner, 0.012f)], yellow, round);

        void Truss(float z) {

            const float depth = 4;

            var top = height - 0.6f;

            mesh.Strut(new float3(-half, top, z), new float3(half, top, z), 0.6f, frame);
            mesh.Strut(new float3(-half, top - depth, z), new float3(half, top - depth, z), 0.6f, frame);

            for (var x = -half; x < half - 1; x += depth * 2) {

                mesh.Strut(new float3(x, top - depth, z), new float3(x + depth, top, z), 0.3f, frame);
                mesh.Strut(new float3(x + depth, top, z), new float3(Math.Min(x + depth * 2, half), top - depth, z), 0.3f, frame);

            }

        }

    }

    // Along x at the hall's -z side, looking at +z; `pattern` door gives it the tall door.
    public static ModelData Wall(Recipe recipe, string modelsRoot) {

        var mesh = new MeshBuilder();
        var half = (float)recipe.Diameter / 2;
        var height = (float)recipe.Length;
        var door = recipe.Pattern == "door";

        var cladding = Set(mesh, recipe, modelsRoot, "wall", new float3(0.55f, 0.56f, 0.57f), 0.7f);
        var concrete = Set(mesh, recipe, modelsRoot, "floor", new float3(0.24f, 0.24f, 0.24f), 0.5f);
        var frame = Paint(mesh, "frame", new float3(0.42f, 0.43f, 0.45f));
        var deck = Paint(mesh, "deck", new float3(0.26f, 0.27f, 0.28f));
        var rail = Paint(mesh, "rail", new float3(0.74f, 0.47f, 0.05f));
        var leaf = Set(mesh, recipe, modelsRoot, "door", new float3(0.40f, 0.42f, 0.44f), 0.8f);
        var lamp = Lamp(mesh);

        const float opening = ColumnStep;

        var lintel = height - DeckStep;

        Panel(mesh, new float3(0, (Base + height) / 2, -half), new float3(half, 0, 0), new float3(0, (height - Base) / 2, 0), cladding, 3);
        Panel(mesh, new float3(0, Base / 2, -half + 0.15f), new float3(half, 0, 0), new float3(0, Base / 2, 0), concrete, 4);
        Panel(mesh, new float3(0, Base, -half + 0.075f), new float3(half, 0, 0), new float3(0, 0, -0.075f), concrete, 4);

        for (var i = 0; i * ColumnStep <= half; i++) {

            foreach (var x in i == 0 ? [0f] : new[] { -i * ColumnStep, i * ColumnStep }) {

                if (door && i == 0) {

                    continue;

                }

                Column(x);

            }

        }

        for (var y = DeckStep; y < height - DeckStep / 2; y += DeckStep) {

            if (door && y < lintel) {

                Gallery(-half, -opening, y);
                Gallery(opening, half, y);

            } else {

                Gallery(-half, half, y);

            }

        }

        if (door) {

            Door();

        }

        return mesh.Build(recipe.Output);

        void Column(float x) {

            var (back, front) = (-half + 0.1f, -half + 1.5f);

            mesh.Box(new float3(x - 0.55f, 0, front - 0.12f), new float3(x + 0.55f, height, front), frame);
            mesh.Box(new float3(x - 0.08f, 0, back), new float3(x + 0.08f, height, front - 0.12f), frame);

        }

        // A walkway along the wall, with light under it.
        void Gallery(float from, float until, float y) {

            var (back, front) = (-half, -half + DeckDepth);

            mesh.Box(new float3(from, y - 0.35f, back), new float3(until, y, front), deck);
            mesh.Box(new float3(from, y, front - 0.06f), new float3(until, y + 0.15f, front), rail);

            foreach (var up in (ReadOnlySpan<float>)[0.6f, 1.15f]) {

                mesh.Box(new float3(from, y + up - 0.03f, front - 0.06f), new float3(until, y + up + 0.03f, front), rail);

            }

            for (var x = from; x <= until + 0.01f; x += ColumnStep / 8) {

                mesh.Box(new float3(x - 0.03f, y, front - 0.06f), new float3(x + 0.03f, y + 1.15f, front), rail);

            }

            for (var x = from + ColumnStep / 2; x < until; x += ColumnStep) {

                mesh.Box(new float3(x - 2.2f, y - 0.5f, front - 1.6f), new float3(x + 2.2f, y - 0.36f, front - 1.1f), lamp);
                mesh.Strut(new float3(x - ColumnStep / 2, y - 6, back + 1.4f), new float3(x - ColumnStep / 2, y - 0.4f, front - 0.3f), 0.3f, frame);

            }

        }

        // Leaves that slide up one behind the other.
        void Door() {

            const int leaves = 7;

            var tall = (lintel - 0.2f) / leaves;

            for (var i = 0; i < leaves; i++) {

                var face = -half + 0.5f + i * 0.12f;

                Panel(mesh, new float3(0, tall * (i + 0.5f), face), new float3(opening, 0, 0), new float3(0, tall / 2, 0), leaf, 3);
                mesh.Box(new float3(-opening, tall * (i + 1) - 0.5f, face - 0.1f), new float3(opening, tall * (i + 1), face + 0.35f), frame);

            }

            foreach (var side in (ReadOnlySpan<float>)[-1, 1]) {

                mesh.Box(new float3(side * opening - 0.7f, 0, -half), new float3(side * opening + 0.7f, lintel, -half + 1.9f), frame);

            }

            mesh.Box(new float3(-opening - 0.7f, lintel, -half), new float3(opening + 0.7f, lintel + 1.4f, -half + 1.9f), frame);

        }

    }

    // A panel with a skin and nothing else, for its material: the game puts it on hulls of its own.
    public static ModelData Skin(Recipe recipe, string modelsRoot) {

        var mesh = new MeshBuilder();
        var folder = Path.Combine(modelsRoot, recipe.Source!);
        var color = recipe.Tint is [var red, var green, var blue] ? new float3((float)red, (float)green, (float)blue) : float3.One;
        var skin = TextureSets.LoadNeutral(mesh, Path.GetFileNameWithoutExtension(recipe.Output), folder, recipe.MaxTextureSize, (float)recipe.Contrast);

        skin.BaseColor = new float4(color / TextureSets.NeutralMean, 1);
        skin.Metallic = 1;
        skin.Roughness = (float)recipe.Roughness;
        skin.NormalScale = (float)recipe.Relief;

        Panel(mesh, float3.Zero, float3.UnitX, float3.UnitY, mesh.AddMaterial(skin), 1);

        return mesh.Build(recipe.Output);

    }

    private static int Set(MeshBuilder mesh, Recipe recipe, string modelsRoot, string slot, float3 color, float contrast) {

        var data = TextureSets.LoadNeutral(mesh, slot, Path.Combine(modelsRoot, recipe.Materials[slot]), recipe.MaxTextureSize, contrast);

        data.BaseColor = new float4(color / TextureSets.NeutralMean, 1);
        data.Metallic = 0;

        return mesh.AddMaterial(data);

    }

    private static int Paint(MeshBuilder mesh, string name, float3 color) => mesh.AddMaterial(new MaterialData { Name = name, BaseColor = new float4(color, 1), Metallic = 0, Roughness = 0.55f });

    private static int Lamp(MeshBuilder mesh) => mesh.AddMaterial(new MaterialData { Name = "lamp", BaseColor = new float4(0.9f, 0.9f, 0.88f, 1), Metallic = 0, Roughness = 0.6f, Emissive = new float3(1, 0.96f, 0.88f) });

    // A rectangle about a middle, with its texture laid at a size in metres.
    private static void Panel(MeshBuilder mesh, float3 middle, float3 right, float3 up, int material, float tile) {

        var normal = float3.Normalize(float3.Cross(right, up));
        var (wide, tall) = (right.Length() / tile, up.Length() / tile);

        uint Corner(float x, float y) => mesh.Vertex(new MeshVertex(middle + right * x + up * y, normal, new float2(x * wide, -y * tall)));

        var (a, b, c, d) = (Corner(-1, -1), Corner(1, -1), Corner(1, 1), Corner(-1, 1));

        mesh.Triangle(a, b, c, material);
        mesh.Triangle(a, c, d, material);

    }

}
