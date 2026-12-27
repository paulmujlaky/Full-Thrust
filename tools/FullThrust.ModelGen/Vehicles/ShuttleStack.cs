using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.ModelGen.Ksp;

namespace FullThrust.ModelGen.Vehicles;

// What the orbiter rides on: the external tank from Benjee10's reDIRECT and the boosters from the Artemis kit's five segments with one taken out, both drawn to NASA's stations.
public sealed class ShuttleStack(string external, PartWriter parts, int scale) {

    private const string Folder = "kits/shuttle";

    // Brings the tank to 8.4 m across, and the booster's case to 3.71 m.
    private const float TankWide = 1.68f;
    private const float BoosterWide = 1.649f;

    // One segment of the motor, and the joint over the one that is left out, in the kit's own frame.
    private const float Segment = 4.71f;
    private const float Joint = 3.44f;

    private const float NoseCap = 1.031f;

    private readonly string _tank = Path.Combine(external, "redirect", "reDIRECT_0.10.1", "GameData", "reDIRECT", "Phase1", "Parts");
    private readonly string _booster = Path.Combine(external, "artemis", "Benjee10_Orion_v1.4.0", "GameData", "Benjee10_Orion", "Booster", "Parts");

    // Heights in the kit's frame against the booster's own: nozzle's end, skirt's foot and head, the joints, the forward skirt and the nose cap's tip.
    private static readonly (float From, float To)[] Stations = [
        (-13.77f, 0), (-12.77f, 1.56f), (-11.3f, 3.87f), (-6, 12.65f), (-1.27f, 20.78f), (3.44f, 28.91f), (8.23f, 37.05f), (10.33f, 39.76f), (12.382f, 43.25f), (13.41f, 45.46f),
    ];

    public void Build() {

        Tank();
        Booster("booster", "Tan", "White");
        Booster("booster-white", "White", "Tan");

    }

    private MuScene Tank(string name) => new(Path.Combine(_tank, "5m_Tanks", $"{name}.mu"));

    private MuScene Booster(string name) => new(Path.Combine(_booster, $"{name}.mu"));

    private void Tank() {

        const float Along = 1.7015f;

        var tank = Tank("DIRECT_STS_tank");
        var joints = Tank("STS_decoupler");

        // The craft file hangs the tank turned half round, and its joints straight.
        var frame = ShuttleParts.Frame(new Vector3(TankWide, Along, TankWide), new Vector3(0, 11.185f * Along - 0.41f, 0));
        var turned = Matrix4x4.CreateRotationY(MathF.PI) * frame;
        var hung = Matrix4x4.CreateTranslation(0, 9.33556f - 18.118f, -0.13012f - 2.24188f) * frame;

        ModelData Whole(string name) {

            ModelData Piece(MuScene scene, Matrix4x4 place, int texture) {

                var builder = new MuModelBuilder(texture / scale);

                builder.Add(scene, scene.File.Root, place);

                return builder.Build(name);

            }

            var model = ShuttleParts.Join(name, Piece(tank, turned, 4096), Piece(joints, hung, 1024));

            // Lengthens the joints to the belly's fittings.
            for (var i = 0; i < model.Vertices.Length; i++) {

                ref var v = ref model.Vertices[i];

                if (v.Position.X < -4.35f) {

                    v.Position.X = -4.35f + (v.Position.X + 4.35f) * 1.7f;

                }

            }

            return model;

        }

        foreach (var (name, white) in new[] { ("tank", false), ("tank-white", true) }) {

            var model = Whole(name);

            foreach (var texture in model.Textures.Where(t => t.Srgb)) {

                Foam(texture, white);

            }

            parts.Save($"{Folder}/{name}", ShuttleParts.Slim(model));

        }

    }

    // Covers the kit's lettered crossbeam in foam like the rest, takes the foam's glare down, and paints all of it over as on the first two tanks.
    private static void Foam(TextureData texture, bool white) {

        var pixels = texture.Pixels;
        var beam = texture.Name.StartsWith("jupiter", StringComparison.Ordinal);

        for (var i = 0; i < pixels.Length; i += 4) {

            var (u, v) = ((i / 4 % texture.Width + 0.5f) / texture.Width, (i / 4 / texture.Width + 0.5f) / texture.Height);
            var (r, g, b) = ((float)pixels[i], (float)pixels[i + 1], (float)pixels[i + 2]);

            if (beam && u is > 0.488f and < 0.715f && v is > 0.664f and < 0.768f && r < b + 28) {

                var shade = MathF.Min(r, 106) / 106;

                (r, g, b) = (138 * shade, 80 * shade, 28 * shade);

            }

            if (r < b + 28) {

                continue;

            }

            var bright = r * 0.5f + g * 0.4f + b * 0.1f;

            if (white) {

                bright = MathF.Min(0.55f + 0.45f * bright / 118, 1.08f);
                (r, g, b) = (222 * bright, 219 * bright, 210 * bright);

            } else {

                (r, g, b) = (float.Lerp(r, bright, 0.12f) * 1.06f, float.Lerp(g, bright, 0.12f) * 1.06f, float.Lerp(b, bright, 0.2f) * 1.06f);

            }

            (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)MathF.Min(r, 255), (byte)MathF.Min(g, 255), (byte)MathF.Min(b, 255));

        }

    }

    private void Booster(string name, string paint, string other) {

        var body = Booster("PC_5Seg_RSRM");
        var nose = Booster("PC_Nose");
        var skirt = Booster("PC_RSRM_Avionics");
        var ring = Booster("PC_RSRM_RadialDecoupler");
        var nozzle = body.Find("Gimbal");

        // As the Artemis kit's craft file sets them, the tank to -x.
        var side = Matrix4x4.CreateScale(BoosterWide, 1, BoosterWide) * MuModelBuilder.MirrorZ;
        var inward = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(0, -0.70711f, 0, 0.70711f)));
        var forward = Matrix4x4.CreateFromQuaternion(new Quaternion(0, 0.92388f, 0, -0.38268f));

        bool Skip(MuObject n) => n.Name is "BlackBody" or "SLSBody" or "Rings" or "Left" || n.Name.EndsWith(other, StringComparison.Ordinal) || n.Name.EndsWith($"{other}Body", StringComparison.Ordinal);

        ModelData Make(string part, Action<MuModelBuilder> add, int texture = 2048) {

            var builder = new MuModelBuilder(texture / scale);

            add(builder);

            return builder.Build(part);

        }

        // The case is white under either paint.
        var motor = Make(name, b => b.Add(body, body.File.Root, inward * side, n => n == nozzle || n.Name is "BlackBody" or "SLSBody" or "Rings"));

        ShuttleParts.Keep(motor, (a, b, c, _) => (a.Y + b.Y + c.Y) / 3 is < Joint - Segment - 0.12f or > Joint - 0.12f);

        for (var i = 0; i < motor.Vertices.Length; i++) {

            ref var v = ref motor.Vertices[i];

            if (v.Position.Y > Joint - 0.2f) {

                v.Position.Y -= Segment;

            }

        }

        var head = Make("forward-skirt", b => b.Add(skirt, skirt.File.Root, inward * Matrix4x4.CreateTranslation(0, 28.7322f - 14.7735f - Segment, 0) * side, Skip));
        var hold = Make("attach-ring", b => b.Add(ring, ring.File.Root, Matrix4x4.CreateFromQuaternion(new Quaternion(0, 1, 0, 0)) * side, n => n.Name == "Left"));

        foreach (var model in new[] { motor, head }) {

            Station(model);

        }

        for (var i = 0; i < hold.Vertices.Length; i++) {

            hold.Vertices[i].Position.Y = 12.15f + hold.Vertices[i].Position.Y * BoosterWide;

        }

        parts.Save($"{Folder}/{name}", ShuttleParts.Slim(ShuttleParts.Join(name, motor, head, hold)));

        var lift = Matrix4x4.CreateTranslation(0, 30.8342f - 14.7735f - Segment, 0);
        var split = NoseCap + 30.8342f - 14.7735f - Segment;

        foreach (var (piece, above) in new[] { ("frustum", false), ("nose-cap", true) }) {

            var model = Make(piece, b => b.Add(nose, nose.File.Root, forward * lift * side, Skip), 1024);

            ShuttleParts.Keep(model, (a, b, c, _) => (a.Y + b.Y + c.Y) / 3 > split == above);
            Station(model);

            var foot = above ? Read(split) : Read(10.33f);
            var cap = Disc(0.512f * BoosterWide, Read(split), !above);

            for (var i = 0; i < model.Vertices.Length; i++) {

                model.Vertices[i].Position.Y -= foot;

            }

            for (var i = 0; i < cap.Vertices.Length; i++) {

                cap.Vertices[i].Position.Y -= foot;

            }

            Console.WriteLine($"  {name} {piece} stands at {foot:F3}");
            parts.Save($"{Folder}/{name}-{piece}", ShuttleParts.Slim(ShuttleParts.Join(piece, model, cap)));

        }

        if (paint != "Tan") {

            return;

        }

        var throat = PartWriter.Height(body, "Gimbal");
        var bell = Make("booster-nozzle", b => b.Add(body, nozzle, inward * Matrix4x4.CreateTranslation(0, -throat, 0) * Matrix4x4.CreateScale(1, 2.9f / (throat + 13.77f), 1) * side), 1024);

        parts.Save($"{Folder}/booster-nozzle", ShuttleParts.Slim(bell));

    }

    // The parachutes' deck, or the inside of the cap that covers it.
    private static ModelData Disc(float radius, float height, bool up) {

        const int Sides = 32;

        var mesh = new MeshBuilder();
        var material = mesh.AddMaterial(new MaterialData { Name = "deck", BaseColor = new float4(0.3f, 0.29f, 0.27f, 1), Metallic = 0, Roughness = 0.85f });
        var normal = new float3(0, up ? 1 : -1, 0);
        var middle = mesh.Vertex(new MeshVertex(new float3(0, height, 0), normal, default));

        var rim = Enumerable.Range(0, Sides).Select(i => MathF.SinCos(MathF.Tau * i / Sides)).Select(a => mesh.Vertex(new MeshVertex(new float3(a.Cos * radius, height, a.Sin * radius), normal, default))).ToArray();

        for (var i = 0; i < Sides; i++) {

            var (a, b) = (rim[i], rim[(i + 1) % Sides]);

            mesh.Triangle(middle, up ? b : a, up ? a : b, material);

        }

        return mesh.Build("deck");

    }

    private static void Station(ModelData model) {

        for (var i = 0; i < model.Vertices.Length; i++) {

            model.Vertices[i].Position.Y = Read(model.Vertices[i].Position.Y);

        }

    }

    private static float Read(float at) {

        var next = Math.Clamp(Array.FindIndex(Stations, s => s.From >= at), 1, Stations.Length - 1);
        var (a, b) = (Stations[next - 1], Stations[next]);

        return a.To + (at - a.From) * (b.To - a.To) / (b.From - a.From);

    }

}
