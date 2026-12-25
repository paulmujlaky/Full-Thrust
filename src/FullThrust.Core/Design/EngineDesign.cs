namespace FullThrust.Core.Design;

// An engine as its designer sees it: what it burns, how it is fed, and the few sizes that settle everything else.
public sealed record EngineDesign {

    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    // The library engine it started from, whose measured figures it is scaled from.
    public string Base { get; init; } = "";

    public string Mixture { get; init; } = "";

    public string Cycle { get; init; } = "";

    // Metres across the throat.
    public double Throat { get; init; }

    // Exit area over throat area.
    public double Expansion { get; init; }

    // Pascals in the chamber at full throttle.
    public double ChamberPressure { get; init; }

    // Oxidizer to fuel by mass.
    public double MixtureRatio { get; init; }

    // Lowest throttle as a share of full thrust, and the swing of the nozzle to either side.
    public double MinThrottle { get; init; }

    public double GimbalDeg { get; init; }

    // Whether anything but the name differs.
    public bool Same(EngineDesign other) => this with { Id = other.Id, Name = other.Name } == other;

}
