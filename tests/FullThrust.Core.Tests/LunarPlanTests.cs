using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;
using Xunit.Abstractions;

namespace FullThrust.Core.Tests;

// When a flight to the Moon leaves, and what is planned and said of it.
public class LunarPlanTests(ITestOutputHelper output) {

    private static MissionDesign Mission(params OrbitStepDesign[] more) => new() {

        Id = "moon",
        Name = "Moon",
        Site = "slc-40",
        Inclination = 32.5,
        Steps = [new OrbitStepDesign { Do = "reach", Perigee = 185_000, Apogee = 185_000 }, new OrbitStepDesign { Do = "moon", Minutes = 90, Hours = 73, Perigee = 111_000 }, .. more],

    };

    private static OrbitStepDesign Landing => new() { Do = "land", Latitude = 0.674, Longitude = 23.473, Hours = 21.6 };

    // A spacecraft of two stages on a launcher there is, made of what there is.
    private static (DesignLibrary Library, VehicleDesign Vehicle) Craft() {

        var library = DesignLibrary.Load(Path.Combine(AppContext.BaseDirectory, "data", "design"));
        var vehicle = StageBuilder.Copy(TestData.Catalog.Vehicle("falcon-9-expendable")!);

        foreach (var kind in new[] { "falcon-upper", "new-shepard-capsule" }) {

            var kit = StageBuilder.Copy(library.Kit(kind));

            (kit.Id, kit.Role) = ("craft-" + kind, "craft");
            library.Kits.Add(kit);

        }

        var module = StageBuilder.Copy(vehicle.Stages[^1]);

        (module.Id, module.Name, module.Kit, module.Propellant) = ("module", "Service module", "craft-falcon-upper", 6_000);
        vehicle.Cargo = null;
        vehicle.Stages.Add(module);
        vehicle.Stages.Add(new StageDesign { Id = "capsule", Name = "Capsule", Kit = "craft-new-shepard-capsule", Diameter = 3.8 });

        return (library, vehicle);

    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WindowPutsTheOrbitThroughTheMoon(bool lands) {

        var system = TestData.EarthMoon();
        var mission = lands ? Mission(Landing) : Mission();
        var start = LaunchWindow.Find(system, mission, TestData.Library.Site(mission.Site))!.Value;

        var (earth, moon) = (system.Root, system.Root.Children[0]);
        var pad = earth.RotationAt(start) * earth.Terrain!.Sites.First(s => s.Name == "Space Launch Complex 40").Direction;
        var arrival = start + 700 + (90 + 73 * 60) * 60;
        var way = double3.Normalize(system.RelativeState(moon, arrival).Position);
        var aside = Math.Asin(double3.Dot(LaunchWindow.Plane(earth, earth.RotationAt(start + LaunchWindow.Steer) * earth.Terrain!.Sites.First(s => s.Name == "Space Launch Complex 40").Direction, 32.5), way)) * 180 / Math.PI;
        var day = Height(pad, system.Sun.DirectionAt(start));

        output.WriteLine($"start {start / 86_400:F3} d, {aside:F3} degrees aside, sun {day:F1} over the pad");

        Assert.InRange(aside, -0.1, 0.1);
        Assert.InRange(day, 8, 90);

        if (!lands) {

            Assert.InRange(start, 0, 20 * 86_400);

            return;

        }

        var down = arrival + 27 * 3600;
        var place = CelestialSystem.BodyFixedPoint(moon, 0.674 * Math.PI / 180, 23.473 * Math.PI / 180, 0) / moon.Radius;
        var sun = Height(moon.RotationAt(down) * place, system.Sun.DirectionAt(down));

        output.WriteLine($"sun {sun:F1} over the landing site");

        Assert.InRange(sun, 5, 20);
        Assert.True(Height(moon.RotationAt(down + 3600) * place, system.Sun.DirectionAt(down + 3600)) > sun);

    }

    private static double Height(double3 up, double3 sun) => Math.Asin(double3.Dot(up, sun)) * 180 / Math.PI;

    // The launcher is judged by its own last stage, not by the spacecraft on top of it.
    [Fact]
    public void LauncherIsPlannedUnderneathTheSpacecraft() {

        var (library, vehicle) = Craft();
        var mission = Mission();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var plan = new MissionPlanner(TestData.EarthMoon(), library) { Threads = 4 }.Plan(vehicle, mission);

        output.WriteLine($"{clock.Elapsed.TotalSeconds:F1} s; {string.Join("; ", plan.Problems)}; left {plan.Rehearsal.Left:F0}, took {plan.Rehearsal.Duration / 3600:F2} h, pitch {plan.Tuning.EndPitch}, stuck {plan.Rehearsal.Stuck}");

        foreach (var stage in plan.Rehearsal.Stages) {

            output.WriteLine(stage.ToString());

        }

        Assert.NotNull(plan.Tuning.Start);
        Assert.Equal(plan.Tuning.Start, plan.Data.Start);
        Assert.NotNull(plan.Rehearsal.Orbit);
        Assert.True(plan.Rehearsal.Left > 10_000);
        Assert.InRange(plan.Rehearsal.Inclination * 180 / Math.PI, 32.3, 32.7);

    }

    [Fact]
    public void OnlyFlightsToTheMoonWaitForTheirTime() {

        var falcon = TestData.Catalog.Mission("falcon-drone-ship")!;

        Assert.Null(LaunchWindow.Find(TestData.EarthMoon(), falcon, TestData.Library.Site(falcon.Site)));

    }

    [Fact]
    public void SpacecraftIsPartOfTheFlightAndNotOfTheEndings() {

        var (library, vehicle) = Craft();
        var mission = Mission(new OrbitStepDesign { Do = "correct", Hours = 5 }, new OrbitStepDesign { Do = "capture", Perigee = 111_000, Apogee = 314_000 }, new OrbitStepDesign { Do = "home", Hours = 60 }, new OrbitStepDesign { Do = "splashdown" });

        Assert.Equal([Endings.Expend], MissionChoices.For(vehicle, mission, "module", library));
        Assert.Equal([Endings.Parachute], MissionChoices.For(vehicle, mission, "capsule", library));
        Assert.DoesNotContain(Endings.Stay, MissionChoices.For(vehicle, mission, "upper", library));

        var lines = MissionOutline.Read(vehicle, mission, library);

        Assert.Equal(["Launch from", "Ascent", "First stage", "Second stage", "Reach orbit", "Leave for the Moon", "Course correction", "Lunar orbit", "Return to Earth", "Capsule"], lines.Select(l => l.Title));
        Assert.Equal(["73 h", "5 h before arrival", "111 × 314 km", "60 h", "Splashdown"], lines.Skip(5).Select(l => l.Detail));

    }

}
