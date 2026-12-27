using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// Clear of the tank too low and slow for an entry: nose up as it falls back into the air, then out of the dive at a load it bears, until the glide can take over. The Shuttle's own steps (PUB).
public sealed class AbortRecoveryProgram : GuideProgram {

    private const double Degree = Math.PI / 180;
    private const double Gravity = 9.80665;

    // Seconds and m/s^2 it pushes off for, and its angle by then.
    private const double Clearing = 10;
    private const double Away = 0.3;
    private const double ClearAngle = 10;

    // Gravities it pulls out with: so many, and one more for so many metres a second it sinks by as it first weighs its own weight again (PUB); the least and the most, and how far short of that it begins to ease its angle.
    private const double Usual = 0.65;
    private const double Sinking = 304.8;
    private const double Lightest = 2;
    private const double Heaviest = 3.2;
    private const double Early = 0.4;

    // The least angle it eases to, and metres a second of sinking at which the dive is over.
    private const double Least = 10;
    private const double Over = 98;

    public override bool Update(GuideContext context, ref GuideState state) {

        ref var glide = ref state.Glide;

        if (context.First) {

            glide = new GlideState { Turn = double.NaN, Profile = Lightest };
            glide.Enter(GlideLeg.Raise, context.Time);

        }

        var phase = context.Phase;
        var sight = new GlideSight(context);
        var most = phase.Get("angle", 50) * Degree;
        var alpha = most;

        new GlidePlan(context).Lay(context, ref glide, sight);
        GlideHelm.Report(context, ref glide, sight);
        AbortCraft.Dump(context, state);
        state.EventTime = 0;

        if (context.Elapsed < Clearing) {

            // Already nose high after a contingency, it stays that way.
            alpha = Math.Clamp(sight.Alpha, ClearAngle * Degree, most);
            state.Shove = context.Vessel.Rotation * double3.UnitX * -Away;

        } else if (glide.Leg == GlideLeg.Raise) {

            var load = Load(sight, sight.Alpha) / Gravity;

            if (load < 1) {

                glide.Profile = Math.Clamp(Usual - sight.Climb / Sinking, Lightest, Heaviest);

            }

            if (load > glide.Profile - Early) {

                glide.Enter(GlideLeg.Pull, context.Time);

            }

        }

        if (glide.Leg == GlideLeg.Pull) {

            alpha = Bearing(sight, glide.Profile * Gravity, Least * Degree, Math.Min(most, 45 * Degree));

        }

        GlideHelm.Set(context, state, "speedbrake", 0);
        GlideHelm.Fly(context, ref state, sight, alpha, 0);

        return glide.Leg == GlideLeg.Pull && sight.Climb > -Over;

    }

    // Metres a second squared square to its belly at an angle.
    private static double Load(in GlideSight sight, double alpha) {

        var (raise, drag) = sight.Air(alpha);

        return raise * Math.Cos(alpha) + drag * Math.Sin(alpha);

    }

    // The angle at which that comes to so much.
    private static double Bearing(in GlideSight sight, double load, double least, double most) {

        for (var i = 0; i < 14; i++) {

            var middle = (least + most) / 2;

            (least, most) = Load(sight, middle) < load ? (middle, most) : (least, middle);

        }

        return (least + most) / 2;

    }

}
