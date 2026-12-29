using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Physics;

namespace FullThrust.Core.Tests;

public class PadWaterTests {

    private const double Step = 0.02;

    private static LaunchPad Pad() => new FlightSimulation(TestData.EarthMoon(), new FreeRigidBodyWorld()).Pads[0];

    private static void Run(LaunchPad pad, double seconds) {

        for (var time = 0.0; time < seconds; time += Step) {

            pad.Update(Step);

        }

    }

    [Fact]
    public void TheTrenchFloodsBeforeTheDeck() {

        var simulation = MissionTests.Launch();
        var pad = simulation.Pads[0];

        MissionTests.Fly(simulation, 8, () => false);

        Assert.Equal(1, pad.Flow(0));
        Assert.Equal(0, pad.Flow(1));

        MissionTests.Fly(simulation, 16.8, () => false);

        Assert.Equal(1, pad.Flow(), 6);
        Assert.All(simulation.Vessels[0].Engines, e => Assert.Equal(0, e.Level));

    }

    [Fact]
    public void OnlyAWetPadMakesSteam() {

        var pad = Pad();

        Assert.Equal(0, pad.Boiling());

        pad.Deluge(1);
        Run(pad, 10);

        Assert.True(pad.Boiling() > 0.9);

        pad.Deluge(0);
        Run(pad, 9);

        // It drains after the valves shut, and the ground stays wet for minutes.
        Assert.InRange(pad.Flow(), 0.1, 0.6);

        Run(pad, 120);

        Assert.True(pad.Boiling() < 0.1);
        Assert.True(pad.Wetness > 0.7);

        pad.Update(1200);

        Assert.Equal(0, pad.Wetness);
        Assert.Equal(0, pad.Spread, 6);

    }

    [Fact]
    public void ACheckpointKeepsTheWater() {

        var pad = Pad();

        pad.Deluge(1);
        Run(pad, 12);

        var state = pad.Save();
        var (flow, spread, wetness) = (pad.Flow(), pad.Spread, pad.Wetness);

        pad.Reset();
        pad.Update(3000);
        pad.Restore(state);

        Assert.Equal((flow, spread, wetness), (pad.Flow(), pad.Spread, pad.Wetness));

    }

}
