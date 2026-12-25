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
    public void WaterStopsThoughTheLastVesselIsLost() {

        var simulation = MissionTests.Launch();
        var pad = simulation.Pads[0];

        MissionTests.Fly(simulation, 24, () => false);

        var vessel = simulation.Vessels[0];

        vessel.Position -= double3.Normalize(vessel.Position - TestData.EarthMoon().StateAt(pad.Body, simulation.Time).Position) * 5_000;
        vessel.StateDirty = true;
        MissionTests.Fly(simulation, 25, () => false);

        Assert.Empty(simulation.Vessels);
        Assert.True(pad.Flow() > 0.5);

        MissionTests.Fly(simulation, 85, () => false);

        Assert.InRange(pad.Flow(), 0, 0.01);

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
    public void RunoffSpreadsWhileTheWaterRuns() {

        var pad = Pad();

        pad.Deluge(1);
        Run(pad, 15);

        var early = pad.Spread;

        Run(pad, 30);

        Assert.InRange(early, 20, 60);
        Assert.InRange(pad.Spread, early + 20, 115);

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

    [Fact]
    public void WaterRunsUnderEveryCatch() {

        var simulation = MissionTests.Launch();
        var pad = simulation.Pads[0];
        var valve = pad.Channel("water-deck");
        var open = false;
        var opened = new List<double>();
        var shut = new List<double>();

        MissionTests.Fly(simulation, 9000, () => shut.Count >= 2, () => {

            MissionTests.Commit(simulation);

            if (simulation.Time < 100 || open == pad.Target(valve) > 0) {

                return;

            }

            open = !open;
            (open ? opened : shut).Add(simulation.Time);

            Assert.True(!open || pad.Target(valve) < 0.6);

        });

        Assert.Equal(2, simulation.Records.Count);

        for (var i = 0; i < 2; i++) {

            Assert.InRange(simulation.Records[i].Time - opened[i], 4, 7);
            Assert.InRange(shut[i] - simulation.Records[i].Time, 0, 4);

        }

    }

}
