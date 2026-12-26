using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Orbits;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Tests;

internal static class TestData {

    public static string EarthMoonPath => Path.Combine(AppContext.BaseDirectory, "data", "celestial", "earth-moon.json");

    // Read only: tests that change a design copy it first.
    public static DesignLibrary Library { get; } = DesignLibrary.Load(Path.Combine(AppContext.BaseDirectory, "data", "design"));

    public static DesignCatalog Catalog { get; } = DesignCatalog.Load(Path.Combine(AppContext.BaseDirectory, "data", "designs"), "");

    // Ids of the vehicles that come with the game.
    public static IEnumerable<object[]> Vehicles() => Catalog.Vehicles.Select(v => new object[] { v.Id });

    // Those of them that go to orbit.
    public static IEnumerable<object[]> Orbital() => Catalog.Vehicles.Where(v => !Catalog.Mission(v.Mission)!.Suborbital).Select(v => new object[] { v.Id });

    // One of them as its own mission has it fly.
    public static VehicleDefinition Vehicle(string id, string? mission = null) {

        var design = Catalog.Vehicle(id)!;
        var compiled = VehicleCompiler.Compile(design, Catalog.Mission(mission ?? design.Mission)!, Library);

        Assert.Empty(compiled.Problems);

        return VehicleDefinition.Build(compiled.Data);

    }

    public static CelestialSystem EarthMoon() => CelestialSystemLoader.LoadFile(EarthMoonPath, new KeplerPropagator());

}
