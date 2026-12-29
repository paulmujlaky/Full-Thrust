using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public sealed class EngineCycleTests {

    private const double Step = 0.02;

    private static readonly VehicleDefinition Vehicle = TestData.Vehicle("starship-v3");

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

        // Raptors light from spark torches: green would be copper burning.
        Assert.DoesNotContain(effect.Layers, l => l.HasIgnitionEnvelope && l.InnerColor.Y > l.InnerColor.X);

        Assert.True(flash.HasIgnitionEnvelope && flash.AtmosphereIntensity.Evaluate(1) > 0.2f);

        // What burns after cutoff is the spilled fuel alone: a flame of its own at the bell bends aside in the wind.
        Assert.DoesNotContain(effect.Layers, l => l.HasShutdownEnvelope);

    }

}
