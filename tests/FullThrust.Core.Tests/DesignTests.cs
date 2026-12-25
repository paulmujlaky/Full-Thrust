using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Flight;
using FullThrust.Core.Rendering;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// Designs turned into vehicles that fly, and missions into flights that get there.
public class DesignTests {

    private static DesignLibrary Library => TestData.Library;

    private static VehicleDesign Copy(string id) => StageBuilder.Copy(TestData.Catalog.Vehicle(id)!);

    private static CompiledVehicle Compile(VehicleDesign design) => VehicleCompiler.Compile(design, TestData.Catalog.Mission(design.Mission)!, Library);

    private static MissionPlanner Planner => new(TestData.EarthMoon(), Library) { Threads = 2 };

    [Fact]
    public void EveryMissionSuitsAVehicle() {

        foreach (var mission in TestData.Catalog.Missions) {

            Assert.Contains(TestData.Catalog.Vehicles, v => VehicleCompiler.Compile(v, mission, Library).Problems.Count == 0);

        }

    }

    // The game looks for these before it starts, so none may be missed.
    [Fact]
    public void EveryModelOfAVehicleIsOnTheList() {

        var known = ModelList.All(Library, CelestialSystemLoader.Parse(File.ReadAllText(TestData.EarthMoonPath))).ToHashSet();

        foreach (var design in TestData.Catalog.Vehicles) {

            var data = Compile(design).Data;
            var models = data.Stages.SelectMany(s => s.Hull.Select(h => h.Model).Append(s.Model).Concat(s.Parts.Select(p => p.Model))).Concat(data.Engines.Select(e => e.Model));

            Assert.All(models.OfType<string>().Where(m => m.Length > 0), m => Assert.Contains(m, known));

        }

    }

    // The player's own designs outlive the game that wrote them, and one bad file must not take the rest along.
    [Fact]
    public void ADesignThatCannotBeReadIsLeftOut() {

        var saved = Path.Combine(Path.GetTempPath(), $"fullthrust-{Guid.NewGuid():N}");

        try {

            Directory.CreateDirectory(Path.Combine(saved, "vehicles"));
            File.WriteAllText(Path.Combine(saved, "vehicles", "broken.json"), "{ \"id\": \"bro");
            File.WriteAllText(Path.Combine(saved, "vehicles", "mine.json"), "{ \"id\": \"mine\", \"name\": \"Mine\" }");

            var catalog = DesignCatalog.Load(Path.Combine(AppContext.BaseDirectory, "data", "designs"), saved);

            Assert.NotNull(catalog.Vehicle("mine"));
            Assert.Null(catalog.Vehicle("broken"));

            // Its name is still taken, as the file may be worth mending.
            Assert.Equal("broken-2", catalog.NewId("Broken"));
            Assert.True(File.Exists(Path.Combine(saved, "vehicles", "broken.json")));

        } finally {

            Directory.Delete(saved, true);

        }

    }

    [Theory]
    [InlineData("falcon-9", 0.6, 0.5)]
    [InlineData("falcon-9", 1.6, 3)]
    [InlineData("falcon-heavy", 1.2, 1.4)]
    [InlineData("starship-v3", 0.7, 0.4)]
    [InlineData("starship-v3", 1.1, 1.3)]
    public void StagesOfAnySizeHoldWhatTheyAreFilledWith(string id, double wide, double load) {

        var design = Copy(id);

        foreach (var stage in design.Stages.Append(design.Side?.Stage).OfType<StageDesign>()) {

            stage.Diameter *= wide;
            stage.Propellant *= load;

        }

        var vehicle = VehicleDefinition.Build(Compile(design).Data);

        foreach (var tank in vehicle.Tanks) {

            var density = tank.Contents.Density;
            var volume = Math.PI * tank.Radius * tank.Radius * (tank.Top - tank.Bottom);

            Assert.InRange(tank.Capacity / density / volume, 0.45, 1.1);

        }

        foreach (var (stage, made) in design.Stages.Zip(vehicle.Stages.Where(s => !s.Side))) {

            Assert.Equal(stage.Diameter, made.Data.Diameter, 6);
            Assert.Equal(stage.Propellant, made.Data.Tanks.Where(t => !t.Reserve && !t.Bottle).Sum(t => t.Mass), 1);
            Assert.True(made.Data.Length > made.Data.Tanks.Where(t => !t.Bottle).Max(t => t.Top) - 0.2);

        }

        // Legs still reach the ground past the nozzles.
        foreach (var part in vehicle.Parts.Where(p => p.Data.Foot is not null)) {

            var vessel = new Vessel(vehicle, 0, 0, "test");

            vessel.Parts[part.Index] = true;

            Assert.InRange(Math.Abs(part.Position.Y - vehicle.Stages[part.Stage].Base), 0.5, 30);

        }

    }

    [Fact]
    public void BiggerStagesWeighMoreButNotInProportion() {

        var design = Copy("falcon-9");
        var before = Compile(design).Data.Stages[0].DryMass;

        design.Stages[0].Propellant *= 2;

        var after = Compile(design).Data.Stages[0].DryMass;

        Assert.InRange(after / before, 1.2, 1.9);

    }

    [Fact]
    public void ProblemsAreNamed() {

        var wide = Copy("falcon-9");

        wide.Stages[0].Diameter = 2;

        Assert.Contains(Compile(wide).Problems, p => p.Contains("wider than its hull"));

        var bare = Copy("falcon-9");

        bare.Stages[0].Options.Clear();

        Assert.NotEmpty(Compile(bare).Problems);

        var crowded = Copy("falcon-heavy");

        crowded.Side!.Count = 8;

        Assert.Contains(Compile(crowded).Problems, p => p.Contains("do not fit"));

    }

    [Fact]
    public void OwnEnginesFlyInPlaceOfTheLibrarys() {

        var design = Copy("falcon-9");
        var engine = Library.Engine("merlin-1d").Design;

        design.Engines.Add(engine with { Id = "own", Name = "Own engine", Throat = engine.Throat * 1.1 });
        design.Stages[0].Engines[0].Engine = "own";

        var vehicle = VehicleDefinition.Build(Compile(design).Data);
        var own = vehicle.Engines.First(e => e.Stage == 0).Engine.Data;

        Assert.InRange(own.ThrustVacuum / Library.Engine("merlin-1d").Data.ThrustVacuum, 1.15, 1.25);

    }

    [Fact]
    public void DroneShipMissionDeliversAndLands() {

        var plan = Planner.Plan(Copy("falcon-9"), TestData.Catalog.Mission("falcon-drone-ship")!);

        Assert.Empty(plan.Problems);

        var booster = plan.Rehearsal.Stages.Single(s => s.Stage == "booster");
        var delivery = Assert.Single(plan.Rehearsal.Deliveries);

        Assert.Equal(VesselFate.Landed, booster.Fate);
        Assert.InRange(booster.Range, 400_000, 1_000_000);
        Assert.True(booster.Left > 500);
        Assert.InRange(delivery.Orbit.Eccentricity, 0, 0.003);
        Assert.InRange(plan.Rehearsal.Inclination * 180 / Math.PI, 42.5, 43.5);

    }

    [Fact]
    public void ReturningSideBoostersLandOnTheirOwnPads() {

        var plan = Planner.Plan(Copy("falcon-heavy"), TestData.Catalog.Mission("falcon-heavy-transfer")!);

        Assert.Empty(plan.Problems);
        Assert.Equal(3, plan.Rehearsal.Stages.Count(s => s.Fate == VesselFate.Landed));
        Assert.Equal(2, plan.Rehearsal.Stages.Count(s => s.Fate == VesselFate.Landed && s.Range < 50_000));
        Assert.Single(plan.Rehearsal.Ships);

    }

    [Fact]
    public void PlansAreKeptUntilSomethingChanges() {

        var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

        try {

            var cache = new PlanCache(folder, Library, [TestData.EarthMoonPath]);
            var (vehicle, mission) = (Copy("falcon-9-expendable"), TestData.Catalog.Mission("falcon-expendable-transfer")!);
            var plan = Planner.Plan(vehicle, mission);

            Assert.Null(cache.Find(vehicle, mission));

            cache.Keep(vehicle, mission, plan);

            var kept = cache.Find(vehicle, mission)!;

            Assert.Equal(plan.Problems, kept.Problems);
            Assert.Equal(plan.Tuning.EndPitch, kept.Tuning.EndPitch);
            Assert.Equal(plan.Rehearsal.Duration, kept.Rehearsal.Duration);
            Assert.Equal(plan.Rehearsal.Stages, kept.Rehearsal.Stages);
            Assert.Equal(plan.Rehearsal.Orbit, kept.Rehearsal.Orbit);
            Assert.Equal(plan.Rehearsal.Deliveries, kept.Rehearsal.Deliveries);
            Assert.Equal(plan.Data.Phases.Count, kept.Data.Phases.Count);

            // Another name is the same flight, another weight is not.
            (vehicle.Id, vehicle.Name) = ("own", "My own");

            Assert.NotNull(cache.Find(vehicle, mission));

            vehicle.Cargo!.Mass += 1;

            Assert.Null(cache.Find(vehicle, mission));

        } finally {

            Directory.Delete(folder, true);

        }

    }

    [Fact]
    public void OwnDesignsAreSavedAndPresetsAreNot() {

        var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var presets = Path.Combine(AppContext.BaseDirectory, "data", "designs");

        try {

            var catalog = DesignCatalog.Load(presets, folder);
            var design = Copy("falcon-9");

            Assert.Throws<InvalidOperationException>(() => catalog.Save(design));

            design.Name = "My rocket";
            design.Id = catalog.NewId(design.Name);
            design.Stages[0].Diameter = 4;
            catalog.Save(design);

            var again = DesignCatalog.Load(presets, folder);

            Assert.Equal(4, again.Vehicle("my-rocket")!.Stages[0].Diameter);
            Assert.False(again.IsPreset("my-rocket"));
            Assert.Equal("my-rocket-2", again.NewId("My rocket"));

            again.Delete("my-rocket");
            again.Delete("falcon-9");

            Assert.Null(DesignCatalog.Load(presets, folder).Vehicle("my-rocket"));
            Assert.NotNull(again.Vehicle("falcon-9"));

        } finally {

            Directory.Delete(folder, true);

        }

    }

}
