using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Tests;

public class TerrainTests {

    private static readonly CelestialSystem System = TestData.EarthMoon();

    private static CelestialBody Earth => System.Root;

    private static CelestialBody Moon => System.Find("Moon")!;

    [Theory]
    [InlineData(0)]
    [InlineData(218)]
    public void SitesFaceTheirBearing(double bearing) {

        var site = Earth.Terrain!.Sites.First(s => s.Name == "Space Launch Complex 40");
        var frame = TerrainSites.Frame(site.Direction, bearing);
        var east = double3.Normalize(double3.Cross(double3.UnitY, site.Direction));
        var north = double3.Cross(site.Direction, east);
        var (sine, cosine) = Math.SinCos(bearing * Math.PI / 180);

        Assert.Equal(1, double3.Dot(frame * double3.UnitY, site.Direction), 9);
        Assert.Equal(-1, double3.Dot(frame * double3.UnitZ, north * cosine + east * sine), 9);

    }

    private static IEnumerable<double3> Directions(int count, int seed) {

        var random = new Random(seed);

        for (var i = 0; i < count; i++) {

            var z = random.NextDouble() * 2 - 1;
            var angle = random.NextDouble() * Math.Tau;
            var r = Math.Sqrt(1 - z * z);

            yield return new double3(r * Math.Cos(angle), z, r * Math.Sin(angle));

        }

    }

    [Fact]
    public void HeightsAreDeterministicAndContinuous() {

        var a = Earth.Terrain!;
        var b = TestData.EarthMoon().Root.Terrain!;

        foreach (var direction in Directions(200, 1)) {

            var h = a.Height(direction, 1);

            Assert.Equal(h, b.Height(direction, 1));

            // One metre along the surface never moves the ground by more than a steep cliff would.
            var tangent = double3.Normalize(double3.Cross(direction, double3.UnitY));
            var step = double3.Normalize(direction + tangent / Earth.Radius);

            Assert.True(Math.Abs(a.Height(step, 1) - h) < 3, $"jump of {Math.Abs(a.Height(step, 1) - h):F2} m");

        }

    }

    [Fact]
    public void HeightsStayWithinTheAdvertisedBounds() {

        foreach (var body in new[] { Earth, Moon }) {

            var terrain = body.Terrain!;

            foreach (var direction in Directions(2000, 2)) {

                var h = terrain.Height(direction, 50);

                Assert.InRange(h, terrain.MinHeight, terrain.MaxHeight);

            }

        }

    }

    [Fact]
    public void LaunchSiteIsFlatAndAboveTheSea() {

        var terrain = Earth.Terrain!;
        var site = terrain.Sites[0];
        var ground = site.Height + (Earth.TerrainData!.Sites[0].Pit?.Depth ?? 0);

        Assert.True(ground >= 6);
        Assert.True(terrain.Height(site.Direction, 0.25) > 0);

        var east = double3.Normalize(double3.Cross(double3.UnitY, site.Direction));
        var north = double3.Cross(site.Direction, east);

        for (var i = 0; i < 32; i++) {

            var angle = i * Math.Tau / 32;
            var offset = (east * Math.Cos(angle) + north * Math.Sin(angle)) * (site.Radius * 0.95 / Earth.Radius);

            Assert.Equal(ground, terrain.Height(double3.Normalize(site.Direction + offset), 0.25), 1e-6);

        }

    }

    [Fact]
    public void ChunkEdgesMatchTheirNeighbours() {

        var palette = new TerrainPalette(Moon.TerrainData!);
        var builder = new TerrainChunkBuilder();
        var left = new TerrainVertex[TerrainChunkBuilder.VertexCount];
        var right = new TerrainVertex[TerrainChunkBuilder.VertexCount];

        var a = builder.Build(Moon.Terrain!, palette, Moon.Radius, new TerrainNode(4, 6, 20, 31), left);
        var b = builder.Build(Moon.Terrain!, palette, Moon.Radius, new TerrainNode(4, 6, 21, 31), right);

        const int side = TerrainChunkBuilder.Side;

        for (var y = 0; y < side; y++) {

            var p = a.Center + Double(left[y * side + side - 1].Position);
            var q = b.Center + Double(right[y * side].Position);

            Assert.True((p - q).Length() < 0.5, $"row {y}: edges {(p - q).Length():F3} m apart");

        }

    }

    [Fact]
    public void PaletteWeightsReproduceTheSurfaceColour() {

        foreach (var body in new[] { Earth, Moon }) {

            var palette = new TerrainPalette(body.TerrainData!);

            foreach (var direction in Directions(200, 7)) {

                var sample = body.Terrain!.Sample(direction, 100);
                var surface = palette.Surface(sample, direction, 0.2f, out var weights);

                var sum = 0.0f;
                var color = float3.Zero;

                for (var i = 0; i < TerrainWeights.Count; i++) {

                    sum += weights[i];
                    color += palette.ChannelColor((TerrainChannel)i) * weights[i];

                }

                if (body == Earth) {

                    color *= sample.Tone;

                }

                Assert.Equal(1.0f, sum, 1e-6f);
                Assert.Equal(surface.X, color.X, 1e-6f);
                Assert.Equal(surface.Y, color.Y, 1e-6f);
                Assert.Equal(surface.Z, color.Z, 1e-6f);

            }

        }

    }

    [Fact]
    public void QuadtreeCoversTheSphereFromAfar() {

        var source = new AllReady(Earth.Radius);
        var quadtree = new TerrainQuadtree(Earth.Terrain!, Earth.Radius, TerrainChunkBuilder.Quads);

        quadtree.Update(new double3(0, 0, 40 * Earth.Radius), source);

        var area = 0.0;

        foreach (var node in quadtree.Selected) {

            area += node.Size * node.Size;

        }

        // Each face has area 4; from this far only the face fully behind the planet is beyond the horizon.
        Assert.InRange(area, 8, 20);
        Assert.True(quadtree.Culled >= 1);
        Assert.True(quadtree.DeepestLevel <= 2);

    }

    [Fact]
    public void QuadtreeDrawsParentsUntilChildrenAreBuilt() {

        var source = new RootsOnly();
        var quadtree = new TerrainQuadtree(Earth.Terrain!, Earth.Radius, TerrainChunkBuilder.Quads);

        quadtree.Update(new double3(Earth.Radius + 1000, 0, 0), source);

        Assert.Equal(6, quadtree.Count + quadtree.Culled);
        Assert.True(source.Requests is > 0 and <= 24);

    }

    [Fact]
    public void TerrainSamplingAndSelectionDoNotAllocate() {

        var palette = new TerrainPalette(Moon.TerrainData!);
        var builder = new TerrainChunkBuilder();
        var vertices = new TerrainVertex[TerrainChunkBuilder.VertexCount];
        var quadtree = new TerrainQuadtree(Earth.Terrain!, Earth.Radius, TerrainChunkBuilder.Quads);
        var source = new AllReady(Earth.Radius);
        var camera = Earth.Terrain!.Sites[0].Direction * (Earth.Radius + 500);

        // Twice over, as measured tiles stay in memory once they are read.
        builder.Build(Moon.Terrain!, palette, Moon.Radius, new TerrainNode(1, 8, 3, 4), vertices);
        builder.Build(Moon.Terrain!, palette, Moon.Radius, new TerrainNode(1, 8, 3, 5), vertices);
        quadtree.Update(camera, source);
        System.SurfaceAltitude(Earth.Index, camera, 0);

        var before = GC.GetAllocatedBytesForCurrentThread();

        builder.Build(Moon.Terrain!, palette, Moon.Radius, new TerrainNode(1, 8, 3, 5), vertices);
        quadtree.Update(camera, source);
        System.SurfaceAltitude(Earth.Index, camera, 0);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

    }

    private static double3 Double(float3 v) => new(v.X, v.Y, v.Z);

    private sealed class AllReady : ITerrainChunkSource {

        private readonly double _radius;

        public AllReady(double radius) {

            _radius = radius;

        }

        public bool TryGetBounds(in TerrainNode node, out TerrainBounds bounds) {

            bounds = new TerrainBounds(CubeSphere.Center(node) * _radius, CubeSphere.EdgeLength(node, _radius) * 0.75);

            return true;

        }

        public bool Request(in TerrainNode node) => false;

    }

    private sealed class RootsOnly : ITerrainChunkSource {

        public int Requests { get; private set; }

        public bool TryGetBounds(in TerrainNode node, out TerrainBounds bounds) {

            bounds = new TerrainBounds(CubeSphere.Center(node) * 6371000, 1e7);

            return node.Level == 0;

        }

        public bool Request(in TerrainNode node) {

            Requests++;

            return true;

        }

    }

    // From orbit a texel is wider than the metres paving is known in, and whole continents would turn to asphalt.
    [Fact]
    public void GroundWithoutPavingIsFarFromItAtAnyScale() {

        var paving = new Paving();

        Assert.Equal(-1, Paving.Near(paving.Asphalt, 100_000));
        Assert.Equal(0, paving.Share(paving.Gravel, 10_000));

    }

    // Neighbours each fill the water in, and the second must not take the first one's fill for a cliff.
    [Fact]
    public void OverlappingSitesSlopeDownToTheWater() {

        const double Radius = 6_371_000;
        const double Step = 1;

        SiteData[] data = [

            new() { Name = "First", LongitudeDeg = 0, Radius = 150, Blend = 800, Level = 12 },
            new() { Name = "Second", LongitudeDeg = 0.005, Radius = 150, Blend = 800, Level = 9 },

        ];

        var sites = new TerrainSites(data, Radius, ocean: true, _ => -2);
        var before = 0.0;
        var wet = false;

        for (var north = 0.0; north < 1_500; north += Step) {

            var sample = new TerrainSample { Height = -2, Water = 1, Ocean = 1, ShoreDistance = -200, Cover = TerrainCover.Ocean };

            sites.Apply(TerrainSites.Direction(north / Radius, 0), ref sample);

            Assert.True(north == 0 || Math.Abs(sample.Height - before) < 0.7 * Step, $"Drops {before - sample.Height:F2} m at {north} m");
            Assert.Equal(sample.Water >= 0.5f, sample.Height < 0);
            Assert.Equal(sample.Water >= 0.5f, sample.ShoreDistance < 0);

            before = sample.Height;
            wet = sample.Water >= 0.5f;

        }

        Assert.True(wet);

    }

}
