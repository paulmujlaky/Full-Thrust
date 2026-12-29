using System.Diagnostics;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;
using Xunit.Abstractions;

namespace FullThrust.Core.Tests;

public class MoonTerrainTests(ITestOutputHelper output) {

    private const double Latitude = 0.674;
    private const double Longitude = 23.473;

    // Metres from a lander's middle to its feet.
    private const double Stance = 4.7;

    private static readonly CelestialBody Moon = TestData.EarthMoon().Find("Moon")!;

    private static double3 Way(double latitude, double longitude) => CelestialSystem.BodyFixedPoint(Moon, latitude * Math.PI / 180, longitude * Math.PI / 180, 0) / Moon.Radius;

    private static double3 Beside(double3 way, double east, double north) {

        var right = double3.Normalize(double3.Cross(double3.UnitY, way));

        return double3.Normalize(way + (right * east + double3.Cross(way, right) * north) / Moon.Radius);

    }

    // Degrees the ground leans under four feet, and metres the worst foot stands off their plane.
    private static (double Lean, double Step) Stand(double3 way) {

        var e = Moon.GroundHeight(Beside(way, Stance, 0));
        var w = Moon.GroundHeight(Beside(way, -Stance, 0));
        var n = Moon.GroundHeight(Beside(way, 0, Stance));
        var s = Moon.GroundHeight(Beside(way, 0, -Stance));

        return (Math.Atan(Math.Sqrt((e - w) * (e - w) + (n - s) * (n - s)) / (2 * Stance)) * 180 / Math.PI, Math.Abs(e + w - n - s) / 4);

    }

    [Fact]
    public void StandsAsHighAsMeasured() {

        Assert.InRange(Moon.GroundHeight(Way(Latitude, Longitude)), -1935, -1920);

        // The far side's highlands, and the floor of the South Pole-Aitken basin.
        Assert.InRange(Moon.GroundHeight(Way(5.4, -158.6), 200), 9500, 11200);
        Assert.InRange(Moon.GroundHeight(Way(-70.4, -172.5), 200), -9300, -8000);

    }

    [Fact]
    public void LetsALanderStandAtTranquility() {

        var site = Way(Latitude, Longitude);
        var (lean, step) = Stand(site);

        output.WriteLine($"At the site: {lean:F1} degrees, {step:F2} m");
        Assert.True(lean < 4, $"{lean:F1} degrees");
        Assert.True(step < 0.3, $"{step:F2} m");

        // A landing some way off is nearly always as good.
        var leans = Directions(400, 60).Select(p => Stand(Beside(site, p.X, p.Y)).Lean).Order().ToArray();

        output.WriteLine($"Within 60 m: median {leans[200]:F1}, nine in ten under {leans[360]:F1}, worst {leans[^1]:F1} degrees");
        Assert.True(leans[360] < 6, $"{leans[360]:F1} degrees");

        // Rolling rather than graded flat.
        Assert.True(leans[200] > 0.5, $"{leans[200]:F1} degrees");

    }

    [Fact]
    public void PatchesMeetTheGroundRoundThem() {

        var site = Way(Latitude, Longitude);

        // Out over the edges of both patches.
        foreach (var (east, north) in new[] { (1.0, 0.0), (0.0, 1.0), (-0.7, -0.7) }) {

            var before = Moon.GroundHeight(site, 20);

            for (var distance = 20; distance < 60_000; distance += 20) {

                var height = Moon.GroundHeight(Beside(site, east * distance, north * distance), 20);

                Assert.True(Math.Abs(height - before) < 20, $"{height - before:F1} m step at {distance} m");
                before = height;

            }

        }

    }

    private static IEnumerable<double2> Directions(int count, double reach) {

        var random = new Random(count);

        return Enumerable.Range(0, count).Select(_ => new double2(random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1) * reach);

    }

}
