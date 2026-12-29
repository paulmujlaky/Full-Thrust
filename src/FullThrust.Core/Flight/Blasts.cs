using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

public enum BlastKind {

    // Spilt propellants that mix and burn as one ball.
    Fireball,

    // A tank or bottle let go without lighting: cold gas and torn metal.
    Rupture,

    // One engine that came apart.
    Engine,

    // A solid motor's case, with its grain thrown out burning.
    Solid,

    // The cutting charges of a flight termination system.
    Charge,

}

// What burns: how sooty its fire is, and how much of it is only steam and faint flame.
public readonly record struct Fuel(double Soot, double Pale, bool Solid) {

    public static readonly Fuel Plain = new(0.5, 0, false);

    public static Fuel Of(string propellant) => propellant switch {

        "RP-1" => new(1, 0, false),
        "CH4" => new(0.55, 0, false),
        "LH2" => new(0.08, 1, false),
        "Binder" => new(0.35, 0, true),
        "MMH" or "Aerozine 50" => new(0.4, 0.2, false),
        _ => Plain,

    };

}

// Something that burst, fixed to its body: `Height` is metres over what lies beneath, and `Seed` tells one from the next.
public readonly record struct Blast(BlastKind Kind, int Body, double3 Position, double3 Velocity, double Radius, double Mass, Fuel Fuel, double Height, bool Wet, uint Seed, double Time) {

    // Seconds the ball burns, after Gayle and Bransford's launch pad fireballs.
    public double Seconds => Kind == BlastKind.Fireball || Kind == BlastKind.Solid ? Math.Max(0.3 * Math.Pow(Mass, 0.32), 0.5) : 0.6;

    // Metres across the ball of so many kilograms, from the same.
    public static double RadiusOf(double mass) => 1.93 * Math.Pow(Math.Max(mass, 0), 0.32);

}

// What a blast left on the ground or did to the water, for as long as the flight lasts.
public readonly record struct Scar(int Body, double3 Position, double Radius, double Strength, bool Wet, double Time, double Burns) {

    // 1 while what was spilt there still burns, down to 0.
    public double Fire(double time) => Burns <= 0 ? 0 : Math.Clamp(1.4 - 1.4 * (time - Time) / Burns, 0, 1);

}

// What burns on a stage without having brought it down yet.
public struct FireState {

    // 0 none to 1 out of hand.
    public double Heat;

    // Of that, gained each second; below zero it burns out.
    public double Growth;

    // Where it burns, in the vehicle frame.
    public double3 Place;

}

public enum Trouble {

    None,

    // An engine's valve lets go as the engines light, and what is spilt goes up a second later.
    Pad,

    // A helium bottle or tank wall gives way.
    Tank,

    // Its tanks lose their pressure on the way back.
    Slack,

    // A leak feeds a fire over the engines.
    Leak,

    // A solid motor's joint burns through.
    Joint,

    // A solid motor's case bursts.
    Case,

    // A fire, a fall or a shock is about to bring it down.
    Doomed,

    // Range safety has it in hand.
    Terminated,

}

// What is about to go wrong with a stage, and in how many seconds.
public struct StageTrouble {

    public bool Rolled;

    // Whether it has had its chance on the way back too.
    public bool Returned;

    public Trouble Kind;

    public double Fuse;

    // Since it began to show.
    public double Clock;

    // The way a jet out of its side blows, in the vehicle frame, and where from.
    public double3 Way;
    public double3 Place;

}
