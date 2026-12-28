using Brutal.Numerics;
using FullThrust.Core.Effects;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public class PlumeFlowTests {

    private static readonly double3 Down = new(0, -1, 0);

    private static EngineDefinition Engine(string vehicle, string id) => TestData.Vehicle(vehicle).Engines.First(e => e.Engine.Data.Id == id).Engine;

    private static PlumeFlow Merlin(double pressure, double density, double3 air) {

        var engine = Engine("falcon-9", "merlin-1d");

        return PlumeFlow.Of(engine, 1, pressure, density, air, Down, engine.Data.ExitDiameter * 0.5, engine.Data.ThrustVacuum);

    }

    [Fact]
    public void TurningAnglesMatchTheGasTables() {

        Assert.Equal(0, PlumeFlow.PrandtlMeyer(1), 9);
        Assert.InRange(PlumeFlow.PrandtlMeyer(4) * 180 / Math.PI, 88, 89);
        Assert.Equal(1, PlumeFlow.AreaRatio(1), 9);

    }

    [Fact]
    public void AirPinchesAJetAtSeaLevelAndLetsItBurstOutAboveIt() {

        var low = Merlin(101325, 1.225, double3.Zero);
        var high = Merlin(1000, 0.015, double3.Zero);

        Assert.True(low.Turn < high.Turn);
        Assert.InRange(low.Settled / low.Exit, 0.6, 1.1);
        Assert.True(high.Settled > 3 * high.Exit);
        Assert.True(high.Cell > 4 * low.Cell);
        Assert.True(high.Edge(high.Cell * 0.5, 0) > high.Settled);

    }

    [Theory]
    [MemberData(nameof(TestData.Vehicles), MemberType = typeof(TestData))]
    public void EdgeStartsAtTheLipAndNeverCloses(string id) {

        foreach (var slot in TestData.Vehicle(id).Engines) {

            var exit = slot.Engine.Data.ExitDiameter * 0.5;

            foreach (var pressure in new[] { 101325.0, 20000, 1000, 10, 1e-3 }) {

                var flow = PlumeFlow.Of(slot.Engine, 1, pressure, pressure * 1.2e-5, new double3(0, -300, 0), Down, exit, slot.Engine.Data.ThrustVacuum);

                Assert.Equal(exit, flow.Edge(0, 0.02), 6);

                for (var i = 0; i <= 200; i++) {

                    Assert.True(flow.Edge(flow.Cell * i / 40, 0.02) > 0.3 * exit);

                }

                Assert.InRange(flow.Shock, 0.25, 1);
                Assert.InRange(flow.Limit, 0.8, 2.4);

            }

        }

    }

    [Fact]
    public void CrosswindBendsAJetDownwindAndMoreInThickerAir() {

        var thick = Merlin(101325, 1.225, new double3(60, -20, 0));
        var thin = Merlin(5000, 0.07, new double3(60, -20, 0));

        Assert.True(thick.Bend.X > thin.Bend.X && thin.Bend.X > 0);
        Assert.Equal(0, thick.Bend.Y, 9);
        Assert.True(double.IsPositiveInfinity(thick.Halt));

    }

    [Fact]
    public void DriftGrowsSteadilyAndFollowingAirHoldsItBack() {

        Assert.Equal(50, PlumeFlow.Drift(10, 0), 6);
        Assert.Equal(PlumeFlow.Drift(10, 0.00199), PlumeFlow.Drift(10, 0.00201), 2);
        Assert.True(PlumeFlow.Drift(100, 0.05) < PlumeFlow.Drift(100, 0));
        Assert.True(PlumeFlow.Drift(100, 0.05) > PlumeFlow.Drift(50, 0.05));

    }

    [Fact]
    public void AirBlowingAgainstTheExhaustStopsItSoonerTheHarderItBlows() {

        var slow = Merlin(3000, 0.04, new double3(0, 800, 0));
        var fast = Merlin(3000, 0.04, new double3(0, 1600, 0));

        Assert.True(fast.Halt < slow.Halt);
        Assert.InRange(fast.Halt, 1, 200);

    }

}
