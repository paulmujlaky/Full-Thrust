using Brutal.Numerics;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Vehicles;

// One texel of a generated surface: relief in metres, a multiplier on the material's colour, and its finish.
public struct SurfaceTexel {

    public float Height;
    public float3 Shade;
    public float Roughness;
    public float Metallic;

    public SurfaceTexel(float height, float shade, float roughness, float metallic) {

        Height = height;
        Shade = new float3(shade);
        Roughness = roughness;
        Metallic = metallic;

    }

}

// Tiling colour, finish and normal maps generated for launcher skins: welded and painted tank barrels, stainless rings, heat-shield tiles.
// Each covers a stated patch of surface in metres, so the meshes that use it set their texture repeats from real lengths.
public sealed class SurfaceMaps {

    public required TextureData Color;
    public required TextureData Finish;
    public required TextureData Normal;

    // Adds the maps to a mesh and returns `material` wired to them. The finish map carries roughness and metalness outright.
    public int AddTo(MeshBuilder mesh, MaterialData material) {

        material.BaseColorTexture = mesh.AddTexture(Color);
        material.MetallicRoughnessTexture = mesh.AddTexture(Finish);
        material.NormalTexture = mesh.AddTexture(Normal);
        material.Metallic = 1;
        material.Roughness = 1;

        return mesh.AddMaterial(material);

    }

    // Samples `surface` over one tile; u runs right and v down, both 0 to 1, and the tile is `metres` wide and tall.
    public static SurfaceMaps Build(string name, int width, int height, float2 metres, Func<float, float, SurfaceTexel> surface) {

        var texels = new SurfaceTexel[width * height];

        for (var y = 0; y < height; y++) {

            for (var x = 0; x < width; x++) {

                texels[y * width + x] = surface((x + 0.5f) / width, (y + 0.5f) / height);

            }

        }

        var color = new byte[width * height * 4];
        var finish = new byte[width * height * 4];
        var normal = new byte[width * height * 4];

        for (var y = 0; y < height; y++) {

            for (var x = 0; x < width; x++) {

                var i = y * width + x;
                var texel = texels[i];

                // Slopes across the tile's wrapped neighbours, in metres per metre.
                var dx = (texels[y * width + (x + 1) % width].Height - texels[y * width + (x + width - 1) % width].Height) / (2 * metres.X / width);
                var dy = (texels[(y + 1) % height * width + x].Height - texels[(y + height - 1) % height * width + x].Height) / (2 * metres.Y / height);

                // glTF normal maps point green up the texture, which is against y here.
                var n = float3.Normalize(new float3(-dx, dy, 1));

                color[i * 4] = Srgb(texel.Shade.X);
                color[i * 4 + 1] = Srgb(texel.Shade.Y);
                color[i * 4 + 2] = Srgb(texel.Shade.Z);
                color[i * 4 + 3] = 255;

                // Occlusion in red is left open; roughness in green, metalness in blue.
                finish[i * 4] = 255;
                finish[i * 4 + 1] = Unit(texel.Roughness);
                finish[i * 4 + 2] = Unit(texel.Metallic);
                finish[i * 4 + 3] = 255;

                normal[i * 4] = Unit(n.X * 0.5f + 0.5f);
                normal[i * 4 + 1] = Unit(n.Y * 0.5f + 0.5f);
                normal[i * 4 + 2] = Unit(n.Z * 0.5f + 0.5f);
                normal[i * 4 + 3] = 255;

            }

        }

        TextureData Texture(string map, byte[] pixels, bool srgb) => new() { Name = $"{name}-{map}", Width = width, Height = height, Pixels = pixels, Srgb = srgb };

        return new SurfaceMaps { Color = Texture("color", color, true), Finish = Texture("finish", finish, false), Normal = Texture("normal", normal, false) };

    }

    private static byte Unit(float value) => (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);

    private static byte Srgb(float linear) {

        linear = Math.Clamp(linear, 0, 1);

        return Unit(linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f);

    }

    private static float Hash(int x, int y, int seed) {

        var h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);

        h = (h ^ (h >> 13)) * 1274126177;

        return ((h ^ (h >> 16)) & 0xFFFFFF) / (float)0xFFFFFF;

    }

    // Smooth noise 0 to 1 that repeats every `cells` lattice cells along each axis, so it tiles.
    public static float Noise(float u, float v, int cellsU, int cellsV, int seed) {

        var x = u * cellsU;
        var y = v * cellsV;
        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var fx = x - x0;
        var fy = y - y0;

        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);

        float At(int ix, int iy) => Hash((ix % cellsU + cellsU) % cellsU, (iy % cellsV + cellsV) % cellsV, seed);

        return float.Lerp(float.Lerp(At(x0, y0), At(x0 + 1, y0), fx), float.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), fx), fy);

    }

    // 1 on a line at `center`, falling to 0 over `halfWidth`; distances wrap round the tile.
    private static float Line(float value, float center, float halfWidth) {

        var d = MathF.Abs(value - center);

        d = MathF.Min(d, 1 - d);

        return Math.Clamp(1 - d / halfWidth, 0, 1);

    }

    // A painted, welded tank: barrel sections `sections` to the tile with a raised weld bead between them, staggered vertical seams, rain streaks and a little grime.
    public static SurfaceMaps PaintedTank(string name, float circumference, float tileHeight, int sections, int seed, bool welds = true, float soot = 0) {

        return Build(name, 2048, 1024, new float2(circumference, tileHeight), (u, v) => {

            var section = (int)(v * sections);
            var streak = Noise(u, v, 160, 3, seed) * 0.6f + Noise(u, v, 48, 2, seed + 1) * 0.4f;
            var mottle = Noise(u, v, 24, 12, seed + 2);
            var bead = 0f;

            if (welds) {

                // Circumferential weld at each section's edge and three longitudinal ones per section, offset from the section below.
                bead = Line(v * sections - section, 0, 0.012f * sections / tileHeight);

                for (var s = 0; s < 3; s++) {

                    bead = MathF.Max(bead, Line(u, (s + Hash(section, 7, seed)) / 3 % 1, 0.012f / circumference));

                }

            }

            // Each barrel section takes the paint a little differently, and a flown stage carries soot in streaks and blotches.
            var tone = Hash(section, 11, seed);
            var grime = soot * Math.Clamp(Noise(u, v, 90, 2, seed + 4) * 0.7f + Noise(u, v, 14, 6, seed + 6) * 0.6f - 0.35f, 0, 1);
            var shade = (1 - 0.04f * tone - 0.07f * streak - 0.10f * bead - 0.04f * mottle) * (1 - 0.45f * grime);

            return new SurfaceTexel(bead * 0.003f + mottle * 0.0005f, shade, 0.34f + 0.12f * streak + 0.15f * bead + 0.06f * tone + 0.3f * grime, 0);

        });

    }

    // Stainless rings as Starship is built: each ring its own sheen, weld lines with heat tint between rings and between a ring's sheets, and the slight waviness of thin sheet.
    public static SurfaceMaps StainlessRings(string name, float circumference, float ringHeight, int rings, int seed) {

        return Build(name, 2048, 2048, new float2(circumference, ringHeight * rings), (u, v) => {

            var ring = (int)(v * rings);
            var within = v * rings - ring;
            var tone = Hash(ring, 1, seed);
            var weld = Line(within, 0, 0.022f / ringHeight);

            for (var s = 0; s < 4; s++) {

                weld = MathF.Max(weld, Line(u, (s + Hash(ring, 3, seed)) / 4 % 1, 0.02f / circumference));

            }

            var brushed = Noise(u, v, 256, 4 * rings, seed + ring);
            var wave = Noise(u, v, 28, 2 * rings, seed + 5) - 0.5f;
            var texel = new SurfaceTexel(wave * 0.006f + weld * 0.002f, 0.86f + 0.14f * tone - 0.05f * brushed, 0.24f + 0.12f * tone + 0.08f * brushed + 0.25f * weld, 1);

            // Welds are left straw to blue by the heat.
            texel.Shade *= float3.Lerp(new float3(1), new float3(0.62f, 0.60f, 0.66f), weld * 0.8f);

            return texel;

        });

    }

    // Hexagonal heat-shield tiles, flat edges vertical: `columns` across the tile and `periods` pairs of rows up it. Returns the patch it covers through `metres`.
    public static SurfaceMaps HeatTiles(string name, float tileWidth, int columns, int periods, int seed, out float2 metres) {

        var size = tileWidth / MathF.Sqrt(3);

        metres = new float2(columns * tileWidth, periods * 3 * size);

        var patch = metres;

        return Build(name, 1024, 1024, patch, (u, v) => {

            var x = u * patch.X;
            var y = v * patch.Y;

            // Nearest tile centre on the two interleaved lattices of rows.
            var best = float.MaxValue;
            var cell = (0, 0);

            for (var lattice = 0; lattice < 2; lattice++) {

                var rowHeight = 3 * size;
                var offsetX = lattice * tileWidth * 0.5f;
                var offsetY = lattice * 1.5f * size;
                var column = (int)MathF.Round((x - offsetX) / tileWidth);
                var row = (int)MathF.Round((y - offsetY) / rowHeight);
                var dx = x - offsetX - column * tileWidth;
                var dy = y - offsetY - row * rowHeight;

                // Distance in the hexagon's own metric: 1 on its edge.
                var hex = MathF.Max(MathF.Abs(dx) / (tileWidth * 0.5f), (MathF.Abs(dx) * 0.5f + MathF.Abs(dy) * 0.8660254f) / (tileWidth * 0.5f));

                if (hex < best) {

                    best = hex;
                    cell = (((column % columns) + columns) % columns * 2 + lattice, ((row % periods) + periods) % periods);

                }

            }

            // Each tile is a shallow pillow with a chamfered edge and an open gap to its neighbours.
            var gap = Math.Clamp((best - 0.93f) / 0.05f, 0, 1);
            var chamfer = Math.Clamp((best - 0.78f) / 0.15f, 0, 1);
            var tone = Hash(cell.Item1, cell.Item2, seed);
            var gloss = Hash(cell.Item1, cell.Item2, seed + 3);
            var grain = Noise(u, v, 128, 128, seed + 9);

            // Tiles differ in blackness and, more visibly, in how glassy their coating is; a few are fresh replacements.
            var shade = 0.7f + 0.6f * tone * tone + 0.2f * grain;

            shade *= gloss > 0.96f ? 1.9f : 1;

            // The gaps show the lighter felt and steel beneath.
            var color = float.Lerp(shade, 2.6f, gap);
            var texel = new SurfaceTexel(-chamfer * chamfer * 0.012f + (tone - 0.5f) * 0.004f, color, float.Lerp(0.28f + 0.5f * gloss, 0.9f, gap), 0);

            return texel;

        });

    }

}
