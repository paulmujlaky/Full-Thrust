using System.Text.Json.Serialization;

namespace FullThrust.Core.Design;

[JsonConverter(typeof(JsonStringEnumConverter<PartKind>))]
public enum PartKind {

    Engine,
    Tank,
    Booster,
    Gear,
    Payload,
    Fairing,

}

// Something to build a rocket from, as it lies on the shelf: an engine, a tank, a side booster, legs or fins, or what goes on top.
public sealed class PartChoice {

    public PartKind Kind { get; set; }

    // Of an engine, a tank, a kit or a payload; legs, fins and fairings have their kit's before their own, as in falcon-booster/legs.
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    // The rocket it comes off.
    public string From { get; set; } = "";

}
