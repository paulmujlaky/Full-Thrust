using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Assets;

// The plain shapes that join a kit's models or stand in for them, from their measurements.
public static class HullShapes {

    // Metres of hull around that one face covers.
    private const float Facet = 0.18f;

    // Metres of hull that a skin's texture covers, and between the welds of a tank's rings.
    private const float Tile = 2.4f;
    private const float RingStep = 1.83f;

    public static CookedModel Build(HullPieceData piece, string modelsRoot) {

        var mesh = new MeshBuilder();
        var cooked = ModelCooker.Load(Path.Combine(modelsRoot, "skins", $"{piece.Finish}.glb"), levels: false);
        var skin = mesh.AddMaterial(cooked.Model.Materials[0]);
        var bare = mesh.AddMaterial(new MaterialData { Name = "KIT_BARE", BaseColor = new float4(0.42f, 0.42f, 0.41f, 1), Metallic = 0.6f, Roughness = 0.55f });

        if (piece.Shape == "thrusters") {

            Pod(mesh, piece, skin, bare);

            return new CookedModel { Model = mesh.Build(piece.Shape), Textures = cooked.Textures, Parts = [], Levels = [], MeshParts = [] };

        }

        var foot = (float)piece.Foot / 2;
        var head = (float)(piece.Head > 0 ? piece.Head : piece.Foot) / 2;
        var length = (float)piece.Length;
        var wide = MathF.Max(foot, head);
        var around = LatheOptions.Default;

        around.Segments = Math.Clamp((int)MathF.Ceiling(MathF.Tau * wide / Facet), 48, 160);
        around.URepeat = MathF.Max(1, MathF.Round(MathF.Tau * wide / Tile));
        around.VMetres = Tile;

        mesh.Lathe([new(0, 0), new(foot, 0)], bare, around);

        switch (piece.Shape) {

            case "nose":

                mesh.Lathe(Ogive(foot, length, 28), skin, around);

                break;

            case "tank":

                mesh.Lathe(Welded(foot, length), skin, around);
                mesh.Lathe(Dome(head, length, 0.2f), bare, around);
                Raceway(mesh, foot, length, skin);

                break;

            case "ring":

                mesh.Lathe(Flanged(foot, length), skin, around);
                mesh.Lathe(Dome(head, length, 0.2f), bare, around);
                Raceway(mesh, foot, length, skin);

                break;

            default:

                mesh.Lathe([new(foot, 0), new(head, length)], skin, around);
                mesh.Lathe(Dome(head, length, 0.2f), bare, around);

                break;

        }

        return new CookedModel { Model = mesh.Build(piece.Shape!), Textures = cooked.Textures, Parts = [], Levels = [], MeshParts = [] };

    }

    // Rings of sheet with a shallow groove at each weld.
    private static float2[] Welded(float radius, float length) {

        const float groove = 0.03f;

        // The rings stay flat right up to it, or their shading would bulge.
        const float edge = 0.045f;

        var rings = Math.Max(1, (int)MathF.Round(length / RingStep));
        var step = length / rings;
        var points = new List<float2> { new(radius, 0) };

        for (var i = 1; i < rings; i++) {

            points.AddRange([new(radius, i * step - edge), new(radius, i * step - groove), new(radius - 0.008f, i * step), new(radius, i * step + groove), new(radius, i * step + edge)]);

        }

        points.Add(new float2(radius, length));

        return [.. points];

    }

    // A band stands out at each end, where it is bolted on.
    private static float2[] Flanged(float radius, float length) {

        var band = MathF.Min(0.14f, length / 5);
        var out_ = radius + 0.025f;

        return [new(out_, 0), new(out_, band - 0.02f), new(out_, band), new(radius, band + 0.02f), new(radius, band + 0.04f), new(radius, length - band - 0.04f), new(radius, length - band - 0.02f), new(out_, length - band), new(out_, length - band + 0.02f), new(out_, length)];

    }

    // The covered cables that run up a stage's side.
    private static void Raceway(MeshBuilder mesh, float radius, float length, int skin) {

        var wide = MathF.Min(0.22f, radius * 0.12f);

        mesh.Box(new float3(-wide, 0, radius - 0.06f), new float3(wide, length, radius + wide * 0.55f), skin, uvMetres: Tile);

    }

    // A blister on the hull with bevelled sides, and a bell on it for each thruster. Origin in its outer face, with +x away from the hull.
    private static void Pod(MeshBuilder mesh, HullPieceData piece, int skin, int bare) {

        const float widens = 2.4f;

        var bell = (float)piece.Ports.Max(p => p.Diameter) * widens;
        var (tall, wide, deep) = (bell * 1.35f, bell * 1.05f, bell * 0.7f);
        var dark = mesh.AddMaterial(new MaterialData { Name = "KIT_NOZZLE", BaseColor = new float4(0.05f, 0.05f, 0.05f, 1), Metallic = 0.5f, Roughness = 0.6f, DoubleSided = true });
        var bells = LatheOptions.Default;

        bells.Segments = 24;

        // From the face down to a wider foot, and on into the hull.
        float3[] Ring(float x, float grow) => [new(x, -tall * grow, wide * grow), new(x, -tall * grow, -wide * grow), new(x, tall * grow, -wide * grow), new(x, tall * grow, wide * grow)];

        var rings = new[] { Ring(0, 1), Ring(-deep, 1.35f), Ring(-deep * 4, 1.35f) };

        mesh.Quad(rings[0][0], rings[0][1], rings[0][2], rings[0][3], skin, 0, 1);

        for (var i = 1; i < rings.Length; i++) {

            for (var side = 0; side < 4; side++) {

                var next = (side + 1) % 4;

                mesh.Quad(rings[i][side], rings[i][next], rings[i - 1][next], rings[i - 1][side], skin, 0, 1);

            }

        }

        foreach (var port in piece.Ports) {

            var way = float3.Normalize(new float3((float)port.Direction[0], (float)port.Direction[1], (float)port.Direction[2]));
            var throat = (float)port.Diameter * 0.6f;
            var exit = (float)port.Diameter * widens / 2;
            var length = exit * 2.2f;

            // Those that do not look outwards stand on the bevel.
            var from = way.X > 0.7f ? float3.Zero : new float3(-deep * 0.35f, way.Y * tall, way.Z * wide);
            var place = float4x4.CreateFromQuaternion(floatQuat.Normalize(MeshBuilder.FromTo(float3.UnitY, way))) * float4x4.CreateTranslation(from);

            mesh.Lathe([new(throat, -length * 0.2f), new(throat, 0), new(float.Lerp(throat, exit, 0.65f), length * 0.45f), new(exit, length)], bare, bells, place);
            mesh.Lathe([new(exit, length), new(float.Lerp(throat, exit, 0.62f), length * 0.45f), new(throat * 0.7f, 0), new(0, 0)], dark, bells, place);

        }

    }

    // A tank's end bulging up from a height, from the rim inwards.
    private static float2[] Dome(float radius, float height, float share) => [.. Enumerable.Range(0, 9).Select(i => {

        var (sin, cos) = MathF.SinCos(i / 8f * MathF.PI / 2);

        return new float2(radius * cos, height + radius * share * sin);

    })];

    // A tangent ogive ending in a ball.
    private static float2[] Ogive(float radius, float length, int steps) {

        var arc = (radius * radius + length * length) / (2 * radius);
        var tip = radius * 0.16f;
        var end = MathF.Sqrt(arc * arc - (arc - radius + tip) * (arc - radius + tip));
        var lean = MathF.Asin(end / arc);
        var ball = tip / MathF.Cos(lean);
        var points = new List<float2>();

        for (var i = 0; i <= steps; i++) {

            var y = end * i / steps;

            points.Add(new float2(MathF.Sqrt(arc * arc - y * y) - (arc - radius), y));

        }

        for (var i = 1; i <= 6; i++) {

            var (sin, cos) = MathF.SinCos(float.Lerp(lean, MathF.PI / 2, i / 6f));

            points.Add(new float2(ball * cos, end + ball * (sin - MathF.Sin(lean))));

        }

        // The ball stops short of the point the ogive ran to.
        var reach = length / points[^1].Y;

        return [.. points.Select(p => new float2(p.X, p.Y * reach))];

    }

}
