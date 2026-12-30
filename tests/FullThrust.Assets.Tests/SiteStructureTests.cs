using FullThrust.Core.Terrain;
using FullThrust.Core.Bodies;

namespace FullThrust.Assets.Tests;

public class SiteStructureTests {

    // Built by each developer from mods that may not be redistributed, so a fresh clone lacks them.
    private static readonly string[] Private = ["site/pad-b/", "site/falcon/", "site/drone-ship/", "site/jacklyn/", "site/lc-36/", "site/launch-site-one/", "site/lc-39a-apollo/", "site/lc-39a-shuttle/", "site/lc-39b/", "site/slc-41/", "site/lc-96b/", "site/baikonur/", "site/grounds/"];

    // Metres a slab's skirt may go down into the ground.
    private const double Foundation = 7;

    [Fact]
    public void SiteStructuresLoadAndStandOnTheirPlateau() {

        var data = CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "celestial", "earth-moon.json")));
        var sites = data.Bodies.SelectMany(b => b.Terrain?.Sites ?? []).ToList();
        var structures = sites.SelectMany(s => s.Structures.Select(structure => (Site: s, Structure: structure))).ToList();

        Assert.NotEmpty(structures);

        foreach (var (site, structure) in structures) {

            Assert.Equal(3, structure.Position.Length);
            Assert.True(structure.Count > 0);

            // The ground is level all along a runway, so only what lies past its ends counts.
            var strip = structure.OnRunway ? site.Runway : null;
            var along = strip is null ? structure.Position[0] : structure.Position[0] - Math.Clamp(structure.Position[0], -strip.Overrun, strip.Length + strip.Overrun);

            Assert.True(!structure.OnRunway || strip is not null, $"{site.Name} has no runway for {structure.Model}.");
            Assert.True(Math.Sqrt(along * along + structure.Position[2] * structure.Position[2]) < site.Radius, $"{structure.Model} is off {site.Name}'s level ground.");

            Assert.True(structure.Lamps.Length == 0 || StripLamps.Of(structure.Lamps, site.Runway).Count > 0, $"{structure.Model} has no lamps.");

            foreach (var motion in structure.Motions) {

                Assert.Contains(site.Mount!.Channels, c => c.Name == motion.Channel);
                Assert.True(motion.Axis.Any(a => a != 0), $"{structure.Model} turns about nothing.");

            }

            var file = Path.Combine(AppContext.BaseDirectory, "data", "models", structure.Model);

            if (Array.Exists(Private, p => structure.Model.StartsWith(p, StringComparison.Ordinal)) && !File.Exists(file)) {

                continue;

            }

            var model = GltfModelLoader.Load(file);

            Assert.True(model.TriangleCount > 0, structure.Model);

            // Nothing hangs below the terrain further than a foundation would.
            Assert.True(structure.Position[1] + model.BoundsMin.Y > -Foundation, $"{structure.Model} reaches {structure.Position[1] + model.BoundsMin.Y:F1} m.");

        }

    }

}
