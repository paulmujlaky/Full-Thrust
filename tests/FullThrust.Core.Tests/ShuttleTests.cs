using FullThrust.Core.Design;
using FullThrust.Core.Flight;

namespace FullThrust.Core.Tests;

// The Space Shuttle's missions from the pad to the runway, against how they went.
public class ShuttleTests {

    [Theory]
    [InlineData("sts-1", 0)]
    [InlineData("sts-31", 1)]
    [InlineData("sts-135", 0)]
    [InlineData("shuttle-satellite", 1)]
    public void EveryMissionComesHome(string mission, int deliveries) {

        var plan = Plan(mission);
        var rehearsal = plan.Rehearsal;

        Assert.Empty(plan.Problems);
        Assert.Equal(deliveries, rehearsal.Deliveries.Count);
        Assert.Equal(VesselFate.Landed, rehearsal.Stages.Single(s => s.Stage == "orbiter").Fate);
        Assert.All(rehearsal.Stages.Where(s => s.Stage.StartsWith("side")), s => Assert.Equal(VesselFate.Splashed, s.Fate));

        // It was flown within 3 g and 700 lb a square foot (PUB), and pulled a little more than one of these on the way home.
        Assert.InRange(rehearsal.Load, 2.8, 3.3);
        Assert.InRange(rehearsal.Pressure, 28_000, 36_000);

    }

    [Theory]
    [InlineData("satellite")]
    [InlineData("tdrs-ius")]
    [InlineData("chandra-ius")]
    public void EveryPayloadLeavesTheBay(string payload) {

        var plan = Plan("shuttle-satellite", payload);

        Assert.Empty(plan.Problems);
        Assert.Single(plan.Rehearsal.Deliveries);

    }

    private static MissionPlan Plan(string mission, string? payload = null) {

        var vehicle = StageBuilder.Copy(TestData.Catalog.Vehicle("space-shuttle")!);

        if (payload is not null) {

            vehicle.Cargo = new CargoDesign { Payload = payload, Mass = TestData.Library.Payload(payload).Mass };

        }

        return new MissionPlanner(TestData.EarthMoon(), TestData.Library) { Threads = 2 }.Plan(vehicle, TestData.Catalog.Mission(mission)!);

    }

}
