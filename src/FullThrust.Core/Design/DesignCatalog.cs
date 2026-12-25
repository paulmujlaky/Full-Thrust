using System.Text.Json;

namespace FullThrust.Core.Design;

// Vehicles and missions to choose from: those that came with the game, and those the player has made.
public sealed class DesignCatalog {

    private static readonly JsonSerializerOptions Written = new(DesignLibrary.Options) { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly string[] Kinds = ["vehicles", "missions"];

    private readonly string _saved;
    private readonly List<VehicleDesign> _vehicles = [];
    private readonly List<MissionDesign> _missions = [];

    // Ids that came with the game: those are copied rather than changed.
    private readonly HashSet<string> _kept = [];

    private DesignCatalog(string saved) {

        _saved = saved;

    }

    public IReadOnlyList<VehicleDesign> Vehicles => _vehicles;

    public IReadOnlyList<MissionDesign> Missions => _missions;

    public VehicleDesign? Vehicle(string id) => _vehicles.Find(v => v.Id == id);

    public MissionDesign? Mission(string id) => _missions.Find(m => m.Id == id);

    public bool IsPreset(string id) => _kept.Contains(id);

    // `directory` is data/designs; `saved` is where the player's own go, and may not exist yet.
    public static DesignCatalog Load(string directory, string saved) {

        var catalog = new DesignCatalog(saved);

        Read(Path.Combine(directory, "vehicles"), catalog._vehicles);
        Read(Path.Combine(directory, "missions"), catalog._missions);
        catalog._kept.UnionWith(catalog._vehicles.Select(v => v.Id).Concat(catalog._missions.Select(m => m.Id)));

        // One of the player's that cannot be read is left out, and left alone.
        Read(Path.Combine(saved, "vehicles"), catalog._vehicles, strict: false);
        Read(Path.Combine(saved, "missions"), catalog._missions, strict: false);

        return catalog;

    }

    public void Save(VehicleDesign vehicle) => Keep(vehicle, vehicle.Id, _vehicles, v => v.Id, "vehicles");

    public void Save(MissionDesign mission) => Keep(mission, mission.Id, _missions, m => m.Id, "missions");

    // Out of the lists, though not off the disk.
    public void Forget(string id) {

        _vehicles.RemoveAll(v => v.Id == id);
        _missions.RemoveAll(m => m.Id == id);

    }

    public void Delete(string id) {

        if (IsPreset(id)) {

            return;

        }

        Forget(id);

        foreach (var kind in Kinds) {

            var file = Path.Combine(_saved, kind, id + ".json");

            if (File.Exists(file)) {

                File.Delete(file);

            }

        }

    }

    // An id for a new design, made from its name, that nothing else has.
    public string NewId(string name) {

        var letters = new string([.. name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]).Trim('-');
        var stem = letters.Length > 0 ? letters : "design";
        var id = stem;

        for (var n = 2; Vehicle(id) is not null || Mission(id) is not null || Kinds.Any(k => File.Exists(Path.Combine(_saved, k, id + ".json"))); n++) {

            id = $"{stem}-{n}";

        }

        return id;

    }

    private void Keep<T>(T design, string id, List<T> list, Func<T, string> name, string kind) {

        if (IsPreset(id)) {

            throw new InvalidOperationException($"'{id}' came with the game; save a copy under an id of its own.");

        }

        var at = list.FindIndex(d => name(d) == id);

        if (at < 0) {

            list.Add(design);

        } else {

            list[at] = design;

        }

        Directory.CreateDirectory(Path.Combine(_saved, kind));
        File.WriteAllText(Path.Combine(_saved, kind, id + ".json"), JsonSerializer.Serialize(design, Written));

    }

    private static void Read<T>(string directory, List<T> list, bool strict = true) {

        if (!Directory.Exists(directory)) {

            return;

        }

        foreach (var file in Directory.GetFiles(directory, "*.json").Order(StringComparer.OrdinalIgnoreCase)) {

            try {

                list.Add(JsonSerializer.Deserialize<T>(File.ReadAllText(file), DesignLibrary.Options) ?? throw new InvalidDataException($"{file} is empty."));

            } catch (Exception error) when (!strict && error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException) { }

        }

    }

}
