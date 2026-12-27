using System.Text.Json;
using System.Text.Json.Serialization;

namespace FullThrust.Core.Vehicles;

// One leg of a flight: what the assist flies, which engines it asks for, and where the vehicle goes from here.
public sealed class PhaseData {

    public string Id { get; set; } = "";

    // Shown to the pilot as the assist on offer.
    public string Name { get; set; } = "";

    // Which guidance flies it; see Flight/Guidance.
    public string Program { get; set; } = "hold";

    // Phase that follows, and the one the lower half of a separation takes up.
    public string? Next { get; set; }

    public string? Lower { get; set; }

    // The engine mode it is flown on, for a stage whose engines never all burn together.
    public string? Mode { get; set; }

    // Engine counts in the order the program works through them.
    public List<int> Engines { get; set; } = [];

    // What each press of the step key does, in order. The phase ends with the last of them.
    public List<SequenceStepData> Steps { get; set; } = [];

    // Name of the landing site it makes for, if not the tower it left from.
    public string? Spot { get; set; }

    // Id of a stage whose craft it makes for or waits for.
    public string? Mate { get; set; }

    // Who decides that it goes for the landing: ask leaves it to the pilot, checks goes if everything is in order, always goes whatever happens.
    public string Decide { get; set; } = "ask";

    // Whether a retry can start from here.
    public bool Checkpoint { get; set; }

    // Tuning for the program, which names what it reads.
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Settings { get; set; } = [];

    public double Get(string name, double fallback) {

        foreach (var (key, value) in Settings) {

            if (value.ValueKind == JsonValueKind.Number && string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) {

                return value.GetDouble();

            }

        }

        return fallback;

    }

    // An entry of a list setting, the last one standing in for any past the end.
    public double Get(string name, int index, double fallback) {

        foreach (var (key, value) in Settings) {

            if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 && string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) {

                return value[Math.Min(index, value.GetArrayLength() - 1)].GetDouble();

            }

        }

        return fallback;

    }

}

// How a launch tower's arms take hold of a stage.
public sealed class CatchData {

    // Height above the stage's base of what lands on the arms.
    public double Height { get; set; }

    // Turn about the up axis from how it stands on the pad.
    public double YawDeg { get; set; }

    // The arms start to close once it is this little above them: any wider parts lower down have to be through first.
    public double CloseBelow { get; set; } = 40;

    // Set down on the launch mount afterwards, rather than left hanging.
    public bool SetDown { get; set; }

}

// What breaks a stage.
public sealed class LimitData {

    // Dynamic pressure times the sine of the angle to the flow, in pascals: alone, and carrying what stands on it.
    public double SideLoad { get; set; } = 60_000;

    public double StackSideLoad { get; set; } = 15_000;

    // Metres per second into the ground, and into water.
    public double Touchdown { get; set; } = 4;

    public double Splashdown { get; set; } = 9;

    // Metres per second sideways that legs take before the stage goes over.
    public double Slide { get; set; } = 2.5;

    // Whether it stays upright on solid ground without legs.
    public bool Stands { get; set; } = true;

}
