using System.Text.Json;

namespace FullThrust.Core.Vehicles;

// Every vehicle in a folder of definition files; adding a vehicle is adding a file (and its models).
public sealed class VehicleCatalog {

    private static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    private readonly List<VehicleDefinition> _vehicles = [];

    public IReadOnlyList<VehicleDefinition> Vehicles => _vehicles;

    public VehicleDefinition? Find(string id) => _vehicles.Find(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));

    public static VehicleData Parse(string json) {

        return JsonSerializer.Deserialize<VehicleData>(json, Options) ?? throw new InvalidDataException("Vehicle file is empty.");

    }

    public static VehicleDefinition LoadFile(string path) => VehicleDefinition.Build(Parse(File.ReadAllText(path)));

    public static VehicleCatalog LoadDirectory(string directory) {

        var catalog = new VehicleCatalog();

        if (!Directory.Exists(directory)) {

            return catalog;

        }

        foreach (var file in Directory.GetFiles(directory, "*.json").Order(StringComparer.OrdinalIgnoreCase)) {

            catalog._vehicles.Add(LoadFile(file));

        }

        return catalog;

    }

}
