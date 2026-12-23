using Brutal.Numerics;

namespace FullThrust.Assets.Tests;

public class ModelCookerTests {

    [Fact]
    public void CompactDropsUnusedAndRepeatedVerticesWithoutMovingAnything() {

        var model = Pipe();
        var corners = Corners(model);
        var needed = corners.Distinct().Count();

        // As a loader does when every primitive brings the whole shared buffer along.
        model.Vertices = [.. model.Vertices, .. model.Vertices, new MeshVertex(new float3(9, 9, 9), new float3(0, 1, 0), default)];

        for (var i = 0; i < model.Indices.Length; i += 2) {

            model.Indices[i] += (uint)(model.Vertices.Length / 2);

        }

        MeshCooker.Compact(model);

        Assert.Equal(corners, Corners(model));
        Assert.Equal(needed, model.Vertices.Length);

    }

    [Fact]
    public void PartsCoverEveryTriangleAndLevelsOnlyGetCoarser() {

        var model = Pipe();
        var triangles = model.TriangleCount;
        var cooked = ModelCooker.Cook(model, true);

        Assert.Equal(triangles * 3, cooked.Parts.Sum(p => cooked.Levels[p.FirstLevel].IndexCount));

        foreach (var part in cooked.Parts) {

            for (var i = 1; i < part.LevelCount; i++) {

                var (finer, coarser) = (cooked.Levels[part.FirstLevel + i - 1], cooked.Levels[part.FirstLevel + i]);

                Assert.True(coarser.IndexCount < finer.IndexCount);
                Assert.True(coarser.Error > finer.Error);

            }

        }

        Assert.All(cooked.Model.Indices, i => Assert.True(i < cooked.Model.Vertices.Length));

    }

    [Fact]
    public void CoarseTilesStayOverTheHullTheyCover() {

        var mesh = new MeshBuilder();
        var hull = mesh.AddMaterial(new MaterialData { Name = "hull" });
        var tiles = mesh.AddMaterial(new MaterialData { Name = "tiles" });

        mesh.Cylinder(4.5f, -10, 10, hull, 256);
        mesh.Cylinder(4.53f, -10, 10, tiles, 256);

        var cooked = ModelCooker.Cook(mesh.Build("shells"), true);
        var levels = cooked.Parts.Min(p => p.LevelCount);

        Assert.True(levels > 2);

        for (var level = 1; level < levels; level++) {

            float[] Radii(int material, bool middles) => [.. cooked.Parts.Where(p => p.Material == material).SelectMany(p => {

                var run = cooked.Levels[p.FirstLevel + level];

                return cooked.Model.Indices.Skip(run.FirstIndex).Take(run.IndexCount).Select(i => cooked.Model.Vertices[i]).Chunk(3);

            }).Where(t => t.All(v => MathF.Abs(v.Normal.Y) < 0.5f)).SelectMany(t => middles ? [Radius((t[0].Position + t[1].Position + t[2].Position) / 3)] : t.Select(v => Radius(v.Position)))];

            var over = Radii(tiles, true);

            Assert.NotEmpty(over);
            Assert.True(Radii(hull, false).Max() < over.Min(), $"Level {level}: the hull reaches {Radii(hull, false).Max()} under tiles down to {over.Min()}.");

        }

    }

    private static float Radius(float3 p) => MathF.Sqrt(p.X * p.X + p.Z * p.Z);

    [Fact]
    public void ACachedModelReadsBackAsItWasCooked() {

        var folder = Path.Combine(Path.GetTempPath(), $"fullthrust-{Guid.NewGuid():N}");
        var root = DerivedCache.Root;

        Directory.CreateDirectory(folder);
        DerivedCache.Root = Path.Combine(folder, "cache");

        try {

            var path = Path.Combine(folder, "pipe.glb");

            GltfModelWriter.WriteGlb(Pipe(), path);

            var cooked = ModelCooker.Load(path, true);
            var cached = ModelCooker.Load(path, true);

            Assert.NotSame(cooked, cached);
            Assert.Equal(cooked.Model.Vertices, cached.Model.Vertices);
            Assert.Equal(cooked.Model.Indices, cached.Model.Indices);
            Assert.Equal(cooked.Parts, cached.Parts);
            Assert.Equal(cooked.Levels, cached.Levels);
            Assert.Equal(cooked.MeshParts, cached.MeshParts);
            Assert.Equal(cooked.Model.Materials[0].BaseColor, cached.Model.Materials[0].BaseColor);
            Assert.Equal(cooked.Textures[0].Load(), cached.Textures[0].Load());

        } finally {

            DerivedCache.Root = root;
            Directory.Delete(folder, true);

        }

    }

    private static ModelData Pipe() {

        var mesh = new MeshBuilder();
        var pixels = Enumerable.Range(0, 8 * 8 * 4).Select(i => (byte)(i % 4 == 3 ? 255 : i)).ToArray();
        var texture = mesh.AddTexture(new TextureData { Name = "ramp", Width = 8, Height = 8, Pixels = pixels, Srgb = true });
        var paint = mesh.AddMaterial(new MaterialData { Name = "paint", BaseColor = new float4(0.5f, 0.6f, 0.7f, 1), BaseColorTexture = texture });

        mesh.Cylinder(1, -2, 2, paint, 256);

        return mesh.Build("pipe");

    }

    private static MeshVertex[] Corners(ModelData model) => model.Indices.Select(i => model.Vertices[i]).ToArray();

}
