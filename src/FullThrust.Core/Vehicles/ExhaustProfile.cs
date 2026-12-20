using System.Text.Json;

namespace FullThrust.Core.Vehicles;

// How one propellant combination and engine cycle burns to the eye. Engines name a profile; the jet's shape comes from the engine's own nozzle.
public sealed class ExhaustProfile {

    public string Id { get; set; } = "";

    public string Description { get; set; } = "";

    // Linear colour of the flame's body, and of its cooler outer sheath.
    public double[] Flame { get; set; } = [1.0, 0.62, 0.28];

    public double[] Sheath { get; set; } = [1.0, 0.5, 0.2];

    // Brightness in dense air against a kerosene flame's 1, where soot and afterburning with the air carry the light.
    public double Brightness { get; set; } = 1;

    // Share of that brightness left in vacuum, where nothing afterburns: high for sooty flames, low for clean ones.
    public double VacuumBrightness { get; set; } = 0.25;

    // How much soot hides what is behind the jet, 0 to 1, and the soot's colour.
    public double Soot { get; set; }

    public double[] SootColor { get; set; } = [0.25, 0.23, 0.21];

    // How white the core burns, 0 to 1.
    public double Core { get; set; } = 0.7;

    // How visible shock diamonds are when the nozzle is off its design pressure, 0 to 1; soot hides them.
    public double Diamonds { get; set; } = 0.8;

    // Visible length in exit radii, at sea level and in vacuum.
    public double LengthSeaLevel { get; set; } = 34;

    public double LengthVacuum { get; set; } = 70;

    // Share of the flame's power thrown as light on its surroundings, against a kerosene flame's 1.
    public double Light { get; set; } = 1;

}

public sealed class ExhaustCatalog {

    private static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    private readonly Dictionary<string, ExhaustProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ExhaustProfile> Profiles => _profiles.Values;

    public static ExhaustCatalog Parse(string json) {

        var catalog = new ExhaustCatalog();

        foreach (var profile in JsonSerializer.Deserialize<List<ExhaustProfile>>(json, Options) ?? []) {

            if (profile.Id.Length == 0) {

                throw new InvalidDataException("An exhaust profile has no id.");

            }

            foreach (var (name, color) in new[] { ("flame", profile.Flame), ("sheath", profile.Sheath), ("sootColor", profile.SootColor) }) {

                if (color.Length != 3) {

                    throw new InvalidDataException($"Exhaust profile '{profile.Id}': {name} needs three components.");

                }

            }

            if (!catalog._profiles.TryAdd(profile.Id, profile)) {

                throw new InvalidDataException($"Exhaust profile '{profile.Id}' is defined twice.");

            }

        }

        return catalog;

    }

    public static ExhaustCatalog LoadFile(string path) => Parse(File.ReadAllText(path));

    public ExhaustProfile Find(string id) => _profiles.TryGetValue(id, out var profile)
        ? profile
        : throw new InvalidDataException($"No exhaust profile '{id}'; known: {string.Join(", ", _profiles.Keys)}.");

}
