using Brutal.Numerics;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// How a winged craft stands to the air and to its runway in one step.
public readonly ref struct GlideSight {

    // Metres of its middle over its wheels while they are not out yet.
    private const double Stance = 5.5;

    // Horizontal speed at which it would be in orbit just over the air (PUB).
    private const double Circular = 7853.5;

    public readonly Vessel Vessel;
    public readonly WingData Wing;
    public readonly Runway? Strip;

    // The way it moves through the air, up from that and to the right of it, all square to each other.
    public readonly double3 Way;
    public readonly double3 Lift;
    public readonly double3 Right;
    public readonly double3 Up;

    public readonly double Speed;
    public readonly double Equivalent;
    public readonly double Mach;
    public readonly double Pressure;

    // Metres a second it climbs, and goes over the ground, and the sine of its climb through the air.
    public readonly double Climb;
    public readonly double Ground;
    public readonly double Rise;

    // Radians to the air from under the belly, of bank to the right, and that its nose is over level.
    public readonly double Alpha;
    public readonly double Bank;
    public readonly double Pitch;

    // Metres a second squared: what holds it down once its own way round the Earth is taken off, and what the air makes of it now.
    public readonly double Weight;
    public readonly double Raise;
    public readonly double Drag;

    // Along the strip, over it by the wheels, and to its right; and how those change. Only good near it.
    public readonly double Along;
    public readonly double Height;
    public readonly double Side;
    public readonly double Ahead;
    public readonly double Drift;

    // Way it goes over the ground, in radians to the right of the strip's.
    public readonly double Heading;

    public readonly double Mass;

    public GlideSight(GuideContext context) : this(context.Vessel, context.Up, context.Pad as Runway) {

        if (Strip is null) {

            return;

        }

        var ground = context.AirVelocity + context.Vessel.Environment.Wind;
        var level = ground - Up * double3.Dot(ground, Up);
        var here = context.PadToWorld * double3.UnitY;
        var carried = doubleQuat.Conjugate(context.PadToWorld) * (SpaceMath.FromTo(Up, here) * level);

        Along = context.Offset.X;
        Side = context.Offset.Z;
        Height = context.Offset.Y - Legs(context.Vessel, Up);
        Ahead = carried.X;
        Drift = carried.Z;
        Heading = Math.Atan2(Drift, Ahead);

    }

    public GlideSight(Vessel vessel, double3 up, Runway? strip = null) {

        var environment = vessel.Environment;

        Vessel = vessel;
        Wing = vessel.Vehicle.Stages[vessel.HighestStage].Data.Wing!;
        Strip = strip;
        Up = up;
        Mass = vessel.Mass.Mass;

        Speed = Math.Max(environment.AirSpeed, 1);
        Way = environment.AirSpeed > 1 ? environment.AirVelocity / environment.AirSpeed : vessel.Rotation * double3.UnitY;
        Lift = double3.NormalizeOrZero(up - Way * double3.Dot(up, Way));

        if (Lift == double3.Zero) {

            Lift = double3.Normalize(double3.Cross(Way, Math.Abs(Way.X) < 0.9 ? double3.UnitX : double3.UnitZ));

        }

        Right = double3.Cross(Way, Lift);

        Mach = environment.Mach;
        Pressure = environment.DynamicPressure;
        Equivalent = Math.Sqrt(2 * Pressure / EngineDefinition.SeaLevelDensity);

        var ground = environment.AirVelocity + environment.Wind;

        Climb = double3.Dot(ground, up);
        Ground = Math.Max(Math.Sqrt(Math.Max(ground.LengthSquared() - Climb * Climb, 0)), 1);
        Rise = double3.Dot(Way, up);

        var flow = doubleQuat.Conjugate(vessel.Rotation) * Way;
        var back = vessel.Rotation * -double3.UnitX;

        Alpha = Wings.Alpha(flow);
        Bank = Math.Atan2(double3.Dot(back, Right), double3.Dot(back, Lift));
        Pitch = Math.Asin(Math.Clamp(double3.Dot(vessel.Rotation * double3.UnitY, up), -1, 1));

        var gravity = environment.Gravity.Length();
        var inertial = vessel.Velocity - up * double3.Dot(vessel.Velocity, up);

        Weight = gravity * Math.Sqrt(Math.Max(1 - Rise * Rise, 0)) * (1 - Math.Min(inertial.LengthSquared() / (Circular * Circular), 1));
        (Raise, Drag) = Air(Alpha);

    }

    // Metres a second squared that the air would raise it and slow it by at an angle.
    public (double Raise, double Drag) Air(double alpha) {

        var (lift, drag) = Wings.Coefficients(Wing, alpha, Mach);
        var push = Pressure * Wing.Area / Mass;

        return (lift * Wings.Cushioned(Vessel, Wing) * push, (drag + Wings.Extra(Vessel, Wing)) * push);

    }

    // The angle that makes so much lift, between two others.
    public double AlphaFor(double raise, double least, double most) {

        if (Pressure < 1) {

            return least;

        }

        for (var i = 0; i < 14; i++) {

            var middle = (least + most) / 2;

            if (Air(middle).Raise < raise) {

                least = middle;

            } else {

                most = middle;

            }

        }

        return (least + most) / 2;

    }

    // Metres from its middle straight down to the foot of its main wheels.
    private static double Legs(Vessel vessel, double3 up) {

        for (var p = 0; p < vessel.Parts.Length; p++) {

            if (vessel.Parts[p] && vessel.Vehicle.Parts[p].Data.Wheel is { Brake: > 0 } wheel) {

                if (vessel.GroupDeployed(vessel.Vehicle.GroupIndex(wheel.Requires)) < 0.99) {

                    return Stance;

                }

                var pose = vessel.PartPoses[p];
                var foot = pose.Position + pose.Rotation * VehicleDefinition.Vector(wheel.Point, "wheel point") - vessel.Mass.CenterOfMass;

                return -double3.Dot(vessel.Rotation * new double3(foot.X, foot.Y, 0), up);

            }

        }

        return Stance;

    }

}
