using FullThrust.Core.Design;
using FullThrust.Core.Flight;

namespace FullThrust.Core.Tests;

public class SoyuzTests {

    [Fact]
    public void TakesItsCrewToTheStationAndHome() {

        var plan = new MissionPlanner(TestData.EarthMoon(), TestData.Library) { Threads = 4 }.Plan(StageBuilder.Copy(TestData.Catalog.Vehicle("soyuz")!), TestData.Catalog.Mission("soyuz-ms")!);

        Assert.Empty(plan.Problems);

        var module = plan.Rehearsal.Stages.Find(s => s.Stage == "descent-module")!;

        Assert.Equal(VesselFate.Landed, module.Fate);

    }

}
