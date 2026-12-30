using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// An engine that exists, with its published figures and the sizes that make it.
public sealed class EngineEntry {

    public string Mixture { get; set; } = "";

    public string Cycle { get; set; } = "";

    public double Throat { get; set; }

    public double Expansion { get; set; }

    public EngineData Data { get; set; } = new();

    // How likely it is to fail, as on the rocket it comes off.
    [JsonIgnore]
    public TroubleData? Trouble { get; set; }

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

    private sealed class TankFile {

        public List<TankChoice> Tanks { get; set; } = [];

    }

    private sealed class PartFile {

        public List<PartChoice> Parts { get; set; } = [];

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

    public List<TankChoice> Tanks { get; private init; } = [];

    // All there is to build a rocket from.
    public List<PartChoice> Parts { get; private init; } = [];

    // Kits fitted with the legs and fins of others, by what they are made of.
    private readonly ConcurrentDictionary<string, KitData> _fitted = [];

    public static DesignLibrary Load(string directory) {

        var propellants = Read<PropellantFile>(Path.Combine(directory, "propellants.json"));
        var engines = Read<EngineFile>(Path.Combine(directory, "engines.json"));
        var sites = Read<SiteFile>(Path.Combine(directory, "sites.json")).Sites;

        foreach (var site in sites.Where(s => s.CountdownOf.Length > 0)) {

            site.Countdown = (sites.Find(s => s.Id == site.CountdownOf) ?? throw Missing("launch site", site.CountdownOf)).Countdown;

        }

        var library = new DesignLibrary {

            Propellants = propellants.Propellants,
            Mixtures = propellants.Mixtures,
            Cycles = engines.Cycles,
            Engines = engines.Engines,
            Kits = [.. Directory.GetFiles(Path.Combine(directory, "kits"), "*.json").Order(StringComparer.OrdinalIgnoreCase).Select(Read<KitData>)],
            Sites = sites,
            Payloads = Read<PayloadFile>(Path.Combine(directory, "payloads.json")).Payloads,
            Tanks = Read<TankFile>(Path.Combine(directory, "tanks.json")).Tanks,

        };

        library.Kits.AddRange(library.Tanks.Where(t => t.Plain).SelectMany(t => t.Build(library)).ToList());

        // The engines that the tanks' own rockets fly with, then the tanks, then the rest.
        foreach (var tank in library.Tanks.Where(t => !t.Plain)) {

            foreach (var mount in new[] { tank.Booster, tank.Upper }.Where(k => k.Length > 0).SelectMany(k => library.Kit(k).Stage.Engines)) {

                if (library.Engine(mount.Engine).Data is { Model: not null } data && !library.Parts.Exists(p => p.Id == data.Id)) {

                    library.Parts.Add(new PartChoice { Kind = PartKind.Engine, Id = data.Id, Name = data.Name, From = tank.From });

                }

            }

        }

        library.Parts.AddRange(library.Tanks.Select(t => new PartChoice { Kind = PartKind.Tank, Id = t.Id, Name = t.Name, From = t.Plain ? "Any size" : t.From }));
        library.Parts.AddRange(Read<PartFile>(Path.Combine(directory, "parts.json")).Parts);

        foreach (var engine in library.Engines) {

            engine.Trouble = library.Kits.Select(k => k.Stage.Engines.Find(m => m.Engine == engine.Data.Id) is { } mount ? k.Stage.Trouble.GetValueOrDefault(mount.Group) : null).FirstOrDefault(t => t is not null);

        }

        return library;

    }

    public PropellantData Propellant(string name) => Propellants.Find(p => p.Name == name) ?? throw Missing("propellant", name);

    public MixtureData Mixture(string id) => Mixtures.Find(m => m.Id == id) ?? throw Missing("mixture", id);

    public CycleData Cycle(string id) => Cycles.Find(c => c.Id == id) ?? throw Missing("engine cycle", id);

    public EngineEntry Engine(string id) => Engines.Find(e => e.Data.Id == id) ?? throw Missing("engine", id);

    public KitData Kit(string id) => Kits.Find(k => k.Id == id) ?? throw Missing("kit", id);

    public TankChoice Tank(string id) => Tanks.Find(t => t.Id == id) ?? throw new InvalidDataException($"Unknown tank '{id}'.");

    // The kit of a stage, with whatever legs and fins it has from others.
    public KitData Kit(StageDesign stage) {

        var kit = Kit(stage.Kit);
        var borrowed = stage.Options.Where(o => o.Contains('/')).Order(StringComparer.Ordinal).ToList();

        return borrowed.Count == 0 ? kit : _fitted.GetOrAdd($"{kit.Id} {string.Join(' ', borrowed)}", _ => borrowed.Aggregate(kit, (fitted, option) => KitFitter.Fit(fitted, Kit(option.Split('/')[0]), option)));

    }

    public SiteChoice Site(string id) => Sites.Find(s => s.Id == id) ?? throw Missing("launch site", id);

    public PayloadChoice Payload(string id) => Payloads.Find(p => p.Id == id) ?? throw Missing("payload", id);

    private static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? throw new InvalidDataException($"{path} is empty.");

    private static InvalidDataException Missing(string what, string name) => new($"The design library has no {what} '{name}'.");

}
