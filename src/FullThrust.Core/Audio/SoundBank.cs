using System.Text.Json;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Audio;

public sealed class SoundData {

    // Names of its files, one of which is drawn by lot each time.
    public string[] Files { get; set; } = [];

    // Decibels a metre away, or at the ear for what has no place.
    public double Level { get; set; }

    // Share its pitch is off by at most, to either side.
    public double Vary { get; set; }

}

// One recording of an engine, for as many engines and as many metres as it was made of; either range fades out over a factor of two at its ends.
public sealed class EngineLayerData {

    public string File { get; set; } = "";

    public double[] Engines { get; set; } = [0, 1000];

    public double[] Distance { get; set; } = [0, 1e6];

    // The tone the recorded engines were loudest at in hertz, and metres from them to the microphone.
    public double Tone { get; set; } = 25;

    public double From { get; set; } = 500;

    public IEnumerable<string> Files => ExhaustTone.Names.Select(FileOf);

    public string FileOf(string band) => $"{File}-{band}";

    public double Share(double engines, double distance) => Within(engines, Engines) * Within(distance, Distance);

    private static double Within(double value, double[] range) {

        var rise = range[0] <= 0 ? 1 : Math.Log2(Math.Max(value, 1e-3) / range[0]) + 1;
        var fall = 1 - Math.Log2(Math.Max(value, 1e-3) / range[1]);

        return Math.Clamp(Math.Min(rise, fall), 0, 1);

    }

}

public sealed class EngineSoundData {

    // Engines it is for by their ids, or by their exhausts for those the player made.
    public string[] For { get; set; } = [];

    public List<EngineLayerData> Layers { get; set; } = [];

    // Names of sounds in the bank for one that starts, many that do, and one that stops.
    public string Start { get; set; } = "";

    public string ClusterStart { get; set; } = "";

    public string Stop { get; set; } = "";

}

// What everything sounds like, from data/audio/sounds.json.
public sealed class SoundBank {

    private static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    public Dictionary<string, SoundData> Sounds { get; set; } = [];

    public List<EngineSoundData> Engines { get; set; } = [];

    // Every file named, each once.
    public IEnumerable<string> Files => Sounds.Values.SelectMany(s => s.Files).Concat(Engines.SelectMany(e => e.Layers).SelectMany(l => l.Files)).Distinct();

    public static SoundBank LoadFile(string path) => Parse(File.ReadAllText(path));

    public static SoundBank Parse(string json) {

        var bank = JsonSerializer.Deserialize<SoundBank>(json, Options) ?? new SoundBank();

        foreach (var engine in bank.Engines) {

            foreach (var name in (ReadOnlySpan<string>)[engine.Start, engine.ClusterStart, engine.Stop]) {

                if (!bank.Sounds.ContainsKey(name)) {

                    throw new InvalidDataException($"The sound of engine '{string.Join(", ", engine.For)}' names '{name}', which is not in the bank.");

                }

            }

        }

        return bank;

    }

    public EngineSoundData? Engine(EngineData engine) => Engines.Find(e => e.For.Contains(engine.Id)) ?? Engines.Find(e => e.For.Contains(engine.Exhaust)) ?? Engines.FirstOrDefault();

}
