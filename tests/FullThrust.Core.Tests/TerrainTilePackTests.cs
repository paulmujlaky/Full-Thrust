using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class TerrainTilePackTests {

    private static readonly CelestialSystem System = TestData.EarthMoon();

    private static CelestialBody Earth => System.Root;

    private static CelestialBody Moon => System.Find("Moon")!;

    private static short[] Heights(int seed) {

        var random = new Random(seed);
        var heights = new short[TerrainTileFormat.Texels];

        for (var y = 0; y < TerrainTileFormat.Size; y++) {

            for (var x = 0; x < TerrainTileFormat.Size; x++) {

                // Smooth relief with noise on top, like real elevation, plus the extremes the codec must survive.
                var smooth = 3000 * Math.Sin(x * 0.05) * Math.Cos(y * 0.04);

                heights[y * TerrainTileFormat.Size + x] = (short)Math.Clamp(smooth + random.Next(-40, 40), short.MinValue, short.MaxValue);

            }

        }

        heights[0] = short.MinValue;
        heights[1] = short.MaxValue;

        return heights;

    }

    [Fact]
    public void HeightCodecIsLossless() {

        var heights = Heights(1);
        var compressed = new byte[TerrainTilePack.ScratchBytes];
        var planes = new byte[TerrainTilePack.ScratchBytes];
        var decoded = new short[TerrainTileFormat.Texels];

        var length = TerrainTileCodec.EncodeHeight(heights, compressed);

        TerrainTileCodec.DecodeHeight(compressed.AsSpan(0, length), decoded, planes);

        Assert.Equal(heights, decoded);
        Assert.True(length < heights.Length * 2, $"{length} bytes is no smaller than raw");

    }

    [Fact]
    public void PackReadsBackWhatWasWritten() {

        var path = Path.Combine(Path.GetTempPath(), $"fullthrust-pack-{Guid.NewGuid():N}.ftt");
        var nodes = new List<TerrainNode>();

        for (var face = 0; face < 6; face++) {

            nodes.Add(new TerrainNode(face, 0, 0, 0));

        }

        for (var i = 0; i < 4; i++) {

            nodes.Add(new TerrainNode(3, 0, 0, 0).Child(i));

        }

        try {

            using (var writer = new TerrainTilePackWriter(path, 0.5, 1737400)) {

                for (var i = 0; i < nodes.Count; i++) {

                    var albedo = new byte[TerrainTileFormat.AlbedoBytes];
                    var cover = new byte[TerrainTileFormat.Texels];

                    albedo.AsSpan().Fill((byte)i);
                    cover.AsSpan().Fill((byte)(i % TerrainCovers.Count));

                    writer.Add(nodes[i], Heights(i), cover, albedo);
                    writer.Include(-100, 200);

                }

            }

            using var pack = new TerrainTilePack(path);

            var scratch = new byte[TerrainTilePack.ScratchBytes];
            var heights = new short[TerrainTileFormat.Texels];
            var covers = new byte[TerrainTileFormat.Texels];
            var albedos = new byte[TerrainTileFormat.AlbedoBytes];

            Assert.Equal(nodes.Count, pack.Count);
            Assert.Equal(0.5, pack.HeightScale);
            Assert.Equal(1, pack.MaxLevel);

            for (var i = 0; i < nodes.Count; i++) {

                var index = pack.Find(nodes[i]);

                pack.ReadHeight(index, heights, scratch);
                pack.ReadCover(index, covers, scratch);
                pack.ReadAlbedo(index, albedos, scratch);

                Assert.Equal(Heights(i), heights);
                Assert.All(covers, c => Assert.Equal(i % TerrainCovers.Count, c));
                Assert.All(albedos, a => Assert.Equal(i, a));

            }

            // A deep node falls back to the deepest tile above it.
            Assert.Equal(new TerrainNode(3, 1, 1, 0), pack.Node(pack.FindCovering(new TerrainNode(3, 9, 300, 100))));
            Assert.Equal(new TerrainNode(2, 0, 0, 0), pack.Node(pack.FindCovering(new TerrainNode(2, 9, 300, 100))));
            Assert.True(pack.HasChildren(pack.Find(new TerrainNode(3, 0, 0, 0))));

        } finally {

            File.Delete(path);

        }

    }

    [Fact]
    public void BakedHeightsAreContinuousAcrossTiles() {

        foreach (var body in new[] { Earth, Moon }) {

            var terrain = body.Terrain!;

            Assert.IsType<BakedTerrain>(terrain);

            var random = new Random(5);

            for (var i = 0; i < 300; i++) {

                // Points along face and tile edges, where texel borders meet.
                var face = random.Next(6);
                var edge = random.Next(-2, 3) * 0.5;
                var along = random.NextDouble() * 2 - 1;
                var direction = random.Next(2) == 0 ? CubeSphere.Direction(face, edge, along) : CubeSphere.Direction(face, along, edge);
                var tangent = double3.Normalize(double3.Cross(direction, double3.Normalize(new double3(0.3, 1, 0.2))));
                var h = terrain.Height(direction, 30);
                var step = terrain.Height(double3.Normalize(direction + tangent * (2 / body.Radius)), 30);

                Assert.True(Math.Abs(step - h) < 6, $"{body.Name}: jump of {Math.Abs(step - h):F2} m over 2 m at face {face}");

            }

        }

    }

    [Fact]
    public void BakedHeightsAreContinuousAtCubeCorners() {

        foreach (var body in new[] { Earth, Moon }) {

            var terrain = body.Terrain!;
            var random = new Random(9);
            var step = 0.05 / body.Radius;

            for (var i = 0; i < 200; i++) {

                // Either side of a face's diagonal near a corner, where both edge neighbours are in reach; 5 cm apart, so only a seam can jump.
                var face = random.Next(6);
                var su = random.Next(2) * 2 - 1;
                var sv = random.Next(2) * 2 - 1;
                var inset = random.NextDouble() * 0.004;
                var a = terrain.Height(CubeSphere.Direction(face, su * (1 - inset), sv * (1 - inset - step)), 30);
                var b = terrain.Height(CubeSphere.Direction(face, su * (1 - inset - step), sv * (1 - inset)), 30);

                Assert.True(Math.Abs(a - b) < 0.1, $"{body.Name}: jump of {Math.Abs(a - b):F3} m across the corner diagonal of face {face}");

            }

        }

    }

    [Fact]
    public void TileSourceFindsTheDeepestCoveringTile() {

        var tiles = (ITerrainTileSource)Earth.Terrain!;
        var node = new TerrainNode(4, 12, 1234, 2345);

        Assert.True(tiles.TryFindTile(node, out var tile));
        Assert.Equal(TerrainFixture.Levels - 1, tile.Level);
        Assert.Equal(node.X >> (node.Level - tile.Level), tile.X);
        Assert.Equal(node.Y >> (node.Level - tile.Level), tile.Y);

        var albedo = new byte[TerrainTileFormat.AlbedoBytes];
        var height = new short[TerrainTileFormat.Texels];
        var cover = new byte[TerrainTileFormat.Texels];
        var scratch = new byte[TerrainTilePack.ScratchBytes];
        var before = GC.GetAllocatedBytesForCurrentThread();

        tiles.ReadTile(tile, albedo, height, cover, scratch);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Contains(cover, c => c is (byte)TerrainCover.Ocean or (byte)TerrainCover.Grass);

    }

    [Fact]
    public void GroundNeverDipsBelowTheSea() {

        var terrain = Earth.Terrain!;
        var random = new Random(9);

        for (var i = 0; i < 2000; i++) {

            var direction = double3.Normalize(new double3(random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1));
            var sample = terrain.Sample(direction, 100);

            if (sample.Ocean >= 0.5) {

                Assert.True(terrain.GroundHeight(direction, 100) >= 0);
                Assert.True(TerrainCovers.IsWater(sample.Cover) || sample.Cover == TerrainCover.Grass, $"{sample.Cover} under open sea");

            }

        }

    }

}
