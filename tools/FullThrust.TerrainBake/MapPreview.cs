using System.Buffers.Binary;
using Brutal.StbApi;
using FullThrust.Core.Terrain;

namespace FullThrust.TerrainBake;

// Renders a baked pack back to plate carrée images through the game's own sampler, to check alignment, cover and imagery by eye.
public static class MapPreview {

    public static void Render(string packPath, string type, string prefix, double latitude, double longitude, double span, int width) {

        var height = width / 2;
        var data = new TerrainData { Type = type, Ocean = type == "continental", Source = "baked" };
        var pack = new TerrainTilePack(packPath);
        var radius = pack.Radius;
        ITerrainDetail detail = type == "cratered" ? new CrateredDetail(radius, 1, 1000, 30, 0.55) : new ContinentalDetail(radius, 1, 1);
        using var terrain = new BakedTerrain(data, radius, pack, detail);
        var shade = new byte[width * height * 3];
        var cover = new byte[width * height * 3];
        var albedo = new byte[width * height * 3];
        var degreesPerPixel = span / width;
        var resolution = Math.Max(1, degreesPerPixel * Math.PI / 180 * radius);
        var texel = new byte[TerrainTileFormat.AlbedoBytes];
        var scratch = new byte[TerrainTilePack.ScratchBytes];
        var heights = new short[TerrainTileFormat.Texels];
        var classes = new byte[TerrainTileFormat.Texels];
        var level = Math.Clamp((int)Math.Floor(Math.Log2(Math.PI / 2 * radius / (TerrainTileFormat.Interior * resolution))), 0, pack.MaxLevel);
        var current = default(TerrainNode);
        var loaded = false;

        for (var y = 0; y < height; y++) {

            for (var x = 0; x < width; x++) {

                var lat = latitude + span / 4 - (y + 0.5) * degreesPerPixel;
                var lon = longitude - span / 2 + (x + 0.5) * degreesPerPixel;
                var direction = TerrainSites.Direction(lat * Math.PI / 180, lon * Math.PI / 180);
                var east = TerrainSites.Direction(lat * Math.PI / 180, (lon + degreesPerPixel) * Math.PI / 180);
                var north = TerrainSites.Direction((lat + degreesPerPixel) * Math.PI / 180, lon * Math.PI / 180);
                var sample = terrain.Sample(direction, resolution);
                var h = TerrainExtensions.Ground(sample);
                var dx = TerrainExtensions.Ground(terrain.Sample(east, resolution)) - h;
                var dy = TerrainExtensions.Ground(terrain.Sample(north, resolution)) - h;
                var light = Math.Clamp(0.6 + (dy - dx) / (resolution * 2), 0, 1);
                var i = (y * width + x) * 3;

                shade[i] = shade[i + 1] = shade[i + 2] = (byte)(light * 255);

                var colour = CoverColour(sample.Cover);

                cover[i] = colour.R;
                cover[i + 1] = colour.G;
                cover[i + 2] = colour.B;

                var face = CubeSphere.Face(direction, out var u, out var v);
                var cells = 1 << level;
                var node = new TerrainNode(face, level, Math.Clamp((int)((u + 1) / 2 * cells), 0, cells - 1), Math.Clamp((int)((v + 1) / 2 * cells), 0, cells - 1));

                if (!terrain.TryFindTile(node, out var tile)) {

                    continue;

                }

                if (!loaded || tile != current) {

                    terrain.ReadTile(tile, texel, heights, classes, scratch);
                    current = tile;
                    loaded = true;

                }

                var tx = (int)((u - tile.U0) / tile.Size * TerrainTileFormat.Interior) + TerrainTileFormat.Border;
                var ty = (int)((v - tile.V0) / tile.Size * TerrainTileFormat.Interior) + TerrainTileFormat.Border;

                Decode(texel, Math.Clamp(tx, 0, TerrainTileFormat.Size - 1), Math.Clamp(ty, 0, TerrainTileFormat.Size - 1), albedo.AsSpan(i, 3));

            }

        }

        Stb.WritePng(prefix + "-relief.png", width, height, 3, shade);
        Stb.WritePng(prefix + "-cover.png", width, height, 3, cover);
        Stb.WritePng(prefix + "-albedo.png", width, height, 3, albedo);

    }

    private static (byte R, byte G, byte B) CoverColour(TerrainCover cover) => cover switch {

        TerrainCover.Ocean => (20, 40, 110),
        TerrainCover.Water => (60, 110, 220),
        TerrainCover.Snow => (240, 240, 250),
        TerrainCover.Bare => (200, 180, 140),
        TerrainCover.Sparse => (180, 170, 110),
        TerrainCover.Grass => (140, 200, 90),
        TerrainCover.Shrub => (150, 150, 70),
        TerrainCover.Crop => (230, 220, 90),
        TerrainCover.NeedleForest => (20, 90, 50),
        TerrainCover.BroadleafForest => (40, 130, 40),
        TerrainCover.MixedForest => (60, 110, 50),
        TerrainCover.Wetland => (80, 160, 160),
        TerrainCover.Mangrove => (30, 150, 110),
        TerrainCover.Urban => (220, 40, 40),
        TerrainCover.Tundra => (170, 160, 170),
        TerrainCover.Mare => (60, 60, 70),
        TerrainCover.Highland => (190, 190, 180),
        _ => (255, 0, 255),

    };

    // One texel of the top BC1 mip.
    private static void Decode(ReadOnlySpan<byte> bc1, int x, int y, Span<byte> rgb) {

        var blocks = TerrainTileFormat.Size / 4;
        var block = bc1.Slice(((y / 4) * blocks + x / 4) * 8, 8);
        var c0 = BinaryPrimitives.ReadUInt16LittleEndian(block);
        var c1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
        var index = (BinaryPrimitives.ReadUInt32LittleEndian(block[4..]) >> (((y & 3) * 4 + (x & 3)) * 2)) & 3;
        var w0 = index switch { 0 => 3, 1 => 0, 2 => 2, _ => 1 };

        Span<int> a = [((c0 >> 11) & 31) * 255 / 31, ((c0 >> 5) & 63) * 255 / 63, (c0 & 31) * 255 / 31];
        Span<int> b = [((c1 >> 11) & 31) * 255 / 31, ((c1 >> 5) & 63) * 255 / 63, (c1 & 31) * 255 / 31];

        for (var c = 0; c < 3; c++) {

            rgb[c] = (byte)((a[c] * w0 + b[c] * (3 - w0)) / 3);

        }

    }

}
