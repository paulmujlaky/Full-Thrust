using Brutal.Numerics;

namespace FullThrust.Core.Flight;

// Whether a returning stage goes for the tower's arms or away from everything.
public enum CatchChoice {

    Open,
    Catch,
    Divert,

}

// What the player or the vehicle's own guidance has decided, and what guidance remembers between steps. A plain value, so checkpoints copy it whole.
public struct GuideState {

    // Index into the vehicle's flight plan; -1 for what follows none.
    public int Phase;

    public double PhaseStart;

    // Steps of the phase already pressed, and when the last was.
    public int Step;
    public double StepTime;

    // The next step is due.
    public bool Ready;

    // The last phase has nothing left to do.
    public bool Done;

    // The assist flies; otherwise it only advises.
    public bool Engaged;

    // The pilot picked the engine count for this phase by hand.
    public bool EngineOverride;

    public CatchChoice Choice;

    // Making for the water rather than the tower.
    public bool Away;

    // The catch is lost, and it comes down beside the tower instead, at a place in the pad's axes.
    public bool Aborted;
    public double3 Aside;

    // The advice: where to point, how hard to push and on how many engines.
    public doubleQuat Attitude;
    public bool HasAttitude;

    // Nothing hangs on where it points for now.
    public bool Loose;

    // Its flywheels hold it exactly there, turning so many radians a second about the world's axes.
    public bool Fixed;
    public double3 Spin;

    public double Throttle;
    public int Engines;

    // Where an unpowered fall ends: fixed to the body, with metres long and right of the aim point.
    public double3 Impact;
    public double ImpactTime;

    // When the landing burn is due, or 0.
    public double BurnTime;

    public double ImpactAge;
    public bool HasImpact;
    public Guidance.FallShape Shape;
    public double MissAlong;
    public double MissAcross;

    // Velocity still to gain and the most there was, metres per second, and universal time of the next thing worth waiting for.
    public double ToGo;
    public double Goal;
    public double EventTime;

    // Universal time up to which it only waits, so that nothing has to be simulated for it: in the past while it is at work, infinity where nothing of its own is to come.
    public double Until;

    // Normal of the orbit plane that passes over the site now and again on return.
    public double3 PlaneNormal;

    // Program's own: which part it is in, when that began, how hard it brakes, how far it banks and which way.
    public int Part;
    public double PartStart;
    public double Bank;
    public double BankSign;

    // The main tanks were told to empty for the entry.
    public bool Dumped;

    // The burn it is making or waiting to make, how much of its speed is there already, and whether it was worked out once more shortly before.
    public Orbits.Burn Burn;
    public double Gained;
    public bool Checked;

    // Orbital energy the burn is to end with, in J/kg about the body it is worked out for.
    public double Energy;

    // The burn while it is still being worked out.
    public Task<Guidance.Solution>? Solving;

    // Universal time of the arrival its whole way is laid for, or 0.
    public double Arrive;

    // Universal time at which its far orbit crosses behind the Moon.
    public double Far;

    // Acceleration asked of the thrusters, in m/s^2 along the world's axes.
    public double3 Shove;

    // Where it means to come down, fixed to the body; zero until it has chosen.
    public double3 Mark;

    // Its collar has met the other craft's.
    public bool Contact;

    // Offset from the catch point in the pad's axes, and how the arms stand to it.
    public double3 Offset;
    public bool HasOffset;

    // The way out it has taken, the main engines it has lost, and universal time of the last loss.
    public Guidance.AbortMode Abort;
    public int Lost;
    public double LostAt;
    public bool LostSeen;

    // The way home of a craft with wings.
    public Guidance.GlideState Glide;

}
