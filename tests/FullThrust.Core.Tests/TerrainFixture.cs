using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

// Baked packs are machine-local, so tests bake small stand-ins from each body's procedural terrain into a temporary folder once per run.
internal static class TerrainFixture {

    public const int Levels = 3;

    private static readonly Lazy<TerrainFactory> _factory = new(Create);

    public static TerrainFactory Factory => _factory.Value;

    public static string Root { get; } = Path.Combine(Path.GetTempPath(), "fullthrust-terrain-fixture", Environment.ProcessId.ToString());

    private static TerrainFactory Create() {

        Directory.CreateDirectory(Root);

        var factory = new TerrainFactory([Root]);
        var reader = new TerrainFactory([Root]);

        // The stand-in pack is read by the real baked provider; only its making is overridden here.
        factory.Register("baked", (data, radius) => {

            var path = Path.Combine(Root, data.Path);

            lock (factory) {

                if (!File.Exists(path)) {

                    Bake(new ProceduralTerrain(data, radius), radius, path);

                }

            }

            return reader.Create(data, radius);

        });

        return factory;

    }

    public static void Bake(ITerrain terrain, double radius, string path) {

        var nodes = new List<TerrainNode>();

        for (var face = 0; face < 6; face++) {

            for (var level = 0; level < Levels; level++) {

                for (var y = 0; y < 1 << level; y++) {

                    for (var x = 0; x < 1 << level; x++) {

                        nodes.Add(new TerrainNode(face, level, x, y));

                    }

                }

            }

        }

        var heights = new float[nodes.Count][];
        var covers = new byte[nodes.Count][];
        var albedo = new byte[TerrainTileFormat.AlbedoBytes];
        var min = new double[nodes.Count];
        var max = new double[nodes.Count];

        Parallel.For(0, nodes.Count, i => {

            var node = nodes[i];
            var texel = node.Size / TerrainTileFormat.Interior;
            var height = new float[TerrainTileFormat.Texels];
            var cover = new byte[TerrainTileFormat.Texels];
            var resolution = texel * radius;

            min[i] = double.MaxValue;
            max[i] = double.MinValue;

            for (var ty = 0; ty < TerrainTileFormat.Size; ty++) {

                for (var tx = 0; tx < TerrainTileFormat.Size; tx++) {

                    var u = node.U0 + (tx - TerrainTileFormat.Border + 0.5) * texel;
                    var v = node.V0 + (ty - TerrainTileFormat.Border + 0.5) * texel;
                    var sample = terrain.Sample(CubeSphere.Direction(node.Face, u, v), resolution);
                    var h = (float)sample.Height;

                    height[ty * TerrainTileFormat.Size + tx] = h;
                    cover[ty * TerrainTileFormat.Size + tx] = (byte)(terrain.HasOcean ? (sample.Height < 0 ? TerrainCover.Ocean : TerrainCover.Grass) : sample.Moisture > 0.5 ? TerrainCover.Mare : TerrainCover.Highland);
                    min[i] = Math.Min(min[i], h);
                    max[i] = Math.Max(max[i], h);

                }

            }

            heights[i] = height;
            covers[i] = cover;

        });

        using var writer = new TerrainTilePackWriter(path, radius);

        for (var i = 0; i < nodes.Count; i++) {

            // Sixteenths of a metre, or the finest step a tile's relief fits.
            writer.Add(nodes[i], heights[i], Math.Max(-4, (int)Math.Ceiling(Math.Log2((max[i] - min[i] + 1) / 60000))), covers[i], albedo);
            writer.Include(min[i], max[i]);

        }

    }

}
