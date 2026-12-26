using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Something a stage may go without, and the kilograms saved.
public sealed class OptionData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public double Mass { get; set; }

}

// What closes over the payload on top of a stage: two halves of a model, each about the axis and bulging towards +x.
public sealed class FairingData {

    // standard or long.
    public string Id { get; set; } = "standard";

    public string Model { get; set; } = "";

    // Drawing of it for the flight display, a file in data/hud.
    public string? Outline { get; set; }

    // Metres as built, how much of the length its nose takes up, and kilograms of both halves.
    public double Diameter { get; set; }
    public double Length { get; set; }
    public double NoseShare { get; set; } = 0.45;
    public double Mass { get; set; }

}

// What the payload stands on, as built for a stage of this diameter.
public sealed class SeatData {

    public string Model { get; set; } = "";

    public double Diameter { get; set; }
    public double Height { get; set; }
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

    // For what rides on top: the fairings made for it, and the adapter under the payload.
    public List<FairingData> Fairings { get; set; } = [];

    public SeatData? Seat { get; set; }

    // The ship it lands on, if not a drone ship like SpaceX's.
    public DeckData? Ship { get; set; }

    public List<TankData> MainTanks => Stage.Tanks.FindAll(t => !t.Reserve && !t.Bottle);

    public double Propellant => MainTanks.Sum(t => t.Mass);

}
