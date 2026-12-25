using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FullThrust.Core.Design;

// What rehearsals found, kept on disk so that a mission is only flown through again once it, its vehicle or the game has changed.
public sealed class PlanCache {

    private sealed class Entry {

        public MissionTuning Tuning { get; set; } = new();

        public Rehearsal Rehearsal { get; set; } = new();

        public List<string> Problems { get; set; } = [];

    }

    private static readonly TimeSpan Unused = TimeSpan.FromDays(60);

    private static readonly JsonSerializerOptions Format = new() {

        IncludeFields = true,
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,

    };

    private readonly string _directory;
    private readonly DesignLibrary _library;
    private readonly string _stamp;

    // `sources` are the files flights follow from besides the designs.
    public PlanCache(string directory, DesignLibrary library, IEnumerable<string> sources) {

        _directory = directory;
        _library = library;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        hash.AppendData(typeof(PlanCache).Module.ModuleVersionId.ToByteArray());

        foreach (var file in sources.Order(StringComparer.Ordinal)) {

            hash.AppendData(File.ReadAllBytes(file));

        }

        _stamp = Convert.ToHexString(hash.GetHashAndReset());

    }

    public MissionPlan? Find(VehicleDesign vehicle, MissionDesign mission) {

        try {

            if (JsonSerializer.Deserialize<Entry>(File.ReadAllText(PathOf(vehicle, mission)), Format) is not { } entry) {

                return null;

            }

            return new MissionPlan(VehicleCompiler.Compile(vehicle, mission, _library, entry.Tuning).Data, entry.Tuning, entry.Rehearsal, entry.Problems);

        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) {

            return null;

        }

    }

    // The game plans again where it cannot keep a plan, so failing to write one is no error.
    public void Keep(VehicleDesign vehicle, MissionDesign mission, MissionPlan plan) {

        var path = PathOf(vehicle, mission);

        try {

            Directory.CreateDirectory(_directory);

            foreach (var file in Directory.EnumerateFiles(_directory, "*.json").Where(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > Unused)) {

                File.Delete(file);

            }

            File.WriteAllText(path, JsonSerializer.Serialize(new Entry { Tuning = plan.Tuning, Rehearsal = plan.Rehearsal, Problems = [.. plan.Problems] }, Format));

        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

    }

    private string PathOf(VehicleDesign vehicle, MissionDesign mission) {

        // What they are called changes nothing about how they fly.
        var (nameless, unnamed) = (StageBuilder.Copy(vehicle), StageBuilder.Copy(mission));

        (nameless.Id, nameless.Name, nameless.Manufacturer, nameless.Description, nameless.Mission) = ("", "", "", "", "");
        (unnamed.Id, unnamed.Name, unnamed.Description) = ("", "", "");

        var designs = JsonSerializer.SerializeToUtf8Bytes(new { Vehicle = nameless, Mission = unnamed });

        return Path.Combine(_directory, Convert.ToHexString(SHA256.HashData([.. designs, .. Convert.FromHexString(_stamp)]).AsSpan(0, 12)).ToLowerInvariant() + ".json");

    }

}
