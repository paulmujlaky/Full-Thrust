using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Rendering;

// The models that vehicles, payloads and launch sites are drawn with. Most are converted from mods by tools/fetch-mods.sh, and the game does not start without them.
public static class ModelList {

    // Each of them once, relative to data/models.
    public static IReadOnlyList<string> All(DesignLibrary library, CelestialSystemData system) {

        var stages = library.Kits.Select(k => k.Stage).ToList();
        var structures = system.Bodies.SelectMany(b => b.Terrain?.Sites ?? []).SelectMany(s => s.Structures);

        IEnumerable<string?> models = [

            new DeckData().Model,
            .. library.Kits.Select(k => k.Ship?.Model),
            .. library.Kits.Select(k => k.Seat?.Model),
            .. library.Kits.SelectMany(k => k.Fairings).Select(f => f.Model),
            .. library.Kits.SelectMany(k => k.Variants).SelectMany(v => v.Models.Values),
            .. stages.Select(s => s.Model),
            .. stages.SelectMany(s => s.Hull).Select(h => h.Model),
            .. stages.SelectMany(s => s.Parts).SelectMany(p => new[] { p.Model, p.Parachute?.Canopy, p.Parachute?.Riser }),
            .. library.Engines.Select(e => e.Data.Model),
            .. library.Payloads.SelectMany(p => p.Parts.Select(c => c.Model).Append(p.Model)),
            .. structures.Select(s => s.Model),
            .. system.Bodies.SelectMany(b => b.Terrain?.Grounds ?? []).Select(g => g.Model),

        ];

        return [.. models.Where(m => !string.IsNullOrEmpty(m)).Select(m => m!).Distinct(StringComparer.OrdinalIgnoreCase)];

    }

    public static IReadOnlyList<string> Missing(DesignLibrary library, CelestialSystemData system, string modelsRoot) => [.. All(library, system).Where(m => !File.Exists(Path.Combine(modelsRoot, m)))];

}
