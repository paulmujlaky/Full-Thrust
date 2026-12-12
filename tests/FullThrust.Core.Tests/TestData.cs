using FullThrust.Core.Bodies;
using FullThrust.Core.Orbits;

namespace FullThrust.Core.Tests;

internal static class TestData {

    public static string EarthMoonPath => Path.Combine(AppContext.BaseDirectory, "data", "celestial", "earth-moon.json");

    // Terrain comes from small packs baked for the tests, since the real ones are machine-local.
    public static CelestialSystem EarthMoon() => CelestialSystemLoader.LoadFile(EarthMoonPath, new KeplerPropagator(), TerrainFixture.Factory);

}
