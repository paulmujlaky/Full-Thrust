using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// What a winged craft can do when its climb goes wrong: back to where it left from, on across the ocean, a lower orbit, or down wherever that is.
public enum AbortMode {

    None,
    Return,
    Across,
    Orbit,
    Adrift,

}

// Main engines taken together: newtons, kilograms a second, what the craft weighs once they run dry, and the most they may push it by in m/s^2.
public readonly record struct AbortDrive(double Thrust, double Flow, double Dry, double Most) {

    public static AbortDrive Of(GuideContext context, double throttle) {

        var thrust = context.FullThrust(0, out var flow);

        return new AbortDrive(thrust * throttle, flow * throttle, context.Mass - context.Drawn(), context.Phase.Get("maxG", 3) * EngineDefinition.StandardGravity);

    }

    public double Push(double mass) => Math.Min(Thrust / mass, Most);

    public double Burnt(double mass) => Flow * Push(mass) * mass / Thrust;

    // Seconds it takes to gain a speed.
    public double Seconds(double mass, double gain) {

        var exhaust = Thrust / Flow;
        var limited = Thrust / Most;
        var free = mass > limited ? exhaust * Math.Log(mass / limited) : 0;

        return gain <= free ? mass * (1 - Math.Exp(-gain / exhaust)) / Flow : Math.Max(0, mass - limited) / Flow + (gain - free) / Most;

    }

}

// Where a craft is and how it moves, up from the ground and along its course: metres, metres a second, and radians its push stands over the level way ahead.
public record struct AbortPoint(double Radius, double Climb, double Speed, double Range, double Mass, double Lean) {

    // Metres a second the turning ground moves along the course: speeds here are over the ground.
    public double Spin;

}

// The end a powered way is flown to: height and climb there, and a speed over the ground that fits the metres still to go.
public readonly record struct AbortCourse(double Gravity, double Radius, double Climb, double Speed, double Range, double Metres) {

    // Seconds from the end inside which it no longer chases the height, and seconds of a step ahead of itself.
    private const double Settle = 12;
    private const double Step = 4;

    // Metres over the target below which it has fallen out of its way.
    private const double Fallen = -45_000;

    // Speed to end with so many metres from the runway; the same everywhere if no metres are given for one more metre a second.
    public double Wanted(double range) => Metres > 0 ? Speed + (range - Range) / Metres : Speed;

    // Which way to push, in radians over the level way ahead, and the seconds left.
    public double Aim(in AbortPoint point, in AbortDrive drive, out double seconds) {

        var gain = Wanted(point.Range) - point.Speed;
        var push = drive.Push(point.Mass);

        seconds = drive.Seconds(point.Mass, Math.Abs(gain));

        for (var i = 0; i < 12; i++) {

            var end = point.Speed + gain;
            var holding = (Weight(point.Radius, point.Speed + point.Spin) + Weight(Radius, end + point.Spin)) / 2 + (Climb - point.Climb) / Math.Max(seconds, Settle);
            var next = drive.Seconds(point.Mass, Math.Sqrt(gain * gain + holding * holding * seconds * seconds));

            seconds = (seconds + Math.Min(next, 2000)) / 2;
            gain = (gain + Wanted(point.Range - (point.Speed + end) / 2 * seconds) - point.Speed) / 2;

        }

        var horizon = Math.Max(seconds, Settle);
        var rise = 6 * (Radius - point.Radius) / (horizon * horizon) - (4 * point.Climb + 2 * Climb) / horizon + Weight(point.Radius, point.Speed + point.Spin);
        var up = Math.Asin(Math.Clamp(rise / push, -0.45, 0.97));

        return gain < 0 ? Math.PI - up : up;

    }

    // Kilograms left in the tank if it went this way from here, turning no faster than so many radians a second; less than none if it does not get there.
    public double Left(AbortPoint point, in AbortDrive drive, double turn) {

        if (drive.Flow <= 0) {

            return double.NegativeInfinity;

        }

        for (var i = 0; i < 300; i++) {

            var aim = Aim(point, drive, out var seconds);

            if (seconds < Step || point.Mass < drive.Dry) {

                return point.Mass - drive.Dry - drive.Burnt(point.Mass) * seconds;

            }

            if (point.Radius < Radius + Fallen) {

                break;

            }

            var before = point.Lean;

            point.Lean += Math.Clamp(aim - before, -turn * Step, turn * Step);

            var push = drive.Push(point.Mass);
            var lean = (before + point.Lean) / 2;
            var climb = push * Math.Sin(lean) - Weight(point.Radius, point.Speed + point.Spin);
            var faster = push * Math.Cos(lean);

            point.Radius += (point.Climb + climb * Step / 2) * Step;
            point.Range -= (point.Speed + faster * Step / 2) * Step;
            point.Climb += climb * Step;
            point.Speed += faster * Step;
            point.Mass -= drive.Burnt(point.Mass) * Step;

        }

        return double.NegativeInfinity;

    }

    // Metres a second squared that pull it down, less what its way round the Earth takes off.
    private double Weight(double radius, double speed) => Gravity / (radius * radius) - speed * speed / radius;

}
