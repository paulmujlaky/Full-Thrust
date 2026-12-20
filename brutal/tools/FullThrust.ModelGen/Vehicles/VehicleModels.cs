using FullThrust.Assets;
using FullThrust.Core.Vehicles;

namespace FullThrust.ModelGen.Vehicles;

// Builds the models a vehicle's definition names, from that definition's own dimensions, so the shape drawn and the shape flown agree.
// A new vehicle adds its file to data/vehicles and a builder here.
public static class VehicleModels {

    // Each builder returns its models by file name, written to data/models/vehicles/<id>/.
    private static readonly Dictionary<string, Func<VehicleDefinition, Dictionary<string, ModelData>>> Builders = new() {

        ["starship-v3"] = SepStarship.Build,

    };

    public static void Build(string vehiclesDirectory, string modelsRoot, string? only) {

        // Third-party part models live outside the tracked tree, beside data/.
        SepStarship.Assets = Path.GetFullPath(Path.Combine(vehiclesDirectory, "..", "..", "external", "sep", "GameData", "StarshipExpansionProject", "Assets", "BL3"));

        foreach (var vehicle in VehicleCatalog.LoadDirectory(vehiclesDirectory).Vehicles) {

            if (only is not null && !string.Equals(only, vehicle.Id, StringComparison.OrdinalIgnoreCase)) {

                continue;

            }

            if (!Builders.TryGetValue(vehicle.Id, out var builder)) {

                Console.WriteLine($"{vehicle.Id}: no model builder registered.");

                continue;

            }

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
