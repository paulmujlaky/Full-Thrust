using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Something a stage may go without, and the kilograms saved.
public sealed class OptionData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public double Mass { get; set; }

}

// A family of stages, one file each in data/design/kits: how one of them is built at the size it flies at, from which any other size follows.
public sealed class KitData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    // booster: stands on the pad. side: stands beside one that does. upper: rides on top.
    public string Role { get; set; } = "booster";

    // The kit that takes its place at the side of another.
    public string? Beside { get; set; }

    // Metres that the nozzle of the stage above may hang into its top.
    public double Depth { get; set; }

    // Whether its top is closed by a nose, so that nothing can stand on it.
    public bool Capped { get; set; }

    // Of whatever is added to its hull: paint, carbon or steel.
    public string Finish { get; set; } = "paint";

    // What can become of it once it is spent; see MissionDesign.
    public List<string> Endings { get; set; } = [];

    public List<OptionData> Options { get; set; } = [];

    // The stage at its own size. Its tanks, engines, parts and stations are what everything else is scaled from.
    public StageData Stage { get; set; } = new();

    // How its phases are flown, by the name of the leg: boostback, descent, landing and so on.
    public Dictionary<string, PhaseData> Flight { get; set; } = [];

    // What parting from the stage above takes; the actions call the two lower and upper.
    public List<SequenceActionData> Staging { get; set; } = [];

    // Kilograms it keeps in its tanks as it stages, by how it ends.
    public Dictionary<string, double> Reserve { get; set; } = [];

    public List<TankData> MainTanks => Stage.Tanks.FindAll(t => !t.Reserve && !t.Bottle);

    public double Propellant => MainTanks.Sum(t => t.Mass);

}
