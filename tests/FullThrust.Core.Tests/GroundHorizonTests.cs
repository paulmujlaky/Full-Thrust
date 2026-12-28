using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class GroundHorizonTests {

    private const double Radius = 6_371_000;
    private const int Side = TerrainChunkBuilder.Side;

    private static readonly CelestialSystem System = TestData.EarthMoon();

    private static CelestialBody Earth => System.Find("Earth")!;

    // Land whose height follows from metres east of a meridian alone.
    private sealed class Profile(Func<double, double> height) : ITerrain {

        public bool HasOcean => true;
        public double MinHeight => 0;
        public double MaxHeight => 5000;
        public IReadOnlyList<TerrainSite> Sites => [];

        public TerrainSample Sample(double3 direction, double resolution) => new() { Height = Height(direction, resolution), ShoreDistance = TerrainSample.FarShore };

        public double Height(double3 direction, double resolution) => height(East(direction));

    }

    // Near the equator, on the face whose axis is +Z.
    private static double East(double3 direction) => Math.Atan2(direction.X, direction.Z) * Radius;

    private static double3 At(double east) => new(Math.Sin(east / Radius), 0, Math.Cos(east / Radius));

    private static TerrainNode NodeAt(double3 direction, int level) {

        var face = CubeSphere.Face(direction, out var u, out var v);

        return new TerrainNode(face, level, (int)((u + 1) / 2 * (1 << level)), (int)((v + 1) / 2 * (1 << level)));

    }

    private static uint[] Ground(ITerrain terrain, double radius, in TerrainNode node) {

        var vertices = new TerrainVertex[TerrainChunkBuilder.VertexCount];

        new TerrainChunkBuilder().Build(terrain, new TerrainPalette(Earth.TerrainData!), radius, node, vertices);

        return vertices.Take(TerrainChunkBuilder.GridVertices).Select(v => v.Ground).ToArray();

    }

    // A sea whose straight shore runs under a cliff 900 m high.
    private sealed class Coast(double shore) : ITerrain {

        public bool HasOcean => true;
        public double MinHeight => -100;
        public double MaxHeight => 900;
        public IReadOnlyList<TerrainSite> Sites => [];

        public TerrainSample Sample(double3 direction, double resolution) {

            var inland = East(direction) - shore;
            var wet = inland < 0 ? 1 : 0;

            return new() { Height = inland < 0 ? 0.03 * inland : 900 * Ramp(0, 300, inland), ShoreDistance = (float)Math.Max(inland, -320), Ocean = wet, Water = wet };

        }

        public double Height(double3 direction, double resolution) => Sample(direction, resolution).Height;

    }

    [Theory]
    [InlineData(13)]
    [InlineData(15)]
    public void MeasuredBedMeetsTheOpenSea(int level) {

        // The shore stands 350 m east of a chunk's eastern edge, so that chunk is open and the next is measured.
        var open = NodeAt(At(20_000), level);
        var edge = East(CubeSphere.Direction(open.Face, open.U0 + open.Size, open.V0));
        var coast = new Coast(edge + 350);
        var west = Ground(coast, Radius, open);
        var east = Ground(coast, Radius, open with { X = open.X + 1 });
        var lowest = 255;

        for (var y = 0; y < Side; y++) {

            Assert.Equal(255, Byte(west[y * Side], 0));
            Assert.True(Math.Abs(Byte(west[y * Side + Side - 1], 0) - Byte(east[y * Side], 0)) <= 1);
            Assert.True(Math.Abs(Byte(west[y * Side + Side - 1], 2) - Byte(east[y * Side], 2)) <= 1);

            for (var x = 0; x < Side; x++) {

                lowest = Math.Min(lowest, Byte(east[y * Side + x], 0));

            }

        }

        // What the ease has to bridge.
        Assert.True(lowest < 220, $"{lowest}");

    }

    // Open sky and rock supply at a place, from the vertex of a chunk nearest to it.
    private static (double Sky, double Rock) Seen(ITerrain terrain, double east, int level) {

        var way = At(east);
        var node = NodeAt(way, level);

        CubeSphere.Face(way, out var u, out var v);

        var x = (int)Math.Round((u - node.U0) / node.Size * TerrainChunkBuilder.Quads);
        var y = (int)Math.Round((v - node.V0) / node.Size * TerrainChunkBuilder.Quads);
        var ground = Ground(terrain, Radius, node)[y * Side + x];

        return (Byte(ground, 0) / 255.0, Byte(ground, 1) / 255.0);

    }

    private static int Byte(uint ground, int index) => (int)(ground >> 8 * index & 255);

    private static double Ramp(double from, double to, double x) => Math.Clamp((x - from) / (to - from), 0, 1);

    [Fact]
    public void ValleysSeeLessSkyThanTheLandRoundThem() {

        // A trough 1.2 km deep and 3 km from rim to rim, 20 km east of the meridian.
        var valley = new Profile(e => 1200 * Ramp(200, 1500, Math.Abs(e - 20_000)));

        foreach (var level in new[] { 12, 13, 15, 17 }) {

            var floor = Seen(valley, 20_000, level).Sky;
            var plain = Seen(valley, 26_000, level).Sky;

            Assert.InRange(floor, 0.3, 0.75);
            Assert.True(plain > 0.97, $"level {level}: {plain:F2} on the plain");

        }

        // Chunks fine enough to read every grid agree.
        Assert.Equal(Seen(valley, 20_000, 14).Sky, Seen(valley, 20_000, 17).Sky, 0.03);

    }

    [Fact]
    public void SlopesAndTheRoundGroundHideNothing() {

        Assert.True(Seen(new Profile(_ => 100), 5000, 14).Sky > 0.995);

        // An even slope sees all there is above it.
        Assert.True(Seen(new Profile(e => 0.5 * e), 40_000, 14).Sky > 0.97);

    }

    [Fact]
    public void RockLiesBelowCliffsAndNotAboveThem() {

        // Seen from the west: a gentle apron, a wall 400 m high, and a plateau.
        var wall = new Profile(e => 0.3 * Ramp(17_000, 20_000, e) * 3000 + 400 * Ramp(20_000, 20_200, e));

        Assert.True(Seen(wall, 19_900, 15).Rock > 0.8);
        Assert.True(Seen(wall, 20_100, 15).Rock < 0.1);
        Assert.True(Seen(wall, 20_500, 15).Rock < 0.02);

        // Too far off, and with nothing but gentle ground above.
        Assert.True(Seen(wall, 18_500, 15).Rock < 0.02);
        Assert.True(Seen(new Profile(e => 0.5 * e), 40_000, 15).Rock < 0.02);

        // A ridge between the wall and the slope catches it all.
        var ridge = new Profile(e => 400 * Ramp(20_000, 20_200, e) + 80 * Math.Max(1 - Math.Abs(e - 19_850) / 100, 0));

        Assert.True(Seen(ridge, 19_650, 15).Rock < 0.1);

    }

    public static TheoryData<double, double, int> Rugged() => new() {

        { 45.98, 7.66, 9 },
        { 45.98, 7.66, 12 },
        { 45.98, 7.66, 14 },
        { 46.58, 7.91, 16 },
        { 36.1, -112.1, 13 },

    };

    [Theory]
    [MemberData(nameof(Rugged))]
    public void NeighboursAgreeAlongTheirEdges(double latitude, double longitude, int level) {

        var node = NodeAt(TerrainSites.Direction(latitude * Math.PI / 180, longitude * Math.PI / 180), level);
        var here = Ground(Earth.Terrain!, Earth.Radius, node);
        var right = Ground(Earth.Terrain!, Earth.Radius, node with { X = node.X + 1 });
        var above = Ground(Earth.Terrain!, Earth.Radius, node with { Y = node.Y + 1 });

        for (var i = 0; i < Side; i++) {

            Assert.Equal(here[i * Side + Side - 1], right[i * Side]);
            Assert.Equal(here[(Side - 1) * Side + i], above[i]);

        }

    }

    [Theory]
    [MemberData(nameof(Rugged))]
    public void ChunksSlideOntoWhatTheirParentsShow(double latitude, double longitude, int level) {

        var node = NodeAt(TerrainSites.Direction(latitude * Math.PI / 180, longitude * Math.PI / 180), level);
        var child = Ground(Earth.Terrain!, Earth.Radius, node);
        var parent = Ground(Earth.Terrain!, Earth.Radius, node.Parent);

        for (var y = 0; y < Side; y += 2) {

            for (var x = 0; x < Side; x += 2) {

                var shown = parent[((node.Y & 1) * TerrainChunkBuilder.Quads + y) / 2 * Side + ((node.X & 1) * TerrainChunkBuilder.Quads + x) / 2];

                for (var k = 0; k < 2; k++) {

                    Assert.True(Math.Abs(Byte(child[y * Side + x], 2 + k) - Byte(shown, k)) <= 1, $"{x}, {y}: {Byte(child[y * Side + x], 2 + k)} for {Byte(shown, k)}");

                }

            }

        }

    }

    [Theory]
    [InlineData(10)]
    [InlineData(13)]
    [InlineData(15)]
    public void CubeFacesAgreeAlongTheirSeams(int level) {

        // Where the face about +Z meets the one about +X, with hills of every size across it.
        var hills = new Bumps();
        var last = (1 << level) - 1;
        var row = (int)(0.7 * last);
        var near = Ground(hills, Radius, new TerrainNode(4, level, last, row));
        var far = Ground(hills, Radius, new TerrainNode(0, level, 0, row));

        for (var i = 0; i < Side; i++) {

            var a = near[i * Side + Side - 1];
            var b = far[i * Side];

            Assert.True(Math.Abs(Byte(a, 0) - Byte(b, 0)) <= 5, $"row {i}: sky {Byte(a, 0)} and {Byte(b, 0)}");
            Assert.True(Math.Abs(Byte(a, 1) - Byte(b, 1)) <= 26, $"row {i}: rock {Byte(a, 1)} and {Byte(b, 1)}");

        }

    }

    private sealed class Bumps : ITerrain {

        public bool HasOcean => true;
        public double MinHeight => 0;
        public double MaxHeight => 9000;
        public IReadOnlyList<TerrainSite> Sites => [];

        public TerrainSample Sample(double3 direction, double resolution) => new() { Height = Height(direction, resolution), ShoreDistance = TerrainSample.FarShore };

        public double Height(double3 direction, double resolution) {

            var sum = 3000.0;

            for (var wavelength = 12_000.0; wavelength > 150; wavelength /= 2) {

                sum += 0.18 * wavelength * Noise.Band(wavelength, resolution) * LatticeNoise.Gradient(direction * (Radius / wavelength), 7);

            }

            return sum;

        }

    }

    [Fact]
    public void MoonCratersDarkenTheirFloorsAndShedNothing() {

        var moon = System.Find("Moon")!;
        var tycho = Ground(moon.Terrain!, moon.Radius, NodeAt(CelestialSystem.BodyFixedPoint(moon, -43.3 * Math.PI / 180, -11.36 * Math.PI / 180, 0) / moon.Radius, 9));

        Assert.True(tycho.Min(g => Byte(g, 0)) < 240);
        Assert.All(tycho, g => Assert.Equal(0, Byte(g, 1)));

    }

    [Fact]
    public void OpenSeaIsFullyLit() {

        var vertices = new TerrainVertex[TerrainChunkBuilder.VertexCount];

        new TerrainChunkBuilder().Build(Earth.Terrain!, new TerrainPalette(Earth.TerrainData!), Earth.Radius, NodeAt(TerrainSites.Direction(30 * Math.PI / 180, -60 * Math.PI / 180), 12), vertices);

        Assert.All(vertices, v => Assert.Equal(255, Byte(v.Ground, 0)));

    }

}
