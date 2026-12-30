using FullThrust.Core.Design;

namespace FullThrust.Core.Tests;

public class VulcanTests {

    [Theory]
    [InlineData("vulcan-orbit")]
    [InlineData("vulcan-transfer")]
    public void Delivers(string mission) {

        var design = StageBuilder.Copy(TestData.Catalog.Vehicle("vulcan")!);
        var flown = TestData.Catalog.Mission(mission)!;

        design.Cargo!.Mass = flown.Payload > 0 ? flown.Payload : design.Cargo.Mass;

        Assert.Empty(new MissionPlanner(TestData.EarthMoon(), TestData.Library) { Threads = 4 }.Plan(design, flown).Problems);

    }

    // They leave the sides free where the pipes run, so they stand closer together than they would evenly.
    [Theory]
    [InlineData(2, 180)]
    [InlineData(4, 60)]
    [InlineData(6, 30)]
    public void BoostersStandInTwoGroups(int count, double apart) {

        var design = StageBuilder.Copy(TestData.Catalog.Vehicle("vulcan")!);

        design.Side!.Count = count;

        var compiled = VehicleCompiler.Compile(design, TestData.Catalog.Mission("vulcan-transfer")!, TestData.Library);
        var angles = compiled.Data.Stages.Where(s => s.Id.StartsWith("side-", StringComparison.Ordinal)).Select(s => Math.Atan2(-s.Axis[1], s.Axis[0]) * 180 / Math.PI).Order().ToList();
        var gaps = angles.Select((a, i) => i > 0 ? a - angles[i - 1] : a + 360 - angles[^1]).ToList();

        Assert.Empty(compiled.Problems);
        Assert.Equal(count, angles.Count);
        Assert.Equal(apart, gaps.Min(), 3);

    }

}
