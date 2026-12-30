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

// One craft of a kit: its name, and the models it has instead of the kit's.
public sealed class VariantData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public Dictionary<string, string> Models { get; set; } = [];

    // Kilograms; 0 for the kit's.
    public double DryMass { get; set; }

}

// A hold open to the side: what lies in it has its foot towards the stage's.
public sealed class BayData {

    // Heights of its two ends over the stage's base, and metres its middle stands off the axis, along x.
    public double Bottom { get; set; }

    public double Top { get; set; }

    public double Off { get; set; }

    public double Diameter { get; set; } = 4.6;

    // The groups that open it and close it again.
    public string Doors { get; set; } = "doors";

}

// A jointed arm: each joint a part of the stage, named in order from the shoulder.
public sealed class ArmData {

    public string Group { get; set; } = "arm";

    public List<string> Joints { get; set; } = [];

    // The part the first joint stands on, which leans out over the side before anything else moves; its motion says how far.
    public string Pedestal { get; set; } = "";

    // Degrees either way that each may turn, and at which each lies in its cradle.
    public List<double[]> Limits { get; set; } = [];

    // Of what takes hold, in the last joint's own frame as it lies at rest, and the way it reaches.
    public double[] Grip { get; set; } = [];

    public double[] Reach { get; set; } = [];

    // Metres over where it lay that it holds a load before letting go, and towards the nose.
    public double Lift { get; set; } = 9;

    public double Ahead { get; set; } = 2;

    // Seconds from its cradle and back.
    public double Seconds { get; set; } = 600;

}

// A family of stages, one file each in data/design/kits: how one of them is built at the size it flies at, from which any other size follows.
public sealed class KitData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    // booster: stands on the pad. side: stands beside one that does. upper: rides on top. craft: part of the spacecraft the rest puts into orbit.
    public string Role { get; set; } = "booster";

    // The kit that takes its place at the side of another.
    public string? Beside { get; set; }

    // Metres that the nozzle of the stage above may hang into its top.
    public double Depth { get; set; }

    // Metres across its top where a cone of its own narrows it; 0 for its full width.
    public double Neck { get; set; }

    // Whether its top is closed by a nose, so that nothing can stand on it.
    public bool Capped { get; set; }

    // Of whatever is added to its hull: paint, carbon or steel.
    public string Finish { get; set; } = "paint";

    // One of the plain tanks, whose hull is made as long and as wide as it needs.
    public bool Plain { get; set; }

    // Runways that one with wings comes home to.
    public List<string> Runways { get; set; } = [];

    // What can become of it once it is spent; see MissionDesign.
    public List<string> Endings { get; set; } = [];

    public List<OptionData> Options { get; set; } = [];

    // The stage at its own size. Its tanks, engines, parts and stations are what everything else is scaled from.
    public StageData Stage { get; set; } = new();

    // How its phases are flown, by the name of the leg: boostback, descent, landing and so on.
    public Dictionary<string, PhaseData> Flight { get; set; } = [];

    // What parting from the stage above takes; the actions call the two lower and upper.
    public List<SequenceActionData> Staging { get; set; } = [];

    // Of a side booster: whether one side of it is meant for the core, its -X.
    public bool Facing { get; set; }

    // What it does by itself on every flight: panels thrown off, engines shut down early. A phase names one of its own legs, and it is meant wherever no stage is named.
    public List<RuleData> Cues { get; set; } = [];

    // Kilograms it keeps in its tanks as it stages, by how it ends.
    public Dictionary<string, double> Reserve { get; set; } = [];

    // For what rides on top: the fairings made for it, and the adapter under the payload.
    public List<FairingData> Fairings { get; set; } = [];

    public SeatData? Seat { get; set; }

    // Ones of its kind with a name and paint of their own.
    public List<VariantData> Variants { get; set; } = [];

    // Of a side booster: how far off the core's axis it stands and where the first of them does, if not beside it at its +X.
    public double Ring { get; set; }

    public double PhaseDeg { get; set; }

    // Degrees round the core that each of so many stands at, where they are not spread evenly.
    public Dictionary<int, double[]> Spread { get; set; } = [];

    // Where a load lies inside it rather than on top.
    public BayData? Bay { get; set; }

    // Its arm, for one that has one.
    public ArmData? Arm { get; set; }

    // Of a station: the collars that a mission may name instead of the usual one.
    public Dictionary<string, DockData> Ports { get; set; } = [];

    // The ship it lands on, if not a drone ship like SpaceX's.
    public DeckData? Ship { get; set; }

    public List<TankData> MainTanks => Stage.Tanks.FindAll(t => !t.Reserve && !t.Bottle);

    public double Propellant => MainTanks.Sum(t => t.Mass);

}
