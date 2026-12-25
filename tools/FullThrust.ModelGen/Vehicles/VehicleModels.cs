using FullThrust.Assets;
using FullThrust.Core.Design;
using FullThrust.Core.Vehicles;

namespace FullThrust.ModelGen.Vehicles;

// Builds the models a vehicle's definition names, from that definition's own dimensions, so the shape drawn and the shape flown agree.
// A vehicle of its own shape adds its kits to data/design/kits and a builder here.
public static class VehicleModels {

    // Each builder returns its models by file name, written to data/models/vehicles/<id>/.
    private static readonly Dictionary<string, Func<VehicleDefinition, Dictionary<string, ModelData>>> Builders = new() {

        ["starship-v3"] = SepStarship.Build,

    };

    public static void Build(string data, string modelsRoot, string? only) {

        // Third-party part models live outside the tracked tree, beside data/.
        SepStarship.Assets = Path.GetFullPath(Path.Combine(data, "..", "external", "sep", "GameData", "StarshipExpansionProject", "Assets", "BL3"));

        var library = DesignLibrary.Load(Path.Combine(data, "design"));
        var catalog = DesignCatalog.Load(Path.Combine(data, "designs"), "");

        foreach (var (id, builder) in Builders) {

            if (only is not null && !string.Equals(only, id, StringComparison.OrdinalIgnoreCase)) {

                continue;

            }

            var design = catalog.Vehicle(id) ?? throw new InvalidDataException($"There is no vehicle '{id}'.");
            var vehicle = VehicleDefinition.Build(VehicleCompiler.Compile(design, catalog.Mission(design.Mission)!, library).Data);
            var models = builder(vehicle);
            var folder = $"vehicles/{vehicle.Id}/";

            Directory.CreateDirectory(Path.Combine(modelsRoot, folder));

            foreach (var (file, model) in models) {

                var output = Path.Combine(modelsRoot, folder, file);

                GltfModelWriter.WriteGlb(model, output, "FullThrust.ModelGen");

                Console.WriteLine($"{folder}{file}: {model.TriangleCount} triangles, {new FileInfo(output).Length / 1024} KiB, bounds {model.BoundsMin} .. {model.BoundsMax}");

            }

            foreach (var needed in Referenced(vehicle)) {

                if (!File.Exists(Path.Combine(modelsRoot, needed))) {

                    throw new InvalidDataException($"{vehicle.Id} names {needed}, which its builder did not make.");

                }

            }

        }

    }

    public static IEnumerable<string> Referenced(VehicleDefinition vehicle) {

        var data = vehicle.Data;

        return data.Engines.Select(e => e.Model)
            .Concat(data.Stages.Select(s => s.Model))
            .Concat(data.Stages.SelectMany(s => s.Parts.Select(p => p.Model)))
            .Where(m => !string.IsNullOrEmpty(m))
            .Select(m => m!)
            .Distinct();

    }

}
