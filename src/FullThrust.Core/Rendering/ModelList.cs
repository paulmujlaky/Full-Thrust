using FullThrust.Core.Bodies;
using FullThrust.Core.Design;

namespace FullThrust.Core.Rendering;

// The models that vehicles, payloads and launch sites are drawn with. Most are converted from mods by tools/fetch-mods.sh, and the game does not start without them.
public static class ModelList {

    public const string DroneShip = "site/drone-ship/drone-ship.glb";

    public const string PayloadSeat = "kits/falcon/payload-adapter.glb";
    public const string Fairing = "kits/falcon/fairing.glb";
    public const string LongFairing = "kits/falcon/fairing-long.glb";

    // Each of them once, relative to data/models.
    public static IReadOnlyList<string> All(DesignLibrary library, CelestialSystemData system) {

        var stages = library.Kits.Select(k => k.Stage).ToList();
        var structures = system.Bodies.SelectMany(b => b.Terrain?.Sites ?? []).SelectMany(s => s.Structures);

        IEnumerable<string?> models = [

            DroneShip,
            PayloadSeat,
            Fairing,
            LongFairing,
            .. stages.Select(s => s.Model),
            .. stages.SelectMany(s => s.Hull).Select(h => h.Model),
            .. stages.SelectMany(s => s.Parts).Select(p => p.Model),
            .. library.Engines.Select(e => e.Data.Model),
            .. library.Payloads.Select(p => p.Model),
            .. structures.Select(s => s.Model),

        ];

        return [.. models.Where(m => !string.IsNullOrEmpty(m)).Select(m => m!).Distinct(StringComparer.OrdinalIgnoreCase)];

    }

    public static IReadOnlyList<string> Missing(DesignLibrary library, CelestialSystemData system, string modelsRoot) => [.. All(library, system).Where(m => !File.Exists(Path.Combine(modelsRoot, m)))];

}
