using System.Text.Json;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// An engine that exists, with its published figures and the sizes that make it.
public sealed class EngineEntry {

    public string Mixture { get; set; } = "";

    public string Cycle { get; set; } = "";

    public double Throat { get; set; }

    public double Expansion { get; set; }

    public EngineData Data { get; set; } = new();

    public EngineDesign Design => new() {

        Id = Data.Id,
        Name = Data.Name,
        Base = Data.Id,

        Mixture = Mixture,
        Cycle = Cycle,
        Throat = Throat,
        Expansion = Expansion,
        ChamberPressure = Data.ChamberPressure,
        MixtureRatio = Data.MixtureRatio,
        MinThrottle = Data.MinThrottle,
        GimbalDeg = Data.GimbalDeg,

    };

}

// Everything designs are made of, from the files in data/design.
public sealed class DesignLibrary {

    private sealed class PropellantFile {

        public List<PropellantData> Propellants { get; set; } = [];

        public List<MixtureData> Mixtures { get; set; } = [];

    }

    private sealed class SiteFile {

        public List<SiteChoice> Sites { get; set; } = [];

    }

    private sealed class PayloadFile {

        public List<PayloadChoice> Payloads { get; set; } = [];

    }

    private sealed class EngineFile {

        public List<CycleData> Cycles { get; set; } = [];

        public List<EngineEntry> Engines { get; set; } = [];

    }

    public static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    public List<PropellantData> Propellants { get; private init; } = [];

    public List<MixtureData> Mixtures { get; private init; } = [];

    public List<CycleData> Cycles { get; private init; } = [];

    public List<EngineEntry> Engines { get; private init; } = [];

    public List<KitData> Kits { get; private init; } = [];

    public List<SiteChoice> Sites { get; private init; } = [];

    public List<PayloadChoice> Payloads { get; private init; } = [];

    public static DesignLibrary Load(string directory) {

        var propellants = Read<PropellantFile>(Path.Combine(directory, "propellants.json"));
        var engines = Read<EngineFile>(Path.Combine(directory, "engines.json"));
        var sites = Read<SiteFile>(Path.Combine(directory, "sites.json")).Sites;

        foreach (var site in sites.Where(s => s.CountdownOf.Length > 0)) {

            site.Countdown = (sites.Find(s => s.Id == site.CountdownOf) ?? throw Missing("launch site", site.CountdownOf)).Countdown;

        }

        return new DesignLibrary {

            Propellants = propellants.Propellants,
            Mixtures = propellants.Mixtures,
            Cycles = engines.Cycles,
            Engines = engines.Engines,
            Kits = [.. Directory.GetFiles(Path.Combine(directory, "kits"), "*.json").Order(StringComparer.OrdinalIgnoreCase).Select(Read<KitData>)],
            Sites = sites,
            Payloads = Read<PayloadFile>(Path.Combine(directory, "payloads.json")).Payloads,

        };

    }

    public PropellantData Propellant(string name) => Propellants.Find(p => p.Name == name) ?? throw Missing("propellant", name);

    public MixtureData Mixture(string id) => Mixtures.Find(m => m.Id == id) ?? throw Missing("mixture", id);

    public CycleData Cycle(string id) => Cycles.Find(c => c.Id == id) ?? throw Missing("engine cycle", id);

    public EngineEntry Engine(string id) => Engines.Find(e => e.Data.Id == id) ?? throw Missing("engine", id);

    public KitData Kit(string id) => Kits.Find(k => k.Id == id) ?? throw Missing("kit", id);

    public SiteChoice Site(string id) => Sites.Find(s => s.Id == id) ?? throw Missing("launch site", id);

    public PayloadChoice Payload(string id) => Payloads.Find(p => p.Id == id) ?? throw Missing("payload", id);

    private static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? throw new InvalidDataException($"{path} is empty.");

    private static InvalidDataException Missing(string what, string name) => new($"The design library has no {what} '{name}'.");

}
