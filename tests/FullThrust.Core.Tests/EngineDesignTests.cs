using FullThrust.Core.Design;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

// Engines worked out from their sizes, against the figures their makers publish.
public class EngineDesignTests {

    private static DesignLibrary Library => TestData.Library;

    [Theory]
    [InlineData("merlin-1d")]
    [InlineData("merlin-vac")]
    [InlineData("raptor-3")]
    [InlineData("raptor-3-vac")]
    public void SumsComeCloseToPublishedEngines(string id) {

        var entry = Library.Engine(id);
        var solved = EngineSolver.Solve(entry.Design, Library);

        Assert.InRange(solved.ThrustVacuum / entry.Data.ThrustVacuum, 0.95, 1.05);
        Assert.InRange(solved.IspVacuum / entry.Data.IspVacuum, 0.96, 1.03);
        Assert.InRange(solved.ExitDiameter / entry.Data.ExitDiameter, 0.98, 1.02);
        Assert.InRange(solved.Mass / entry.Data.Mass, 0.7, 1.3);
        Assert.InRange(solved.Length / entry.Data.Length, 0.7, 1.3);

    }

    // Nobody has published what these weigh.
    [Theory]
    [InlineData("be-4")]
    [InlineData("be-3u")]
    public void SumsComeCloseToBlueOriginsThrust(string id) {

        var entry = Library.Engine(id);
        var solved = EngineSolver.Solve(entry.Design, Library);

        Assert.InRange(solved.ThrustVacuum / entry.Data.ThrustVacuum, 0.95, 1.05);
        Assert.InRange(solved.IspVacuum / entry.Data.IspVacuum, 0.96, 1.03);
        Assert.InRange(solved.ExitDiameter / entry.Data.ExitDiameter, 0.98, 1.02);

    }

    [Fact]
    public void UntouchedEngineKeepsItsPublishedFigures() {

        var entry = Library.Engine("raptor-3");
        var built = EngineSolver.Build(entry.Design with { Id = "mine", Name = "Mine" }, Library);

        Assert.Equal("mine", built.Id);
        Assert.Equal(entry.Data.ThrustVacuum, built.ThrustVacuum);
        Assert.Equal(entry.Data.IspVacuum, built.IspVacuum);
        Assert.Equal(entry.Data.Mass, built.Mass);

    }

    // The space shuttle's engine, though nothing here is scaled from it: 2279 kN and 452.3 s in vacuum on hydrogen, with the later wide throat.
    [Fact]
    public void PredictsAnEngineItWasNotFittedTo() {

        var design = Library.Engine("raptor-3").Design with { Mixture = "hydrolox", Cycle = "staged", Throat = 0.274, Expansion = 69, ChamberPressure = 20.64e6, MixtureRatio = 6.03, MinThrottle = 0.67 };
        var solved = EngineSolver.Solve(design, Library);

        Assert.InRange(solved.ThrustVacuum, 2279e3 * 0.95, 2279e3 * 1.05);
        Assert.InRange(solved.IspVacuum, 452.3 * 0.98, 452.3 * 1.02);

    }

    // The Saturn V's first stage engine: 263 s at sea level and 304 s in vacuum at a chamber pressure of 7 MPa.
    [Fact]
    public void PredictsAGasGeneratorEngine() {

        var design = Library.Engine("merlin-1d").Design with { Throat = 0.889, Expansion = 16, ChamberPressure = 7e6, MixtureRatio = 2.27 };
        var solved = EngineSolver.Solve(design, Library);

        Assert.InRange(solved.ThrustSeaLevel, 6770e3 * 0.93, 6770e3 * 1.07);
        Assert.InRange(solved.IspVacuum, 304 * 0.97, 304 * 1.05);
        Assert.InRange(solved.PumpPower, 30e6, 55e6);

    }

    [Fact]
    public void EveryChoiceHasItsPrice() {

        var stock = Library.Engine("merlin-1d").Design;
        var before = EngineSolver.Build(stock, Library);

        var wider = EngineSolver.Build(stock with { Expansion = 25 }, Library);

        Assert.True(wider.IspVacuum > before.IspVacuum);
        Assert.True(wider.ThrustSeaLevel < before.ThrustSeaLevel);
        Assert.True(wider.Mass > before.Mass);
        Assert.True(wider.ExitDiameter > before.ExitDiameter);

        var harder = EngineSolver.Build(stock with { ChamberPressure = 1.2e7 }, Library);

        Assert.True(harder.ThrustVacuum > before.ThrustVacuum * 1.1);
        Assert.True(harder.Mass > before.Mass);

        // Lean and rich of the best mixture both lose.
        Assert.True(EngineSolver.Build(stock with { MixtureRatio = 1.7 }, Library).IspVacuum < before.IspVacuum);
        Assert.True(EngineSolver.Build(stock with { MixtureRatio = 3.3 }, Library).IspVacuum < before.IspVacuum);

    }

    [Fact]
    public void WideNozzlesOnlyRunInThinAir() {

        Assert.True(new EngineDefinition(Library.Engine("merlin-1d").Data).SeparationPressure > EngineDefinition.SeaLevelPressure);
        Assert.True(new EngineDefinition(Library.Engine("raptor-3").Data).SeparationPressure > EngineDefinition.SeaLevelPressure);
        Assert.InRange(new EngineDefinition(Library.Engine("merlin-vac").Data).SeparationPressure, 5_000, 40_000);

    }

    [Fact]
    public void MixtureTablesAreSmooth() {

        foreach (var mixture in Library.Mixtures) {

            for (var ratio = mixture.LeastRatio; ratio < mixture.MostRatio - 0.01; ratio += 0.01) {

                foreach (var pressure in (double[])[1e6, 5e6, 2e7, 4e7]) {

                    Assert.InRange(mixture.VelocityAt(ratio + 0.01, pressure) - mixture.VelocityAt(ratio, pressure), -6, 6);
                    Assert.InRange(mixture.HeatRatioAt(ratio, pressure), 1.09, 1.28);

                }

            }

        }

    }

}
