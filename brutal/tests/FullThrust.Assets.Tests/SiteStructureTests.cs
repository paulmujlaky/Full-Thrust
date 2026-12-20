using FullThrust.Core.Bodies;

namespace FullThrust.Assets.Tests;

public class SiteStructureTests {

    [Fact]
    public void SiteStructuresLoadAndStandOnTheirPlateau() {

        var data = CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "celestial", "earth-moon.json")));
        var sites = data.Bodies.SelectMany(b => b.Terrain?.Sites ?? []).ToList();
        var structures = sites.SelectMany(s => s.Structures.Select(structure => (Site: s, Structure: structure))).ToList();

        Assert.NotEmpty(structures);

        foreach (var (site, structure) in structures) {

            var model = GltfModelLoader.Load(Path.Combine(AppContext.BaseDirectory, "data", "models", structure.Model));

            Assert.True(model.TriangleCount > 0, structure.Model);
            Assert.InRange(model.BoundsMin.Y, -0.1f, 0.1f);

            Assert.Equal(3, structure.Position.Length);
            Assert.True(Math.Sqrt(structure.Position[0] * structure.Position[0] + structure.Position[2] * structure.Position[2]) < site.Radius, $"{structure.Model} is off {site.Name}'s level ground.");

        }

    }

}
