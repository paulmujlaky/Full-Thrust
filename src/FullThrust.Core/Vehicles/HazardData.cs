namespace FullThrust.Core.Vehicles;

// Odds in one flight that a stage itself lets go, whatever its engines do; each once it is in service, and in its early days.
public sealed class HazardData {

    // As the engines light on the pad.
    public double[] Pad { get; set; } = [0, 0];

    // A tank or a bottle in it, on the way up.
    public double[] Tank { get; set; } = [0, 0];

    // A leak that sets its engine bay on fire.
    public double[] Leak { get; set; } = [0, 0];

    // Pressure lost in its tanks on the way back.
    public double[] Back { get; set; } = [0, 0];

    // Solid motors: a joint that burns through, and a case that bursts.
    public double[] Joint { get; set; } = [0, 0];

    public double[] Case { get; set; } = [0, 0];

    // Seconds of flight in which those on the way up happen.
    public double From { get; set; } = 20;

    public double Until { get; set; } = 140;

}

// When a stage's own charges cut it open.
public sealed class TerminationData {

    // Seconds after it settles on open water, or never.
    public double? Afloat { get; set; }

    // Whether what is left in it goes up as it falls over on the water.
    public bool Topples { get; set; }

}
