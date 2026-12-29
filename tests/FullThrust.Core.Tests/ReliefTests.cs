using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class ReliefTests {

    private const double Radius = 6_371_000;

    private static readonly CelestialSystem System = TestData.EarthMoon();

    private static CelestialBody Earth => System.Find("Earth")!;

    // Smooth ground that rises to 3 km, dry all over.
    private static double Hills(double3 d) => 1500 + 1500 * Math.Sin(3 * d.X + 1) * Math.Cos(2 * d.Y - d.Z);

    private static ReliefTile Tile(in TerrainNode node, Func<double3, double> height) {

        var tile = new ReliefTile();

        for (var i = 0; i < ReliefTile.Texels; i++) {

            var u = node.U0 + (i % ReliefTile.Side - ReliefTile.Border + 0.5) * node.Size / ReliefTile.Interior;
            var v = node.V0 + (i / ReliefTile.Side - ReliefTile.Border + 0.5) * node.Size / ReliefTile.Interior;

            tile.Heights[i] = (float)height(CubeSphere.Direction(node.Face, u, v));
            tile.Shores[i] = 127;
            tile.Covers[i] = (byte)TerrainCover.Grass;

        }

        return tile;

    }

    private static IEnumerable<double3> Directions(int count) {

        var random = new Random(11);

        return Enumerable.Range(0, count).Select(_ => double3.Normalize(new double3(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5)));

    }

    private static void WithField(Action<ReliefField> check) {

        var path = Path.Combine(Path.GetTempPath(), $"relief-{Guid.NewGuid():N}.relief");

        try {

            using (var writer = new ReliefPackWriter(path, 0, [])) {

                for (var face = 0; face < 6; face++) {

                    var node = new TerrainNode(face, 0, 0, 0);

                    writer.Add(node, ReliefTile.Pack(Tile(node, Hills), 0.1f));

                }

                writer.Finish();

            }

            using var field = new ReliefField([ReliefPack.Open(path)], Radius);

            check(field);

        } finally {

            File.Delete(path);

        }

    }

    [Fact]
    public void TilesComeBackAsTheyWerePacked() {

        var random = new Random(3);
        var tile = Tile(new TerrainNode(2, 0, 0, 0), Hills);

        tile.Tint = new byte[ReliefTile.Texels * 3];
        random.NextBytes(tile.Tint);

        for (var i = 0; i < ReliefTile.Texels; i++) {

            tile.Heights[i] += random.Next(-4000, 4000);
            tile.Shores[i] = (sbyte)random.Next(-127, 128);
            tile.Covers[i] = (byte)random.Next(0, 14);

        }

        var again = new ReliefTile();
        byte[] scratch = null!;

        again.Unpack(ReliefTile.Pack(tile, 0.2f), ref scratch);

        Assert.Equal(tile.Shores, again.Shores);
        Assert.Equal(tile.Covers, again.Covers);
        Assert.Equal(tile.Tint, again.Tint);
        Assert.All(Enumerable.Range(0, ReliefTile.Texels), i => Assert.True(Math.Abs(tile.Heights[i] - again.Heights[i]) <= 0.11f));

    }

    [Fact]
    public void ReadsBackSmoothGroundAcrossFaces() => WithField(field => {

        foreach (var d in Directions(4000)) {

            field.Sample(d, 1, true, out var point);

            Assert.True(Math.Abs(point.Land - Hills(d)) < 5, $"{point.Land:F1} for {Hills(d):F1}");
            Assert.Equal(1f, point.Shares[(int)GroundKind.Grass], 1e-4f);

        }

    });

    [Fact]
    public void GradientsAreTheSlopeOfTheHeights() => WithField(field => {

        const double step = 2e-3;

        foreach (var d in Directions(500)) {

            var across = double3.Normalize(double3.Cross(d, new double3(0.3, 0.9, 0.2)));

            field.Sample(d, 1, false, out var point);

            var rise = (Hills(double3.Normalize(d + across * step)) - Hills(double3.Normalize(d - across * step))) / (2 * step * Radius);

            Assert.True(Math.Abs(double3.Dot(point.Gradient, across) - rise) < 2e-5, $"{double3.Dot(point.Gradient, across):E2} for {rise:E2}");

        }

    });

    [Fact]
    public void UnfinishedPacksAreRefused() {

        var path = Path.Combine(Path.GetTempPath(), $"relief-{Guid.NewGuid():N}.relief");

        try {

            using (var writer = new ReliefPackWriter(path, 0, [])) {

                writer.Add(new TerrainNode(0, 0, 0, 0), ReliefTile.Pack(Tile(new TerrainNode(0, 0, 0, 0), Hills), 1));

            }

            Assert.False(File.Exists(path));

        } finally {

            File.Delete(path + ".part");

        }

    }

    // Places whose heights are well known, within what a spacing of a few hundred metres and made ground leave of them.
    [Theory]
    [InlineData("Everest", 27.988, 86.925, 8000, 8900)]
    [InlineData("Mont Blanc", 45.833, 6.865, 4300, 4850)]
    [InlineData("Phantom Ranch, in the Grand Canyon", 36.105, -112.095, 700, 1100)]
    [InlineData("The Grand Canyon's south rim", 36.050, -112.120, 1950, 2250)]
    [InlineData("Denver", 39.739, -104.990, 1570, 1650)]
    [InlineData("Lake Titicaca", -15.85, -69.35, 3780, 3830)]
    [InlineData("Orlando", 28.50, -81.38, 15, 45)]
    public void PlacesStandAsHighAsTheyDo(string place, double latitude, double longitude, double least, double most) {

        var way = CelestialSystem.BodyFixedPoint(Earth, latitude * Math.PI / 180, longitude * Math.PI / 180, 0) / Earth.Radius;
        var height = Earth.GroundHeight(way);

        Assert.True(height >= least && height <= most, $"{place}: {height:F0} m");

    }

    private static TerrainNode NodeAt(double latitude, double longitude, int level) {

        var face = CubeSphere.Face(TerrainSites.Direction(latitude * Math.PI / 180, longitude * Math.PI / 180), out var u, out var v);

        return new TerrainNode(face, level, (int)((u + 1) / 2 * (1 << level)), (int)((v + 1) / 2 * (1 << level)));

    }

    // The Earth without its shortcuts.
    private sealed class Plain(ITerrain terrain) : ITerrain {

        public bool HasOcean => terrain.HasOcean;
        public double MinHeight => terrain.MinHeight;
        public double MaxHeight => terrain.MaxHeight;
        public IReadOnlyList<TerrainSite> Sites => terrain.Sites;

        public TerrainSample Sample(double3 direction, double resolution) => terrain.Sample(direction, resolution);

        public TerrainSample Shape(double3 direction, double resolution) => new();

        public double Height(double3 direction, double resolution) => terrain.Height(direction, resolution);

    }

    // In from the Atlantic onto Cocoa Beach at many places, as coarse samples miss a thin beach at any one, and over the Banana River behind it.
    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(300)]
    public void LagoonsHaveMudAndTheOceanSand(double resolution) {

        var palette = new TerrainPalette(Earth.TerrainData!);
        var (lagoon, beach, ocean, shelter) = (0f, 0f, 1f, 0f);

        TerrainSample At(double latitude, double longitude, out float sand) {

            var direction = TerrainSites.Direction(latitude * Math.PI / 180, longitude * Math.PI / 180);
            var sample = Earth.Terrain!.Sample(direction, resolution);

            palette.Surface(sample, direction, 0, out var weights);
            sand = weights[(int)TerrainChannel.Beach];

            return sample;

        }

        for (var latitude = 28.3; latitude < 28.38; latitude += 0.002) {

            var longitude = -80.55;

            while (At(latitude, longitude, out var floor).Water >= 0.5f) {

                ocean = Math.Min(ocean, floor);
                longitude -= 0.0002;

            }

            shelter = Math.Max(shelter, At(latitude, longitude, out var sand).Shelter);
            beach = Math.Max(beach, sand);

        }

        for (var longitude = -80.655; longitude < -80.63; longitude += 0.0002) {

            lagoon = At(28.33, longitude, out var floor).Water >= 0.5f ? Math.Max(lagoon, floor) : lagoon;

        }

        Assert.True(lagoon < 0.1f && beach > 0.8f && ocean > 0.9f && shelter < 0.1f, $"lagoon {lagoon:F2}, beach {beach:F2}, ocean {ocean:F2}, shelter {shelter:F2}");

    }

    // A hundred metres across, and four hundred from the ocean at Cape Canaveral.
    [Fact]
    public void PondsBehindABeachAreSheltered() {

        var pond = Earth.Terrain!.Sample(TerrainSites.Direction(28.4037 * Math.PI / 180, -80.5952 * Math.PI / 180), 10);

        Assert.True(pond.Water >= 0.5f && pond.Shelter > 0.9f, $"water {pond.Water:F2}, shelter {pond.Shelter:F2}");

    }

    [Fact]
    public void OpenSeaLooksAsItWouldInFull() {

        var palette = new TerrainPalette(Earth.TerrainData!);
        var node = NodeAt(30, -60, 10);
        var quick = new byte[TerrainMapBuilder.TotalBytes];
        var full = new byte[TerrainMapBuilder.TotalBytes];

        new TerrainMapBuilder().Build(Earth.Terrain!, palette, Earth.Radius, node, quick);
        new TerrainMapBuilder().Build(new Plain(Earth.Terrain!), palette, Earth.Radius, node, full);

        // The first map is the sea bed's slope, which the shortcut leaves flat.
        Assert.Equal(full[TerrainMapBuilder.MapBytes..], quick[TerrainMapBuilder.MapBytes..]);

    }

    [Theory]
    [InlineData(45.9, 7.6, 6)]
    [InlineData(45.9, 7.6, 13)]
    [InlineData(28.6, -80.6, 11)]
    public void GridsHoldWhatTheirPointsDo(double latitude, double longitude, int level) {

        const int width = 41;
        var node = NodeAt(latitude, longitude, level);
        var ways = Enumerable.Range(0, width * width).Select(i => CubeSphere.Direction(node.Face, node.U0 + i % width * node.Size / 128, node.V0 + i / width * node.Size / 128)).ToArray();
        var resolution = CubeSphere.EdgeLength(node, Earth.Radius) / 128;
        var samples = new TerrainSample[ways.Length];

        Earth.Terrain!.Fill(ways, width, resolution, samples);

        for (var i = 0; i < ways.Length; i++) {

            var alone = Earth.Terrain!.Sample(ways[i], resolution);

            Assert.Equal(alone.Height, samples[i].Height);
            Assert.Equal(alone.ShoreDistance, samples[i].ShoreDistance);
            Assert.Equal(alone.Canopy, samples[i].Canopy);
            Assert.Equal(alone.Temperature, samples[i].Temperature, 0.5f);
            Assert.Equal(alone.Moisture, samples[i].Moisture, 0.05f);

            for (var c = 0; c < 3; c++) {

                Assert.Equal(alone.Tone[c], samples[i].Tone[c], 0.15f);

            }

        }

    }

    [Fact]
    public void ChunkTexturesMeetAcrossTheirEdges() {

        var palette = new TerrainPalette(Earth.TerrainData!);
        var site = Earth.Terrain!.Sites[0].Direction;
        var face = CubeSphere.Face(site, out var u, out var v);
        const int level = 12;
        var x = (int)((u + 1) / 2 * (1 << level));
        var y = (int)((v + 1) / 2 * (1 << level));
        var builder = new TerrainMapBuilder();
        var left = new byte[TerrainMapBuilder.TotalBytes];
        var right = new byte[TerrainMapBuilder.TotalBytes];

        builder.Build(Earth.Terrain!, palette, Earth.Radius, new TerrainNode(face, level, x, y), left);

        // Measured tiles stay in memory once they are read, so only the second time shows what a build itself takes.
        builder.Build(Earth.Terrain!, palette, Earth.Radius, new TerrainNode(face, level, x + 1, y), right);

        var before = GC.GetAllocatedBytesForCurrentThread();

        builder.Build(Earth.Terrain!, palette, Earth.Radius, new TerrainNode(face, level, x + 1, y), right);

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 4096);

        // The tone is stored plain; the left chunk's border holds the right one's first texels.
        const int side = TerrainMapBuilder.ToneSide;
        const int border = TerrainMapBuilder.Border / 2;
        var tone = TerrainMapBuilder.Maps * TerrainMapBuilder.MapBytes;

        for (var row = 0; row < side; row++) {

            for (var i = 0; i < 2 * border; i++) {

                for (var c = 0; c < 3; c++) {

                    var a = left[tone + (row * side + side - 2 * border + i) * 4 + c];
                    var b = right[tone + (row * side + i) * 4 + c];

                    Assert.True(Math.Abs(a - b) <= 1, $"row {row}, texel {i}: {a} and {b}");

                }

            }

        }

    }

}
