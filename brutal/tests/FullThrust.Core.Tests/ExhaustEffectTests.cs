using FullThrust.Core.Effects;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

public class ExhaustEffectTests {

    private static string ExhaustPath => Path.Combine(AppContext.BaseDirectory, "data", "effects", "exhaust.json");

    [Fact]
    public void FloatCurveInterpolatesAndClamps() {

        var curve = new FloatCurve((0.0f, 0.2f), (0.5f, 1.0f), (1.0f, 0.4f));

        Assert.Equal(0.2f, curve.Evaluate(-0.5f), 4);
        Assert.Equal(0.2f, curve.Evaluate(0.0f), 4);
        Assert.Equal(0.6f, curve.Evaluate(0.25f), 4);
        Assert.Equal(1.0f, curve.Evaluate(0.5f), 4);
        Assert.Equal(0.7f, curve.Evaluate(0.75f), 4);
        Assert.Equal(0.4f, curve.Evaluate(1.0f), 4);
        Assert.Equal(0.4f, curve.Evaluate(2.0f), 4);

    }

    [Fact]
    public void CatalogLoadsStandardPropellantTemplates() {

        var catalog = ExhaustEffectCatalog.LoadFile(ExhaustPath);

        var methalox = catalog.Find("methalox-staged");
        var methaloxVac = catalog.Find("methalox-vacuum");
        var keroloxGg = catalog.Find("kerolox-gas-generator");
        var keroloxStaged = catalog.Find("kerolox-staged");
        var hydrolox = catalog.Find("hydrolox");

        Assert.NotEmpty(methalox.Layers);
        Assert.NotEmpty(methaloxVac.Layers);
        Assert.NotEmpty(keroloxGg.Layers);
        Assert.NotEmpty(keroloxStaged.Layers);
        Assert.NotEmpty(hydrolox.Layers);

        // RP-1 gas generator carries noticeably heavier soot than clean staged methalox or hydrolox.
        Assert.True(keroloxGg.SmokeSoot > methalox.SmokeSoot * 5.0f);
        Assert.Equal(0.0f, hydrolox.SmokeSoot);

        // Methalox includes individual Mach diamonds, afterburning sheath, vacuum fan, and impingement layers.
        Assert.Contains(methalox.Layers, l => l.Scope == ExhaustLayerScope.Engine && l.Kind == ExhaustLayerKind.Diamonds);
        Assert.Contains(methalox.Layers, l => l.Scope == ExhaustLayerScope.Cluster && l.Kind == ExhaustLayerKind.Sheath);
        Assert.Contains(methalox.Layers, l => l.Scope == ExhaustLayerScope.Cluster && l.Kind == ExhaustLayerKind.VacuumFan);
        Assert.Contains(methalox.Layers, l => l.Scope == ExhaustLayerScope.Impingement);

        // RP-1 gas generator includes its iconic emerald TEA-TEB ignition flash and opaque soot column.
        var teaTeb = Assert.Single(keroloxGg.Layers, l => l.Kind == ExhaustLayerKind.Transient);

        Assert.True(teaTeb.InnerColor.Y > teaTeb.InnerColor.X && teaTeb.InnerColor.Y > teaTeb.InnerColor.Z);
        Assert.Contains(keroloxGg.Layers, l => l.Kind == ExhaustLayerKind.Soot && l.Extinction > 0.3f);

    }

    [Theory]
    [MemberData(nameof(FlightTests.VehicleFiles), MemberType = typeof(FlightTests))]
    public void VehicleEnginesResolveExhaustAndShockSpacing(string file) {

        var vehicle = VehicleCatalog.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "vehicles", file));
        var catalog = ExhaustEffectCatalog.LoadFile(ExhaustPath);

        foreach (var slot in vehicle.Engines) {

            var engine = slot.Engine;
            var effect = catalog.Find(engine.Data.Exhaust);

            Assert.NotEmpty(effect.Layers);

            var slSpacing = engine.ShockCellSpacing(EngineDefinition.SeaLevelPressure, 1.0);
            var slThinning = engine.Thinning(EngineDefinition.SeaLevelPressure, 1.0);
            var vacThinning = engine.Thinning(0.01, 1.0);

            Assert.InRange(slSpacing, 0.5, 18.0);
            Assert.InRange(slThinning, 0.0, 0.35);
            Assert.True(vacThinning > 0.9);

        }

    }

}
