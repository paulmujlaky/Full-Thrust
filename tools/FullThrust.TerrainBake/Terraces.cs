using Brutal.StbApi;
using FullThrust.Core.Terrain;

namespace FullThrust.TerrainBake;

// Numbers and hillshades for how far a height step terraces the flat country around the cape: each step rule against the heights it rounds.
public static class Terraces {

    private const double South = 28.3;
    private const double North = 28.6;
    private const double West = -81.0;
    private const double East = -80.5;

    // A texel floor of 250 m stops the step at a metre, as packs before version 2 did; no share leaves the heights as loaded.
    private static readonly (string Name, double Floor, double Share)[] Rules = [("as loaded", 0, 0), ("1 m floor", 250, 0.004), ("0.4 % of a texel", 0, 0.004), ("0.2 % of a texel", 0, 0.002), ("0.1 % of a texel", 0, 0.001)];

    // Heights as the baker samples them, split by how much of each tile is regional data.
    public static void Source(EarthSource earth, string? images) {

        var baker = new Baker(earth);
        var buffers = new Baker.TileBuffers();

        foreach (var level in (int[])[7, 10, 11, 12]) {

            Measure(level, earth.Radius, images, Rules, node => {

                var centre = CubeSphere.Center(node);
                var weight = earth.RegionWeight(Math.Asin(centre.Y) * (180 / Math.PI), Math.Atan2(-centre.Z, centre.X) * (180 / Math.PI));

                baker.Sample(node, buffers);

                return (buffers.Height, buffers.Cover, level <= earth.GlobalLevel ? "global" : weight >= 1 ? "regional" : weight > 0 ? "blend ring" : "outside");

            });

        }

    }

    // A baked pack's own heights, and the same rounded as packs before version 2 were.
    public static void Pack(string path, string? images) {

        using var pack = new TerrainTilePack(path, false);
        var height = new float[TerrainTileFormat.Texels];
        var cover = new byte[TerrainTileFormat.Texels];
        var scratch = new byte[TerrainTilePack.ScratchBytes];

        for (var level = 7; level <= pack.MaxLevel; level++) {

            Measure(level, pack.Radius, images, Rules[..2], node => {

                if (pack.Find(node) is var index && index < 0) {

                    return (null, cover, "");

                }

                pack.ReadWater(index, height, cover, scratch);

                return (height, cover, "pack");

            });

        }

    }

    private static void Measure(int level, double radius, string? images, ReadOnlySpan<(string Name, double Floor, double Share)> rules, Func<TerrainNode, (float[]? Height, byte[] Cover, string Group)> load) {

        var nodes = new SortedSet<(int Y, int X)>();
        var face = 0;

        for (var latitude = South; latitude <= North; latitude += 0.005) {

            for (var longitude = West; longitude <= East; longitude += 0.005) {

                face = CubeSphere.Face(TerrainSites.Direction(latitude * Math.PI / 180, longitude * Math.PI / 180), out var u, out var v);
                nodes.Add(((int)((v + 1) / 2 * (1 << level)), (int)((u + 1) / 2 * (1 << level))));

            }

        }

        var texel = CubeSphere.EdgeLength(new TerrainNode(face, level, 0, 0), radius) / TerrainTileFormat.Interior;
        var origin = (X: nodes.Min(n => n.X), Y: nodes.Min.Y);
        var size = (X: (nodes.Max(n => n.X) - origin.X + 1) * TerrainTileFormat.Interior, Y: (nodes.Max.Y - origin.Y + 1) * TerrainTileFormat.Interior);
        var rows = new Dictionary<string, Row>();
        var shades = new Dictionary<string, byte[]>();
        var test = new float[TerrainTileFormat.Texels];
        var record = new byte[TerrainTilePack.ScratchBytes];

        foreach (var (y, x) in nodes) {

            var (height, cover, group) = load(new TerrainNode(face, level, x, y));

            if (height is null) {

                continue;

            }

            foreach (var rule in rules) {

                if (!shades.TryGetValue(rule.Name, out var shade) && images is not null) {

                    shades[rule.Name] = shade = new byte[size.X * size.Y];

                }

                if (!rows.TryGetValue($"{group}, {rule.Name}", out var row)) {

                    rows[$"{group}, {rule.Name}"] = row = new Row(shade, size.X);

                }

                height.CopyTo(test, 0);

                var bytes = rule.Share > 0 ? TerrainTileCodec.EncodeHeight(test, Baker.Quantise(Math.Max(texel, rule.Floor), test, cover, rule.Share), record) : 0;

                row.Add(height, test, cover, texel, bytes, (x - origin.X) * TerrainTileFormat.Interior, (y - origin.Y) * TerrainTileFormat.Interior);

            }

        }

        Console.WriteLine($"level {level}, texel {texel:F1} m");

        foreach (var (name, row) in rows) {

            Console.WriteLine($"  {name,-30} {row}");

        }

        foreach (var (name, shade) in shades) {

            Stb.WritePng($"{images}-{level}-{name.Replace(' ', '-').Replace("-%", "")}.png", size.X, size.Y, 1, shade);

        }

    }

    private sealed class Row(byte[]? image, int stride) {

        // Normal error in hundredths of a degree.
        private readonly long[] _angles = new long[9001];

        private long _tiles;
        private long _bytes;
        private long _pairs;
        private long _flat;
        private double _slope;
        private double _crease;
        private long _texels;

        public void Add(ReadOnlySpan<float> truth, ReadOnlySpan<float> test, ReadOnlySpan<byte> cover, double texel, int bytes, int left, int top) {

            const int Side = TerrainTileFormat.Size;

            _tiles++;
            _bytes += bytes;

            for (var y = TerrainTileFormat.Border; y < Side - TerrainTileFormat.Border; y++) {

                for (var x = TerrainTileFormat.Border; x < Side - TerrainTileFormat.Border; x++) {

                    var i = y * Side + x;
                    var dx = (test[i + 1] - test[i]) / texel;
                    var dy = (test[i + Side] - test[i]) / texel;

                    if (image is not null) {

                        // Light from the west, low enough that a slope of two degrees saturates.
                        image[(top + y - TerrainTileFormat.Border) * stride + left + x - TerrainTileFormat.Border] = (byte)(127.5 + 127.5 * Math.Tanh(dx * 40));

                    }

                    if (cover[i] == (byte)TerrainCover.Ocean || cover[i + 1] == (byte)TerrainCover.Ocean || cover[i + Side] == (byte)TerrainCover.Ocean || cover[i - 1] == (byte)TerrainCover.Ocean) {

                        continue;

                    }

                    var tx = (truth[i + 1] - truth[i]) / texel;
                    var ty = (truth[i + Side] - truth[i]) / texel;
                    var cosine = (1 + dx * tx + dy * ty) / Math.Sqrt((1 + dx * dx + dy * dy) * (1 + tx * tx + ty * ty));
                    var crease = (test[i + 1] - 2 * test[i] + test[i - 1]) / texel;

                    _texels++;
                    _pairs += 2;
                    _flat += (dx == 0 ? 1 : 0) + (dy == 0 ? 1 : 0);
                    _slope += (dx - tx) * (dx - tx) + (dy - ty) * (dy - ty);
                    _crease += crease * crease;
                    _angles[(int)Math.Min(Math.Acos(Math.Min(cosine, 1)) * (18000 / Math.PI), 9000)]++;

                }

            }

        }

        private double Angle(double share) {

            var seen = 0L;
            var i = 0;

            while (i < 9000 && (seen += _angles[i]) < share * _texels) {

                i++;

            }

            return i / 100.0;

        }

        public override string ToString() => $"{_tiles,4} tiles {_bytes / Math.Max(_tiles, 1),6} B  flat pairs {100.0 * _flat / Math.Max(_pairs, 1),5:F1} %  slope error rms {1000 * Math.Sqrt(_slope / Math.Max(_pairs, 1)),6:F2} mrad  normal error median {Angle(0.5):F2} p99 {Angle(0.99):F2} max {Angle(1):F2} deg  crease rms {1000 * Math.Sqrt(_crease / Math.Max(_texels, 1)),6:F2} mrad";

    }

}
