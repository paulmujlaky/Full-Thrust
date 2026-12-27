namespace FullThrust.Core.Flight.Guidance;

// The parts of a winged craft's way home, in the order they come.
public enum GlideLeg {

    None,

    // Round the Earth until the runway comes within reach, and the burn.
    Wait,
    Burn,

    // Off the tank after an abort: nose up into the air, and out of the dive.
    Raise,
    Pull,

    // Entry: the fall to the air, held to a temperature, in balance, at one drag, and over to the last part.
    Fall,
    Heat,
    Balance,
    Drag,
    Transition,

    // Near the runway: weaving to lose height, on to the heading cone, round it, and lining up.
    Weave,
    Acquire,
    Align,
    Prefinal,

    // The steep slope, the pull out of it, the last flare and the roll.
    Capture,
    Slope,
    Flare,
    Float,
    Roll,

}

// A glide home as its guidance sees it now, for the displays, with what it remembers from step to step. A plain value, so checkpoints copy it whole.
public struct GlideState {

    public GlideLeg Leg;

    // Universal time it began at.
    public double LegStart;

    // Metres still to fly to the threshold, round the cone and all, and how far the runway is off the way it flies, in radians to the right.
    public double Range;
    public double Off;

    // Metres of the wheels over the runway, and those it should have.
    public double Height;
    public double HeightWanted;

    // Metres of height that its height and speed together are over what they should be.
    public double Surplus;

    // Metres a second as its instruments show them: what the air would push as hard with at sea level. 0 while none is asked for.
    public double Speed;
    public double SpeedWanted;

    // Metres a second squared that the air slows it by.
    public double Drag;
    public double DragWanted;

    // Radians: bank to the right, and to the air from under the belly.
    public double Bank;
    public double BankWanted;
    public double Alpha;
    public double AlphaWanted;

    // How far open the speedbrake is, and should be, 0 to 1.
    public double Brake;
    public double BrakeWanted;

    // Metres down the strip from its threshold, and right of its middle.
    public double Along;
    public double Side;

    // The heading cone it goes round: whether it is laid out, which way it turns there (1 right, -1 left), radians still to turn, where along the strip it ends, and its radius there.
    public bool Coned;
    public double Hand;
    public double Turn;
    public double ConeEnd;
    public double ConeRadius;

    // Down on its wheels, and on its nose wheel too.
    public bool Down;
    public bool Level;

    // The attitude asked for, which moves no faster than the craft can follow, and whether it is being flown.
    internal bool Held;
    internal double AlphaNow;
    internal double BankNow;
    internal double SlipNow;
    internal double PitchNow;

    // The same while the pilot has it, and whether that has begun.
    internal bool Handed;
    internal double HandAlpha;
    internal double HandBank;
    internal bool HandRolls;
    internal double HandSlip;
    internal double HandPitch;

    // Drag its profile is laid by, which way it banks, times it has changed sides, and the last heading error.
    internal double Profile;
    internal double BankSide;
    internal int Reversals;
    internal double OffBefore;

    // Seconds until the next look at the profile, sums of the errors in height and speed, and what the speedbrake was set to for the landing.
    internal double Next;
    internal double HeightSum;
    internal double SpeedSum;
    internal double BrakeSet;
    internal int BrakeLooks;

    // Metres nearer the strip than usual that it aims, against the wind, and when the wheels met the ground.
    internal double Closer;
    internal double Touched;

    // Its name on the head-up display.
    public readonly string Word => Leg switch {

        GlideLeg.Wait => "ORBIT",
        GlideLeg.Burn => "DEORB",
        GlideLeg.Raise => "ALREC",
        GlideLeg.Pull => "NZ HLD",
        GlideLeg.Fall => "ENTRY",
        GlideLeg.Heat => "TEMP",
        GlideLeg.Balance => "EQ GL",
        GlideLeg.Drag => "CON D",
        GlideLeg.Transition => "TRAN",
        GlideLeg.Weave => "S-TRN",
        GlideLeg.Acquire => "ACQ",
        GlideLeg.Align => "HDG",
        GlideLeg.Prefinal => "PRFNL",
        GlideLeg.Capture => "CAPT",
        GlideLeg.Slope => "OGS",
        GlideLeg.Flare => "FLARE",
        GlideLeg.Float => "FNLFL",
        GlideLeg.Roll => "ROLL",
        _ => "",

    };

    internal void Enter(GlideLeg leg, double time) {

        if (Leg == leg) {

            return;

        }

        Leg = leg;
        LegStart = time;

    }

}
