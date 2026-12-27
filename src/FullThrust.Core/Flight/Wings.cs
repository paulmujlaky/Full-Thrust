using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// What the air does to a stage with wings, from tables by Mach number and angle of attack.
public static class Wings {

    // Of the load it is flown to, what breaks it.
    public const double Breaking = 1.6;

    // Metres over the ground under which the assist can no longer be given the craft.
    public const double LowestAssist = 610;

    // Degrees past the tables over which it turns into a flat plate, and that plate's push.
    private const double Fade = 12;
    private const double Flat = 1.7;

    // What the flap under its tail trims away of its pitching, as a share of its chord (EST).
    private const double Trim = 0.1;

    // Lift won close over the ground, and of the span the height of its middle over which that fades: a quarter as it touches down (PUB, REP).
    public const double Cushion = 0.5;
    public const double CushionHeight = 0.35;

    // Metres a second of wind on the ground that crews still land in, how it grows with height, and the heights between which it dies away.
    private const double MostWind = 13;
    private const double WindGrowth = 0.14;
    private const double WindFades = 14_000;
    private const double WindEnds = 22_000;

    // Of the wind, how strong its gusts are, and the metres they are wide.
    private const double Gusts = 0.6;
    private const double GustSize = 260;

    // What swings out into the stream shows it little at first.
    private const double Opening = 1.5;

    // Radians the flow comes from under the belly, and from the side of +Z, for a velocity through the air in the vehicle frame.
    public static double Alpha(double3 flow) => Math.Atan2(flow.X, flow.Y);

    public static double Slip(double3 flow) => Math.Asin(Math.Clamp(flow.Z / Math.Max(flow.Length(), 1e-6), -1, 1));

    // Lift and drag coefficients, before anything it has put out.
    public static (double Lift, double Drag) Coefficients(WingData wing, double alpha, double mach) {

        var degrees = alpha * 180 / Math.PI;
        var held = Math.Clamp(degrees, wing.AlphaDeg[0], wing.AlphaDeg[^1]);
        var (row, along) = Between(wing.Mach, mach);
        var (column, across) = Between(wing.AlphaDeg, held);

        double Read(List<double[]> table) => double.Lerp(double.Lerp(table[row][column], table[row][column + 1], across), double.Lerp(table[row + 1][column], table[row + 1][column + 1], across), along);

        var (lift, drag) = (Read(wing.Lift), Read(wing.Drag));
        var past = Math.Clamp(Math.Abs(degrees - held) / Fade, 0, 1);

        if (past <= 0) {

            return (lift, drag);

        }

        var plate = Flat * Math.Sin(alpha);

        return (double.Lerp(lift, plate * Math.Cos(alpha), past), double.Lerp(drag, plate * Math.Sin(alpha) + 0.1, past));

    }

    // Height above the stage's base at which the air takes hold.
    public static double Center(WingData wing, double mach) {

        var (row, along) = Between(wing.Mach, mach);

        return double.Lerp(wing.Center[row], wing.Center[row + 1], along);

    }

    // Whether its own surfaces turn it well enough that its thrusters rest.
    public static bool Steers(Vessel vessel) => vessel.Winged && (vessel.WheelsDown > 0 || vessel.Environment.Mach < 1 && vessel.Environment.DynamicPressure > 1_500);

    // Drag of what is out: gear, speedbrake.
    public static double Extra(Vessel vessel, WingData wing) {

        var total = 0.0;

        foreach (var (group, drag) in wing.Drags) {

            total += vessel.Vehicle.GroupIndex(group) is >= 0 and var index ? drag * Math.Pow(vessel.GroupFraction[index], Opening) : 0;

        }

        return total;

    }

    // The same of one group, so far out.
    public static double Swung(WingData wing, string group, double share) => wing.Drags.GetValueOrDefault(group) * Math.Pow(share, Opening);

    // How many times its lift it has so close to the ground.
    public static double Cushioned(Vessel vessel, WingData wing) => 1 + Cushion * Math.Exp(-Math.Max(vessel.Environment.GroundAltitude, 0) / (CushionHeight * wing.Span));

    // How the air about it moves over the ground, for a wind down there; both along the world's axes.
    public static double3 Drift(Vessel vessel, CelestialSystem system, double3 wind, double time) {

        var height = vessel.Environment.GroundAltitude;

        if (wind == double3.Zero || height > WindEnds || !system[vessel.Environment.Body].InAtmosphere(vessel.Environment.Altitude)) {

            return double3.Zero;

        }

        var body = system[vessel.Environment.Body];
        var up = double3.Normalize(vessel.CenterOfMass - system.StateAt(body.Index, time).Position);
        var level = wind - up * double3.Dot(wind, up);
        var strength = level.Length();

        if (strength < 0.01) {

            return double3.Zero;

        }

        level *= Math.Min(strength, MostWind) / strength;

        // Eddies drift by with the wind, and lie flatter near the ground.
        var turn = body.RotationAt(time);
        var place = system.WorldToBodyFixed(body.Index, vessel.CenterOfMass, time) - doubleQuat.Conjugate(turn) * level * time;
        var gust = turn * Noise.Swirl(place / GustSize, 0x5C1Bu, 3, 0.6) * (Gusts * level.Length());

        gust -= up * (double3.Dot(gust, up) * (1 - Math.Clamp(height / 150, 0, 1)));

        return (level * Math.Pow(Math.Clamp(height, 2, 1000) / 10, WindGrowth) + gust) * (1 - Math.Clamp((height - WindFades) / (WindEnds - WindFades), 0, 1));

    }

    public static void Push(Vessel vessel, StageDefinition stage, double3 flow, double3 spin, double density, double mach, ref double3 force, ref double3 torque) {

        var wing = stage.Data.Wing!;
        var arm = stage.Origin + new double3(0, Center(wing, mach), 0) - vessel.Mass.CenterOfMass;
        var there = flow + double3.Cross(spin, arm);
        var speed = there.Length();

        if (speed < 0.1) {

            return;

        }

        var alpha = Alpha(there);
        var slip = Slip(there);
        var (lift, drag) = Coefficients(wing, alpha, mach);
        var push = 0.5 * density * speed * speed * wing.Area;

        lift *= Cushioned(vessel, wing);
        drag += Extra(vessel, wing);

        var up = new double3(-Math.Cos(alpha), Math.Sin(alpha), 0);
        var pull = up * (push * lift) - there / speed * (push * drag) - double3.UnitZ * (push * wing.Side * slip);

        var tipping = double3.Cross(arm, pull);
        var trimmed = Trim * push * wing.Chord;

        force += pull;
        torque += tipping - double3.UnitZ * Math.Clamp(tipping.Z, -trimmed, trimmed);

        // Turned into the wind by its tail, and held back by the air as it turns.
        var round = push / (2 * speed);

        torque += new double3(

            push * wing.Span * wing.Vane * slip * Math.Cos(alpha) - round * wing.Span * wing.Span * wing.Damping[2] * spin.X,
            -round * wing.Span * wing.Span * wing.Damping[1] * spin.Y,
            -round * wing.Chord * wing.Chord * wing.Damping[0] * spin.Z

        );

    }

    private static (int Index, double Share) Between(double[] steps, double value) {

        var i = 0;

        while (i < steps.Length - 2 && value > steps[i + 1]) {

            i++;

        }

        return (i, Math.Clamp((value - steps[i]) / (steps[i + 1] - steps[i]), 0, 1));

    }

}
