using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public sealed class EngineCycleTests {

    private const double Step = 0.02;

    private static readonly VehicleDefinition Vehicle = VehicleCatalog.LoadFile(Data("vehicles", "starship-v3.json"));

    private static string Data(string folder, string file) => Path.Combine(AppContext.BaseDirectory, "data", folder, file);

    [Fact]
    public void ThrustWaitsForLightOffThenOvershootsAndSettles() {

        var slot = Vehicle.Engines[0];
        var cycle = slot.Engine.Data.Cycle;
        var state = new EngineState();
        var peak = 0.0;

        for (var t = 0.0; t < 6; t += Step) {

            EngineCycle.Step(ref state, slot, true, 1, Step);
            peak = Math.Max(peak, state.Level);

            if (t < cycle.LightAt - Step) {

                Assert.Equal(0, state.Level);

            }

        }

        Assert.Equal(EnginePhase.Running, state.Phase);
        Assert.Equal(1, state.Level, 3);
        Assert.InRange(peak, 1.01, 1.10);

    }

    [Fact]
    public void EnginesLitTogetherReachMainStageWithinTensOfMilliseconds() {

        double[] Lighting() => [.. Vehicle.Stages[0].Engines.Select(e => {

            var state = new EngineState();
            var time = 0.0;

            while (state.Level < 0.5) {

                EngineCycle.Step(ref state, Vehicle.Engines[e], true, 1, 0.001);
                time += 0.001;

            }

            return time;

        })];

        var first = Lighting();

        Assert.InRange(first.Max() - first.Min(), 0.01, 0.12);
        Assert.Equal(first, Lighting());

    }

    [Theory]
    [InlineData(CutCause.Commanded)]
    [InlineData(CutCause.Starved)]
    [InlineData(CutCause.Failed)]
    public void NoShutdownCutsThrustInOneStep(CutCause cause) {

        var cycle = Vehicle.Engines[0].Engine.Data.Cycle;
        var last = 1.0;

        for (var t = 0.0; t < 3; t += Step) {

            var share = EngineCycle.TailShare(cycle, cause, t);

            Assert.True(last - share < 0.35, $"{cause} drops {last - share:F2} at {t:F2} s");

            last = share;

        }

        Assert.Equal(0, last);

    }

    [Fact]
    public void ThrottleLagsBehindTheCommand() {

        var slot = Vehicle.Engines[0];
        var state = new EngineState();

        for (var t = 0.0; t < 6; t += Step) {

            EngineCycle.Step(ref state, slot, true, 1, Step);

        }

        EngineCycle.Step(ref state, slot, true, 0.5, Step);

        Assert.InRange(state.Throttle, 0.75, 0.99);

        for (var t = 0.0; t < 2; t += Step) {

            EngineCycle.Step(ref state, slot, true, 0.5, Step);

        }

        Assert.Equal(0.5, state.Throttle, 2);

    }

    [Fact]
    public void ACheckpointKeepsEnginesWhereTheyWereInTheirCycle() {

        var vessel = new Vessel(Vehicle, 0, 1, "Test");

        for (var t = 0.0; t < 1.2; t += Step) {

            EngineCycle.Step(ref vessel.Engines[3], Vehicle.Engines[3], true, 1, Step);

        }

        var copy = vessel.Copy();

        Assert.Equal(vessel.Engines[3], copy.Engines[3]);
        Assert.Equal(EnginePhase.Starting, copy.Engines[3].Phase);

        EngineCycle.Step(ref vessel.Engines[3], Vehicle.Engines[3], false, 0, Step);

        Assert.Equal(EnginePhase.Starting, copy.Engines[3].Phase);

    }

    [Theory]
    [InlineData("methalox-staged")]
    [InlineData("methalox-vacuum")]
    public void MethaneEnginesShowLightOffEvenInVacuum(string id) {

        var effect = ExhaustEffectCatalog.LoadFile(Data("effects", "exhaust.json")).Find(id);
        var flash = effect.Layers.First(l => l.Name == "methane-ignition");
        var cutoff = effect.Layers.First(l => l.Name == "fuel-rich-cutoff");

        // Raptors light from spark torches: green would be copper burning.
        Assert.DoesNotContain(effect.Layers, l => l.HasIgnitionEnvelope && l.InnerColor.Y > l.InnerColor.X);

        Assert.True(flash.HasIgnitionEnvelope && flash.AtmosphereIntensity.Evaluate(1) > 0.2f);
        Assert.True(cutoff.HasShutdownEnvelope && cutoff.AtmosphereIntensity.Evaluate(1) == 0);

    }

}
