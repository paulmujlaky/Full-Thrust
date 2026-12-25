namespace FullThrust.Core.Design;

// Engines of one kind on a stage.
public sealed class EngineChoice {

    // One of the vehicle's own designs, or an engine from the library.
    public string Engine { get; set; } = "";

    public int Count { get; set; } = 1;

}

// One stage as its designer sees it.
public sealed class StageDesign {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    // The family it is built after.
    public string Kit { get; set; } = "";

    // Metres.
    public double Diameter { get; set; }

    // Kilograms in the main tanks.
    public double Propellant { get; set; }

    // In the order the kit mounts them, from the middle out.
    public List<EngineChoice> Engines { get; set; } = [];

    // What it carries of the kit's options: legs, fins.
    public List<string> Options { get; set; } = [];

}

// Boosters strapped to the lowest stage, all alike and spread evenly round it.
public sealed class SideDesign {

    public int Count { get; set; } = 2;

    public StageDesign Stage { get; set; } = new();

}

// What rides on top.
public sealed class CargoDesign {

    // One of the library's payloads, and what it weighs in kilograms; none leaves the top bare.
    public string Payload { get; set; } = "";

    public double Mass { get; set; }

    // standard or long; empty for none.
    public string Fairing { get; set; } = "";

    // Metres.
    public double FairingDiameter { get; set; } = 5.33;

}

// A whole launcher as its designer sees it. The compiler turns it into the vehicle that flies.
public sealed class VehicleDesign {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public string Manufacturer { get; set; } = "";

    public string Description { get; set; } = "";

    public List<string> Sources { get; set; } = [];

    // Engines changed from the library's.
    public List<EngineDesign> Engines { get; set; } = [];

    // Bottom of the stack first.
    public List<StageDesign> Stages { get; set; } = [];

    public SideDesign? Side { get; set; }

    public CargoDesign? Cargo { get; set; }

    // Another vehicle that this is only a way of flying, so it is not offered beside it.
    public string Variant { get; set; } = "";

    // Kilograms its maker says it takes to low orbit when nothing of it is recovered.
    public double Capacity { get; set; }

    // The mission it was last flown on.
    public string Mission { get; set; } = "";

}
