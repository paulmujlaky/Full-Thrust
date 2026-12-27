using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// The pilot's hand on a winged craft: the stick asks for rates of pitch and roll, and what it is let go at is held, turning without slipping.
public static class GlideStick {

    private const double Degree = Math.PI / 180;

    // Degrees a second at full stick, in thin air and in thick, and degrees a full rudder turns the nose from the flow.
    private const double SlowRoll = 6;
    private const double QuickRoll = 18;
    private const double SlowPitch = 2;
    private const double QuickPitch = 5;
    private const double MostSlip = 4;

    private const double MostBank = 80;

    // Gravities the stick cannot pull past, and degrees it may ask for more than the craft has followed.
    private const double MostLoad = 2.5;
    private const double Lead = 6;

    // Mach number over which the angle to the air is held rather than the one to the ground, and cosine of a bank past which only that makes sense.
    private const double Fast = 2.5;
    private const double Steep = 0.7;

    private const double Grip = 2;

    // Seconds of its roll that it takes to stop.
    private const double Coming = 0.55;

    // Sets what the attitude hold is to hold.
    public static void Fly(Vessel vessel, double deltaTime) {

        ref var glide = ref vessel.Guide.Glide;

        var stick = vessel.Controls.Input;
        var sight = new GlideSight(vessel, -double3.Normalize(vessel.Environment.Gravity));
        var thick = GuideMath.Smooth(sight.Mach, 4, 1);

        if (!glide.Handed) {

            glide.Handed = true;
            glide.HandAlpha = sight.Alpha;
            glide.HandBank = sight.Bank;
            glide.HandPitch = sight.Pitch;
            glide.HandSlip = 0;

        }

        vessel.Stiffness = Grip;
        vessel.TurnLimit = 0;

        var pitching = Math.Clamp(stick.Z, -1, 1) * double.Lerp(SlowPitch, QuickPitch, thick) * Degree;

        if (vessel.WheelsDown > 0) {

            Roll(vessel, ref glide, sight, pitching, deltaTime);

            return;

        }

        var rolling = Math.Clamp(stick.Y, -1, 1) * double.Lerp(SlowRoll, QuickRoll, thick) * Degree;
        var slip = Math.Clamp(stick.X, -1, 1) * MostSlip * Degree;
        var turning = Math.Clamp((slip - glide.HandSlip) * 2, -3 * Degree, 3 * Degree);

        glide.HandSlip += turning * deltaTime;

        // Let go of, it stops where its own roll carries it.
        if (rolling != 0 || glide.HandRolls) {

            glide.HandBank = sight.Bank + (rolling != 0 ? 0 : Coming * double3.Dot(vessel.AngularVelocity, sight.Way));

        }

        glide.HandRolls = rolling != 0;
        glide.HandBank = Math.Clamp(glide.HandBank, -MostBank * Degree, MostBank * Degree);
        rolling = Math.Abs(sight.Bank) < MostBank * Degree || rolling * sight.Bank < 0 ? rolling : 0;

        // Slow and near level it holds its nose to the horizon, as the air then sees to the angle by itself.
        var level = Math.Cos(glide.HandBank) * Math.Sqrt(Math.Max(1 - sight.Rise * sight.Rise, 0));
        var before = glide.HandAlpha;

        if (sight.Mach < Fast && level > Steep) {

            var most = Math.Sqrt(level * level + sight.Rise * sight.Rise);

            glide.HandPitch += pitching * deltaTime;
            glide.HandAlpha = Math.Asin(Math.Clamp(Math.Sin(glide.HandPitch) / most, -1, 1)) - Math.Atan2(sight.Rise, level);

        } else {

            glide.HandAlpha += pitching * deltaTime;

        }

        var (least, limit) = GlideHelm.Limits(sight.Mach);

        limit = Math.Min(limit, sight.AlphaFor(MostLoad * 9.80665, 0, limit));
        glide.HandAlpha = Math.Clamp(Math.Clamp(glide.HandAlpha, sight.Alpha - Lead * Degree, sight.Alpha + Lead * Degree), least, Math.Max(limit, least));
        glide.HandPitch = Math.Asin(Math.Clamp(Math.Cos(glide.HandAlpha) * sight.Rise + Math.Sin(glide.HandAlpha) * level, -1, 1));

        var rate = deltaTime > 0 ? Math.Clamp((glide.HandAlpha - before) / deltaTime, -QuickPitch * Degree, QuickPitch * Degree) : 0;

        (vessel.SasTarget, vessel.Swing) = GlideHelm.Hold(sight, glide.HandAlpha, glide.HandBank, glide.HandSlip, rate, rolling, turning);

    }

    // On its wheels only the nose goes up and down; the rest is the wheels' business.
    private static void Roll(Vessel vessel, ref GlideState glide, in GlideSight sight, double pitching, double deltaTime) {

        var level = double3.Normalize(GuideMath.Horizontal(vessel.Rotation * double3.UnitY, sight.Up));
        var side = double3.Cross(level, sight.Up);

        glide.HandPitch = vessel.WheelsDown > 2 && pitching <= 0 ? sight.Pitch : Math.Clamp(glide.HandPitch + pitching * deltaTime, sight.Pitch - Lead * Degree, sight.Pitch + Lead * Degree);
        vessel.SasTarget = GuideMath.Attitude(level * Math.Cos(glide.HandPitch) + sight.Up * Math.Sin(glide.HandPitch), level * Math.Sin(glide.HandPitch) - sight.Up * Math.Cos(glide.HandPitch));
        vessel.Swing = side * pitching;

    }

}
