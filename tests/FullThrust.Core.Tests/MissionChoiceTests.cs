using FullThrust.Core.Design;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// What the hangar offers and says.
public class MissionChoiceTests {

    private static MissionDesign Mission(string id) => StageBuilder.Copy(TestData.Catalog.Mission(id)!);

    [Fact]
    public void FiguresComeCloseToPublishedOnes() {

        var falcon = VehicleFigures.Of(TestData.Vehicle("falcon-9-expendable"));
        var heavy = VehicleFigures.Of(TestData.Vehicle("falcon-heavy"));
        var glenn = VehicleFigures.Of(TestData.Vehicle("new-glenn"));
        var shepard = VehicleFigures.Of(TestData.Vehicle("new-shepard"));

        Assert.InRange(falcon.Height, 66, 73);
        Assert.InRange(falcon.Mass, 540_000, 580_000);
        Assert.InRange(falcon.Lift, 1.35, 1.5);
        Assert.InRange(heavy.Mass, 1_350_000, 1_470_000);
        Assert.InRange(heavy.Lift, 1.55, 1.75);
        Assert.True(heavy.Speed > falcon.Speed);
        Assert.InRange(glenn.Height, 94, 100);
        Assert.InRange(glenn.Mass, 1_400_000, 1_800_000);
        Assert.InRange(glenn.Lift, 1.1, 1.35);
        Assert.InRange(shepard.Height, 16, 20);
        Assert.InRange(shepard.Mass, 30_000, 45_000);
        Assert.InRange(falcon.Stages[0].Burn, 140, 170);
        Assert.Equal(heavy.Speed, heavy.Stages.Skip(1).Sum(s => s.Speed), 3);

    }

    [Fact]
    public void EndingsAreOnlyThoseThatCanBeFlown() {

        var library = TestData.Library;
        var heavy = TestData.Catalog.Vehicle("falcon-heavy")!;
        var mission = Mission("falcon-heavy-transfer");

        Assert.Equal([Endings.Expend, Endings.Sea, Endings.Ship, Endings.Pad], MissionChoices.For(heavy, mission, "side", library));

        // The side boosters have taken both pads.
        Assert.DoesNotContain(Endings.Pad, MissionChoices.For(heavy, mission, "booster", library));
        Assert.Equal([Endings.Stay, Endings.Expend], MissionChoices.For(heavy, mission, "upper", library));
        Assert.Contains(Endings.Tower, MissionChoices.For(TestData.Catalog.Vehicle("starship-v3")!, Mission("starship-return"), "ship", library));

    }

    [Fact]
    public void EndingOfTheLastStageIsPartOfTheFlight() {

        var mission = Mission("falcon-drone-ship");

        Assert.Equal(Endings.Expend, MissionChoices.Finish(mission, "upper"));

        MissionChoices.End(mission, "upper", Endings.Stay, true);

        Assert.Equal(Endings.Stay, MissionChoices.Finish(mission, "upper"));
        Assert.DoesNotContain(mission.Steps, s => s.Do == "dispose");

        var back = Mission("starship-return");

        MissionChoices.End(back, "ship", Endings.Sea, true);

        Assert.Equal(Endings.Sea, MissionChoices.Finish(back, "ship"));
        Assert.Single(back.Steps, s => s.Do == "return");
        Assert.True(MissionChoices.Suits(TestData.Catalog.Vehicle("starship-v3")!, back, TestData.Library));

    }

    [Fact]
    public void OnlyWhatStaysUpHasToBurnToComeDown() {

        var vehicle = TestData.Catalog.Vehicle("falcon-9")!;
        var mission = Mission("falcon-drone-ship");

        int Burns() => VehicleCompiler.Compile(vehicle, mission, TestData.Library).Data.Phases.Count(p => p.Program == "transfer");

        Assert.Equal(1, Burns());

        (mission.Steps[0].Perigee, mission.Steps[0].Apogee) = (0, 180_000);

        Assert.Equal(0, Burns());

    }

    [Fact]
    public void MissionsOnlySuitVehiclesThatFitTheirPad() {

        var library = TestData.Library;

        Assert.False(MissionChoices.Suits(TestData.Catalog.Vehicle("starship-v3")!, Mission("falcon-drone-ship"), library));
        Assert.False(MissionChoices.Suits(TestData.Catalog.Vehicle("falcon-9")!, Mission("starship-return"), library));
        Assert.True(MissionChoices.Suits(TestData.Catalog.Vehicle("falcon-9")!, Mission("falcon-return"), library));

    }

    [Fact]
    public void OutlineReadsInTheOrderItIsFlown() {

        var mission = Mission("falcon-drone-ship");

        mission.Rules.Add(new RuleDesign { When = "load", Value = 3.5, Then = "throttle", Amount = 60 });

        var lines = MissionOutline.Read(TestData.Catalog.Vehicle("falcon-9")!, mission, TestData.Library);

        Assert.Equal(["Launch from", "Ascent", "First stage", "Reach orbit", "Coast", "Release payload", "Coast", "Second stage", "Acceleration > 3.5 g"], lines.Select(l => l.Title));
        Assert.Equal("Drone ship", lines[2].Detail);
        Assert.Equal("250 km", lines[3].Detail);
        Assert.Equal("Burn up", lines[^2].Detail);
        Assert.Equal("Set throttle to 60%", lines[^1].Detail);

    }

    // Every rule that can be put together compiles to something the flight knows.
    [Fact]
    public void EveryRuleCompiles() {

        var design = TestData.Catalog.Vehicle("falcon-9")!;
        var mission = Mission("falcon-drone-ship");

        foreach (var condition in MissionChoices.Conditions) {

            mission.Rules.AddRange(MissionChoices.Orders.Select(o => new RuleDesign { Stage = "booster", When = condition.Id, Value = condition.Usual * condition.Scale, Then = o.Id, Amount = o.Usual }));

        }

        var compiled = VehicleCompiler.Compile(design, mission, TestData.Library);

        Assert.Empty(compiled.Problems);
        Assert.True(compiled.Data.Rules.Count >= mission.Rules.Count);

        VehicleDefinition.Build(compiled.Data);

    }

}
