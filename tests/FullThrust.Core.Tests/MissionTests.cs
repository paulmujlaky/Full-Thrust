using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Physics;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;
using FullThrust.Physics.Jolt;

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

    [Fact]
    public void AnEngineShuttingDownNoLongerGivesOut() {

        var vessel = Starship();
        var engine = vessel.Vehicle.Stages[0].Engines[0];

        vessel.Engines[engine] = new EngineState { Level = 0.5, Phase = EnginePhase.Stopping, Rolled = true, Fuse = 0.1 };

        Assert.Equal(0, new EngineFailures(5) { Rate = FailureRate.Frequent }.Update(vessel, 1));
        Assert.False(vessel.Engines[engine].Failed);

    }

    // Engines lost in a hundred seconds of a booster burn, by group, over many burns.
    private static Dictionary<string, List<double>> Losses(FailureRate rate, bool relit, int burns) {

        var failures = new EngineFailures(5) { Rate = rate };
        var lost = new Dictionary<string, List<double>> { ["center"] = [], ["staging"] = [], ["inner"] = [], ["outer"] = [] };
        var vessel = Starship();
        var engines = vessel.Vehicle.Stages[0].Engines;

        for (var i = 0; i < burns; i++) {

            foreach (var e in engines) {

                vessel.Engines[e] = new EngineState { Level = 1, Burns = relit ? 1 : 0 };

            }

            for (var t = 1; t <= 130; t++) {

                if (failures.Update(vessel, 1) == 0) {

                    continue;

                }

                foreach (var e in engines) {

                    if (vessel.Engines[e].Failed && vessel.Engines[e].Level > 0) {

                        vessel.Engines[e].Level = 0;
                        lost[vessel.Vehicle.Engines[e].Group].Add(t);

                    }

                }

            }

        }

        return lost;

    }

    [Fact]
    public void EnginesMostlyFailToRelightAndOuterOnesMost() {

        const int Burns = 2000;

        var ascent = Losses(FailureRate.Frequent, false, Burns);
        var relight = Losses(FailureRate.Frequent, true, Burns);
        var climbing = ascent.Values.Sum(l => l.Count);
        var starting = relight.Values.Sum(l => l.Count);

        Assert.InRange(climbing / (double)Burns, 0.1, 0.2);
        Assert.InRange(starting / (double)Burns, 1.6, 2.3);
        Assert.InRange(Losses(FailureRate.Realistic, true, Burns).Values.Sum(l => l.Count) / (double)Burns, 0.01, 0.06);
        Assert.True(relight["outer"].Count > relight["inner"].Count && relight["inner"].Count > relight["center"].Count);
        Assert.All(ascent.Values.SelectMany(l => l), t => Assert.InRange(t, 20, 125));
        Assert.All(relight.Values.SelectMany(l => l), t => Assert.InRange(t, 1, 24));
        Assert.Equal(0, Losses(FailureRate.Off, true, 50).Values.Sum(l => l.Count));

    }

}

public class MissionTests {

    private const double Step = 0.02;

    internal static VehicleDefinition Vehicle() => TestData.Vehicle("starship-v3");

    internal static FlightSimulation Launch(FailureRate rate = FailureRate.Off, ulong luck = 1, IRigidBodyWorld? bodies = null, VehicleDefinition? vehicle = null) {

        var simulation = new FlightSimulation(TestData.EarthMoon(), bodies ?? new FreeRigidBodyWorld()) { Autopilot = true };
        var pad = simulation.Pads[0];
        var vessel = simulation.Spawn(vehicle ?? Vehicle(), pad.Body, pad.Mount, pad.Frame, 0);

        simulation.Failures.Rate = rate;
        simulation.Failures.State = luck;
        simulation.Engage(vessel, true);

        return simulation;

    }

    internal static void Fly(FlightSimulation simulation, double until, Func<bool> done, Action? each = null) {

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
    internal static void Commit(FlightSimulation simulation) {

        if (simulation.Focus is { } focus && simulation.CanChoose(focus) && simulation.Checks(focus).All) {

            simulation.Choose(focus, CatchChoice.Catch);

        }

    }

    [Theory]
    [InlineData(FailureRate.Off, 1ul)]
    [InlineData(FailureRate.Frequent, 16ul)]
    public void BothStagesComeBackToTheTower(FailureRate rate, ulong luck) {

        var simulation = Launch(rate, luck);

        Fly(simulation, 9000, () => simulation.Records.Count >= 2, () => Commit(simulation));

        Assert.Equal(VesselFate.Caught, Record(simulation, 0)?.Fate);
        Assert.Equal(VesselFate.Caught, Record(simulation, 1)?.Fate);

    }

    [Fact]
    public void ThrustersRestWhileEnginesCanSteer() {

        var simulation = Launch();
        var burning = new HashSet<int>();
        var fired = new HashSet<int>();

        Fly(simulation, 9000, () => simulation.Records.Count >= 2, () => {

            Commit(simulation);

            foreach (var vessel in simulation.Vessels) {

                var pushes = vessel.RcsForce != double3.Zero;

                // A lone engine cannot roll the hull, so there they help.
                var steered = vessel.Vehicle.Engines.Where((slot, e) => slot.Gimbal && vessel.Engines[e].Thrust > 0).Count() > 1;

                Assert.False(pushes && steered && burning.Contains(vessel.Id), $"Thrusters of {vessel.Id} fired under power at {simulation.Time:F1} s.");

                if (pushes) {

                    fired.Add(vessel.LowestStage);

                }

            }

            burning = [.. simulation.Vessels.Where(v => v.UnderPower).Select(v => v.Id)];

        });

        Assert.Superset(new HashSet<int> { 0, 1 }, fired);

    }

    // With real contacts, so the arms are there to be hit.
    [Fact]
    public void BothLandingsGoStraightIntoTheArms() {

        using var bodies = new JoltRigidBodyWorld();

        var simulation = Launch(bodies: bodies);
        var lit = new double[2];
        var slack = double.MaxValue;

        Fly(simulation, 9000, () => simulation.Records.Count >= 2, () => {

            Commit(simulation);

            if (simulation.Focus is not { Phase.Program: "landing", Fate: VesselFate.Flying } vessel) {

                return;

            }

            lit[vessel.LowestStage] = lit[vessel.LowestStage] == 0 ? simulation.Time : lit[vessel.LowestStage];

            if (vessel.Guide.HasOffset && vessel.Guide.Offset.Y < 10) {

                slack = Math.Min(slack, simulation.Pads[0].ArmGap(vessel.Guide.Offset, vessel.Vehicle.Stages[vessel.LowestStage].Radius));

            }

        });

        Assert.Equal(VesselFate.Caught, Record(simulation, 0)?.Fate);
        Assert.Equal(VesselFate.Caught, Record(simulation, 1)?.Fate);
        Assert.InRange(Record(simulation, 0)!.Value.Time - lit[0], 20, 30);
        Assert.InRange(Record(simulation, 1)!.Value.Time - lit[1], 12, 22);
        Assert.True(slack > -0.3, $"The arms went {-slack:F2} m into a hull.");

    }

    [Fact]
    public void AnEngineLostInTheFlipChangesNeitherTheCatchNorItsClock() {

        using var bodies = new JoltRigidBodyWorld();

        var simulation = Launch(bodies: bodies);
        var lit = 0.0;
        var expected = 0.0;

        Fly(simulation, 9000, () => simulation.Records.Count >= 2, () => {

            Commit(simulation);

            if (simulation.Focus is not { Phase.Program: "landing", Fate: VesselFate.Flying, LowestStage: 1 } ship) {

                return;

            }

            if (lit == 0) {

                lit = simulation.Time;

            }

            if (simulation.Time > lit + 3 && !ship.Engines.Any(e => e.Failed)) {

                EngineFailures.Fail(ship, ship.Vehicle.Stages[1].Engines[0]);

            }

            if (simulation.Time > lit + 6 && expected == 0) {

                expected = ship.Guide.EventTime;

            }

        });

        Assert.Equal(VesselFate.Caught, Record(simulation, 1)?.Fate);
        Assert.InRange(Record(simulation, 1)!.Value.Time - expected, -1, 1);

    }

    [Fact]
    public void ItLeansOffThePadAndStagesWithTheHeatShieldUp() {

        var simulation = Launch();
        var pad = simulation.Pads[0];
        var lean = 0.0;

        Fly(simulation, 30, () => false, () => lean = Math.Max(lean, Along(simulation, pad, double3.UnitY).X));

        Assert.InRange(Math.Asin(lean) * 180 / Math.PI, 2, 6);

        Fly(simulation, 200, () => simulation.Vessels.Count > 1);

        Assert.True(Along(simulation, pad, double3.UnitX).Y > 0.75);

        var highest = 0.0;

        Fly(simulation, 160, () => false, () => highest = Math.Max(highest, Along(simulation, pad, double3.UnitY).Y));

        Assert.True(highest > 0.95, $"The booster only turned up to {highest:F2} of the vertical.");

    }

    private static readonly CelestialSystem System = TestData.EarthMoon();

    // One of the focused vessel's own axes, seen from the pad.
    private static double3 Along(FlightSimulation simulation, LaunchPad pad, double3 axis) {

        var turn = doubleQuat.Normalize(System[pad.Body].RotationAt(simulation.Time) * pad.Frame);

        return doubleQuat.Conjugate(turn) * (simulation.Focus!.Rotation * axis);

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
