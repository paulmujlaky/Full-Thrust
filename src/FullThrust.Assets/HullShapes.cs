using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Assets;

// The plain shapes that join a kit's models, from their measurements.
public static class HullShapes {

    // Metres of hull around that one face covers.
    private const float Facet = 0.18f;

    public static ModelData Build(HullPieceData piece) {

        var mesh = new MeshBuilder();
        var skin = mesh.AddMaterial(Finish(piece.Finish));
        var bare = mesh.AddMaterial(new MaterialData { Name = "KIT_BARE", BaseColor = new float4(0.42f, 0.42f, 0.41f, 1), Metallic = 0.6f, Roughness = 0.55f });
        var foot = (float)piece.Foot / 2;
        var head = (float)(piece.Head > 0 ? piece.Head : piece.Foot) / 2;
        var length = (float)piece.Length;
        var wide = MathF.Max(foot, head);
        var around = LatheOptions.Default;

        around.Segments = Math.Clamp((int)MathF.Ceiling(MathF.Tau * wide / Facet), 48, 160);
        around.URepeat = MathF.Round(MathF.Tau * wide);

        switch (piece.Shape) {

            case "nose":

                mesh.Lathe(Ogive(foot, length, 28), skin, around);
                mesh.Lathe([new(0, 0), new(foot, 0)], bare, around);

                break;

            default:

                mesh.Lathe([new(foot, 0), new(head, length)], skin, around);
                mesh.Lathe([new(0, 0), new(foot, 0)], bare, around);
                mesh.Lathe(Dome(head, length, 0.2f), bare, around);

                break;

        }

        return mesh.Build(piece.Shape!);

    }

    private static MaterialData Finish(string finish) => finish switch {

        "carbon" => new MaterialData { Name = "KIT_CARBON", BaseColor = new float4(0.028f, 0.028f, 0.03f, 1), Metallic = 0, Roughness = 0.42f },
        "steel" => new MaterialData { Name = "KIT_STEEL", BaseColor = new float4(0.62f, 0.61f, 0.59f, 1), Metallic = 1, Roughness = 0.32f },
        _ => new MaterialData { Name = "KIT_PAINT", BaseColor = new float4(0.78f, 0.78f, 0.77f, 1), Metallic = 0, Roughness = 0.42f },

    };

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
