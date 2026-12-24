using FullThrust.Core.Flight;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public class EngineTests {

    private static Vessel Starship() {

        var system = TestData.EarthMoon();
        var simulation = new FlightSimulation(system, new FreeRigidBodyWorld());
        var pad = simulation.Pads[0];

        return simulation.Spawn(MissionTests.Vehicle(), pad.Body, pad.Mount, pad.Frame, 0);

    }

    private static double Imbalance(Vessel vessel) {

        var x = 0.0;
        var z = 0.0;

        foreach (var e in vessel.Vehicle.Stages[0].Engines) {

            x += vessel.EngineOn[e] ? vessel.Vehicle.Engines[e].Position.X : 0;
            z += vessel.EngineOn[e] ? vessel.Vehicle.Engines[e].Position.Z : 0;

        }

        return Math.Sqrt(x * x + z * z);

    }

    [Theory]
    [InlineData(33)]
    [InlineData(13)]
    [InlineData(5)]
    [InlineData(3)]
    public void AskedCountsRunBalanced(int count) {

        var vessel = Starship();

        vessel.AskEngines(0, count);

        Assert.Equal(count, vessel.Vehicle.Stages[0].Engines.Count(e => vessel.EngineOn[e]));
        Assert.True(Imbalance(vessel) < 1.5, $"{count} engines sit {Imbalance(vessel):F2} m off balance.");

    }

    [Fact]
    public void ASoundEngineStandsInForADeadOne() {

        var vessel = Starship();

        vessel.AskEngines(0, 13);

        var dead = vessel.Vehicle.Stages[0].Engines.First(e => vessel.EngineOn[e]);

        EngineFailures.Fail(vessel, dead);

        Assert.False(vessel.EngineOn[dead]);
        Assert.Equal(13, vessel.Vehicle.Stages[0].Engines.Count(e => vessel.EngineOn[e]));

    }

    [Fact]
    public void WithAllEnginesAskedForADeadOneIsMissed() {

        var vessel = Starship();

        vessel.AskEngines(0, 33);
        EngineFailures.Fail(vessel, vessel.Vehicle.Stages[0].Engines[20]);

        Assert.Equal(32, vessel.Vehicle.Stages[0].Engines.Count(e => vessel.EngineOn[e]));

    }

}

public class MissionTests {

    private const double Step = 0.02;

    internal static VehicleDefinition Vehicle() => VehicleCatalog.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "vehicles", "starship-v3.json"));

    private static FlightSimulation Launch(FailureRate rate = FailureRate.Off, ulong luck = 1) {

        var simulation = new FlightSimulation(TestData.EarthMoon(), new FreeRigidBodyWorld()) { Autopilot = true };
        var pad = simulation.Pads[0];
        var vessel = simulation.Spawn(Vehicle(), pad.Body, pad.Mount, pad.Frame, 0);

        simulation.Failures.Rate = rate;
        simulation.Failures.State = luck;
        simulation.Engage(vessel, true);

        return simulation;

    }

    private static void Fly(FlightSimulation simulation, double until, Func<bool> done, Action? each = null) {

        while (simulation.Time < until && !done()) {

            var limit = Math.Min(simulation.WarpLimit, until) - 20;

            if (limit - simulation.Time > 10 && simulation.Allows(TimeWarpMode.Rails, 100, out _) && !double.IsInfinity(simulation.WarpLimit)) {

                simulation.Coast(Math.Min(simulation.Time + 10, limit));

                continue;

            }

            simulation.Step(Step, simulation.Time + Step);
            each?.Invoke();

        }

    }

    private static FlightRecord? Record(FlightSimulation simulation, int stage) => simulation.Records.Where(r => r.Stage == stage).Select(r => (FlightRecord?)r).FirstOrDefault();

    // The pilot holds on to the booster and commits as soon as everything is in order.
    private static void Commit(FlightSimulation simulation) {

        if (simulation.Focus is { } focus && simulation.CanChoose(focus) && simulation.Checks(focus).All) {

            simulation.Choose(focus, CatchChoice.Catch);

        }

    }

    [Theory]
    [InlineData(FailureRate.Off, 1ul)]
    [InlineData(FailureRate.Frequent, 8ul)]
    public void BothStagesComeBackToTheTower(FailureRate rate, ulong luck) {

        var simulation = Launch(rate, luck);

        Fly(simulation, 9000, () => simulation.Records.Count >= 2, () => Commit(simulation));

        Assert.Equal(VesselFate.Caught, Record(simulation, 0)?.Fate);
        Assert.Equal(VesselFate.Caught, Record(simulation, 1)?.Fate);

    }

    [Fact]
    public void WithoutAChoiceTheBoosterComesDownOffshore() {

        var simulation = Launch();

        Fly(simulation, 520, () => Record(simulation, 0) is not null);

        Assert.Equal(VesselFate.Splashed, Record(simulation, 0)?.Fate);

    }

    [Fact]
    public void LetGoInTheLandingBurnTheBoosterCrashesAtItsFullSpeed() {

        var simulation = Launch();

        Fly(simulation, 384, () => false, () => Commit(simulation));

        simulation.Engage(simulation.Focus!, false);

        Fly(simulation, 520, () => Record(simulation, 0) is not null);

        Assert.Equal(VesselFate.Lost, Record(simulation, 0)?.Fate);
        Assert.True(Record(simulation, 0)!.Value.Speed > 100, $"Recorded {Record(simulation, 0)!.Value.Speed:F0} m/s.");

    }

    [Fact]
    public void ACheckpointPutsTheFlightBack() {

        var simulation = Launch();

        Fly(simulation, 520, () => Record(simulation, 0) is not null, () => Commit(simulation));

        var checkpoint = simulation.Checkpoints.Last(c => c.Name == "Landing");
        var first = Record(simulation, 0)!.Value;

        simulation.Restore(checkpoint);

        Assert.Null(Record(simulation, 0));
        Assert.Equal(checkpoint.Time, simulation.Time);

        Fly(simulation, 520, () => Record(simulation, 0) is not null);

        Assert.Equal(VesselFate.Caught, Record(simulation, 0)?.Fate);
        Assert.Equal(first.Time, Record(simulation, 0)!.Value.Time, 0.5);

    }

}
