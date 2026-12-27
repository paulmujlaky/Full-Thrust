using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// Turns the lift and bank a glide needs into an attitude the craft can follow, within what it may be flown to.
public static class GlideHelm {

    private const double Degree = Math.PI / 180;

    // Rates it is turned at in degrees a second: rolled where the air is thin and thick, and pitched likewise.
    private const double SlowRoll = 5;
    private const double QuickRoll = 14;
    private const double SlowPitch = 2;
    private const double QuickPitch = 5;

    // How briskly it closes in on what is asked, per second.
    private const double Quick = 2.5;

    // Degrees to the air it may be held at, by Mach number (REP).
    public static (double Least, double Most) Limits(double mach) => ((mach < 2 ? 1.87 * mach - 2.3 : Math.Min(5.96 * mach - 10.6, 25)) * Degree, Math.Min(3.04 * mach + 18, 48) * Degree);

    // Points it at the flow with an angle and a bank, no faster than it can follow. The slip turns its nose aside from the flow, to the right.
    public static void Fly(GuideContext context, ref GuideState state, in GlideSight sight, double alpha, double bank, double slip = 0) {

        ref var glide = ref state.Glide;

        glide.AlphaWanted = alpha;
        glide.BankWanted = bank;

        if (!state.Engaged || !glide.Held) {

            Take(ref glide, sight);
            glide.Held = state.Engaged;

        }

        var thick = GuideMath.Smooth(sight.Mach, 4, 1);
        var pitching = Close(ref glide.AlphaNow, alpha, double.Lerp(SlowPitch, QuickPitch, thick) * Degree, context.DeltaTime);
        var rolling = Close(ref glide.BankNow, bank, double.Lerp(SlowRoll, QuickRoll, thick) * Degree, context.DeltaTime);
        var turning = Close(ref glide.SlipNow, slip, 3 * Degree, context.DeltaTime);

        (state.Attitude, state.Spin) = Hold(sight, glide.AlphaNow, glide.BankNow, glide.SlipNow, pitching, rolling, turning);
        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;

    }

    // Begins from how the craft flies now.
    public static void Take(ref GlideState glide, in GlideSight sight) {

        glide.AlphaNow = sight.Alpha;
        glide.BankNow = sight.Bank;
        glide.SlipNow = 0;

    }

    // An attitude to the flow, and how fast it turns with the flow and by itself, in radians a second along the world's axes.
    public static (doubleQuat Attitude, double3 Spin) Hold(in GlideSight sight, double alpha, double bank, double slip, double pitching, double rolling, double turning) {

        var pull = sight.Lift * Math.Cos(bank) + sight.Right * Math.Sin(bank);
        var wing = sight.Right * Math.Cos(bank) - sight.Lift * Math.Sin(bank);
        var ahead = sight.Way * Math.Cos(slip) + wing * Math.Sin(slip);
        var nose = ahead * Math.Cos(alpha) + pull * Math.Sin(alpha);
        var belly = ahead * Math.Sin(alpha) - pull * Math.Cos(alpha);

        // The flow swings round as the lift and its weight bend its way.
        var gravity = sight.Vessel.Environment.Gravity;
        var bend = pull * sight.Air(alpha).Raise + gravity - sight.Way * double3.Dot(gravity, sight.Way);
        var spin = sight.Pressure > 1 ? double3.Cross(sight.Way, bend) / sight.Speed : double3.Zero;

        // Pitching up turns it about its right wing, rolling right about the flow, and turning right about its belly.
        return (GuideMath.Attitude(nose, belly), spin + wing * pitching + sight.Way * rolling - pull * turning);

    }

    // Moves a value towards another at a rate at most, and returns the rate.
    private static double Close(ref double value, double wanted, double most, double deltaTime) {

        var rate = Math.Clamp((wanted - value) * Math.Min(Quick, 1 / Math.Max(deltaTime, 1e-3)), -most, most);

        value += rate * deltaTime;

        return rate;

    }

    // Sets the speedbrake, and other groups that move, while the guidance has the craft.
    public static void Set(GuideContext context, in GuideState state, string group, double share) {

        if (state.Engaged && context.Vessel.Vehicle.GroupIndex(group) is >= 0 and var index) {

            context.Vessel.GroupTarget[index] = Math.Clamp(share, 0, 1);

        }

    }

    // Keeps what the displays show up to date.
    public static void Report(GuideContext context, ref GlideState glide, in GlideSight sight) {

        glide.Height = sight.Height;
        glide.Speed = sight.Equivalent;
        glide.Drag = sight.Drag;
        glide.Bank = sight.Bank;
        glide.Alpha = sight.Alpha;
        glide.Along = sight.Along;
        glide.Side = sight.Side;
        glide.Brake = Out(context.Vessel, "speedbrake");
        glide.Down = context.Vessel.WheelsDown > 0;

    }

    public static double Out(Vessel vessel, string group) => vessel.Vehicle.GroupIndex(group) is >= 0 and var index ? vessel.GroupFraction[index] : 0;

}
