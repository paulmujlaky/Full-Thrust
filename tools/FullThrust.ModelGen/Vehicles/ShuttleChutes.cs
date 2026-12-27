using System.Numerics;
using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Vehicles;

// The converted canopies in the Shuttle's own cloth, as NASA photographed it: the drag chute of 1992 on, and the boosters' chutes.
public static class ShuttleChutes {

    private const int Size = 1024;

    // Below this the canopy is only lines, which are drawn from the picture's corner.
    private const float Skirt = 0.76f;

    private static readonly Vector3 White = new(222, 221, 214);
    private static readonly Vector3 Natural = new(214, 208, 192);
    private static readonly Vector3 Red = new(196, 52, 50);
    private static readonly Vector3 Blue = new(38, 48, 92);
    private static readonly Vector3 Orange = new(222, 78, 34);
    private static readonly Vector3 Line = new(206, 198, 172);

    public static void Build(string modelsRoot, Action<string, ModelData> save) {

        // Shares are of the way over the cloth from its top to its skirt.
        save("drag-chute", Sew(modelsRoot, "main", 40, (share, _) => share switch {

            < 0.2f => Blue,
            < 0.6f or > 0.695f and < 0.71f or > 0.91f and < 0.93f => White,
            _ => Red,

        }));

        save("booster-drogue", Sew(modelsRoot, "main", 60, (share, turn) => share > 0.08f && MathF.Min(MathF.Abs(turn - 0.2f), MathF.Abs(turn - 0.32f)) < 0.008f ? Orange : Natural));
        save("booster-main", Sew(modelsRoot, "main", 96, (share, turn) => share > 0.08f && MathF.Abs(turn % 0.5f - 0.25f) < 0.006f ? Orange : Natural));

    }

    // `color` takes the share of the way down and that of the way round.
    private static ModelData Sew(string modelsRoot, string canopy, int gores, Func<float, float, Vector3> color) {

        var model = GltfModelLoader.Load(Path.Combine(modelsRoot, "kits", "parachutes", $"{canopy}-canopy.glb"));
        var cloth = model.Vertices.Where(v => v.Position.Y > Skirt).Select(v => new Vector2(MathF.Sqrt(v.Position.X * v.Position.X + v.Position.Z * v.Position.Z), v.Position.Y)).ToArray();
        var widest = cloth.MaxBy(p => p.X);
        var whole = widest.X + widest.Y - cloth.Min(p => p.Y);

        for (var i = 0; i < model.Vertices.Length; i++) {

            ref var v = ref model.Vertices[i];

            var across = new Vector2(v.Position.X, v.Position.Z);
            var reach = across.Length();
            var share = Math.Clamp((v.Position.Y < widest.Y ? widest.X + widest.Y - v.Position.Y : reach) / whole, 0, 1);
            var at = v.Position.Y < Skirt ? new Vector2(0.01f) : new Vector2(0.5f) + (reach > 0 ? across / reach : Vector2.Zero) * share * 0.49f;

            v.Uv = new float2(at.X, at.Y);

        }

        var pixels = new byte[Size * Size * 4];

        for (var y = 0; y < Size; y++) {

            for (var x = 0; x < Size; x++) {

                var p = (new Vector2(x + 0.5f, y + 0.5f) / Size - new Vector2(0.5f)) / 0.49f;
                var share = p.Length();
                var turn = MathF.Atan2(p.Y, p.X) / MathF.Tau + 0.5f;

                // The gaps between ribbons, and the tapes along the gores.
                var ribbon = 0.94f + 0.06f * MathF.Cos(share * MathF.Tau * 60);
                var tape = MathF.Abs(turn * gores % 1 - 0.5f) / gores * share * Size * MathF.PI < 1 ? 0.72f : 1;
                var shade = share > 1.02f ? Line : color(share, turn) * ribbon * tape;
                var i = (y * Size + x) * 4;

                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)shade.X, (byte)shade.Y, (byte)shade.Z, 255);

            }

        }

        var picture = new TextureData { Name = "cloth", Width = Size, Height = Size, Pixels = pixels, Srgb = true };

        model.Textures = [picture];
        model.Materials = [.. model.Materials.Select(m => new MaterialData { Name = "cloth", Metallic = 0, Roughness = 0.9f, BaseColorTexture = 0, DoubleSided = m.DoubleSided })];

        return model;

    }

}
