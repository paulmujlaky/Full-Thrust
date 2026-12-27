using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// When a craft in a near round orbit is in the sun, so that what is worth seeing is not done in the dark.
public static class Daylight {

    // Shares of the sunlit part of an orbit: what is let pass after sunrise, and what is asked for at most.
    private const double Dawn = 0.15;
    private const double Most = 0.8;

    // Seconds, some time from now, until the sun shines on it for so long without a break; none where it always or never does.
    public static double Wait(GuideContext context, double seconds, double from = 0) {

        if (seconds <= 0) {

            return 0;

        }

        var normal = double3.Normalize(double3.Cross(context.Position, context.Velocity));
        var sun = context.System.Sun.DirectionAt(context.Time);
        var flat = sun - normal * double3.Dot(sun, normal);
        var distance = context.Position.Length();
        var edge = Math.Sqrt(Math.Max(1 - Math.Pow(context.Body.Radius / distance, 2), 0));

        if (flat.Length() <= edge) {

            return 0;

        }

        var noon = double3.Normalize(flat);
        var rate = Math.Sqrt(context.Body.GravitationalParameter / Math.Pow(distance, 3));
        var angle = Math.Atan2(double3.Dot(double3.Cross(normal, noon), context.Position), double3.Dot(noon, context.Position)) + rate * from;
        var half = Math.Acos(-edge / flat.Length());
        var since = Math.IEEERemainder(angle + half - Math.PI, Math.Tau) + Math.PI;

        var dawn = 2 * half * Dawn;

        if (since < dawn) {

            return (dawn - since) / rate;

        }

        return since <= 2 * half - Math.Min(rate * seconds, 2 * half * Most) ? 0 : (Math.Tau - since + dawn) / rate;

    }

}
