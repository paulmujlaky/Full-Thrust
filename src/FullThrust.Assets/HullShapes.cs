using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Assets;

// Plain hull shapes from their measurements: what joins or stands in for a kit's models.
public static class HullShapes {

    // Walls and lips, in metres.
    private const float Wall = 0.05f;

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

            // Open at the top round the nozzle of the stage above.
            case "interstage":

                mesh.Lathe([new(foot, 0), new(head, length), new(head - Wall, length), new(foot - Wall, 0)], skin, around);
                mesh.Lathe(Dome(foot - Wall, 0, 0.35f), bare, around);

                break;

            // Open at the foot round the engines.
            case "skirt":

                mesh.Lathe([new(foot - Wall, length * 0.35f), new(foot - Wall, 0), new(foot, 0), new(head, length)], skin, around);
                mesh.Lathe([new(0, length * 0.35f), new(foot - Wall, length * 0.35f)], bare, around);

                break;

            case "nose":

                mesh.Lathe(Ogive(foot, length, 28), skin, around);
                mesh.Lathe([new(0, 0), new(foot, 0)], bare, around);

                break;

            case "bell":

                Bell(mesh, foot, head, length);

                break;

            // Half of a fairing, open towards -X.
            case "shell":

                around.StartAngle = -MathF.PI / 2;
                around.EndAngle = MathF.PI / 2;

                var outside = Shell(foot, length);

                mesh.Lathe(outside, skin, around);

                var inside = outside.Select(p => new float2(MathF.Max(p.X - Wall, 0), p.Y)).Reverse().ToArray();

                mesh.Lathe(inside, skin, around);

                break;

            // A barge's hull under its flat top, `Foot` wide and `Head` long.
            case "deck":

                mesh.Box(new float3(-foot, -length, -head), new float3(foot, 0, head), skin, uvMetres: 4);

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

    private static float2[] Shell(float radius, float length) {

        var nose = length * 0.45f;

        return [new(radius * 0.86f, 0), new(radius, radius * 0.35f), .. Ogive(radius, nose, 20).Select(p => new float2(p.X, p.Y + length - nose))];

    }

    // A nozzle hanging from its gimbal at the origin: exit and throat radius, and its length down to the exit.
    private static void Bell(MeshBuilder mesh, float exit, float throat, float length) {

        var metal = mesh.AddMaterial(new MaterialData { Name = "KIT_NOZZLE", BaseColor = new float4(0.2f, 0.19f, 0.18f, 1), Metallic = 0.9f, Roughness = 0.45f, DoubleSided = true });
        var plumbing = mesh.AddMaterial(new MaterialData { Name = "KIT_PLUMBING", BaseColor = new float4(0.45f, 0.44f, 0.42f, 1), Metallic = 0.9f, Roughness = 0.4f });
        var chamber = throat * 1.75f;
        var neck = -length * 0.3f;
        var profile = new List<float2>();
        var options = LatheOptions.Default;

        options.Segments = 48;

        // A parabola leaving the throat steeply and the exit nearly straight.
        for (var i = 0; i <= 16; i++) {

            var t = 1 - (1 - i / 16f) * (1 - i / 16f);

            profile.Add(new float2(float.Lerp(exit, throat, 1 - MathF.Sqrt(1 - t)), float.Lerp(-length, neck, t)));

        }

        profile.AddRange([new(chamber, neck + chamber * 1.2f), new(chamber, -chamber * 0.6f), new(chamber * 0.5f, 0)]);
        mesh.Lathe([.. profile], metal, options);

        // A turbopump beside the chamber and the pipes round it.
        mesh.Cylinder(chamber * 0.7f, neck, -chamber * 0.4f, plumbing, 20, float4x4.CreateTranslation(chamber * 1.9f, 0, 0));
        mesh.Strut(new float3(chamber * 1.9f, neck * 0.9f, 0), new float3(throat, neck, 0), chamber * 0.35f, plumbing);
        mesh.Strut(new float3(chamber * 1.9f, -chamber * 0.6f, 0), new float3(0, -chamber * 0.4f, 0), chamber * 0.35f, plumbing);

    }

}
