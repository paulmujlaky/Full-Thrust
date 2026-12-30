using FullThrust.Core.Design;
using FullThrust.Core.Flight;

namespace FullThrust.Core.Tests;

public class ZhuqueTests {

    // Its pad lies to the south-east, which it only gets near if it sets out southwards.
    [Fact]
    public void DeliversAndLandsInTheDesert() {

        var plan = new MissionPlanner(TestData.EarthMoon(), TestData.Library) { Threads = 4 }.Plan(StageBuilder.Copy(TestData.Catalog.Vehicle("zhuque-3")!), TestData.Catalog.Mission("zhuque-3-orbit")!);

        Assert.Empty(plan.Problems);

        var booster = plan.Rehearsal.Stages.Find(s => s.Stage == "booster")!;

        Assert.Equal(VesselFate.Landed, booster.Fate);
        Assert.InRange(booster.Range, 380_000, 400_000);

    }

}
