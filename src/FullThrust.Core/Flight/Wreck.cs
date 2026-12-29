using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

public enum WreckKind {

    Shell,
    Part,
    Engine,

}

// A piece of a vessel that came apart. It moves in its body's own turning frame and stays where it falls.
public sealed class Wreck {

    public required int Id { get; init; }

    public required VehicleDefinition Vehicle { get; init; }

    public required WreckKind Kind { get; init; }

    // A stage for pieces of shell, or the vehicle's index of a part or an engine.
    public required int Index { get; init; }

    // Of the stage's shell.
    public int Cell { get; init; } = -1;

    public required int Body { get; init; }

    public required double Mass { get; init; }

    // Half its size along its own axes, and square metres it shows the air on average.
    public required double3 Half { get; init; }

    public double Area { get; init; }

    public required double Born { get; init; }

    public double3 Position;
    public double3 Velocity;
    public doubleQuat Rotation;
    public double3 Spin;

    // Seconds it still burns, and how many it set out with.
    public double Burning;
    public double Burns;

    public bool Resting;

    // In the water, and how far it has sunk under its float line.
    public bool Afloat;
    public double Sunk;

    // Speed it struck the ground or the sea at, and when; 0 before.
    public double Struck;
    public double StruckAt;

    // Of what is under it over the body's reference radius, as last looked up.
    internal double Ground;
    internal bool Wet;
    internal double3 Looked;

    public double Size => Math.Max(Half.X, Math.Max(Half.Y, Half.Z));

    public double Fire => Burns <= 0 ? 0 : Math.Clamp(Burning / Burns * 1.5, 0, 1);

}
