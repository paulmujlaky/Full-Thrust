using Brutal.Numerics;
using FullThrust.Core.Space;

namespace FullThrust.Core.Flight.Guidance;

// What the programs of an abort have in common.
public static class AbortCraft {

    // The level way from here to a place on the ground.
    public static double3 Toward(GuideContext context, LandingSpot spot) => double3.Normalize(GuideMath.Horizontal(context.Body.RotationAt(context.Time) * spot.Center - context.Position, context.Up));

    // How it stands on its way there, or on any other level way.
    public static AbortPoint Point(GuideContext context, LandingSpot spot, double3 toward) {

        var place = context.Body.RotationAt(context.Time) * spot.Center;
        var spin = double3.Dot(double3.Cross(context.Body.AngularVelocity, context.Position), toward);

        return new AbortPoint(context.Position.Length(), double3.Dot(context.Velocity, context.Up), double3.Dot(context.Velocity, toward) - spin, GuideMath.Angle(place, context.Position) * place.Length(), context.Mass, Math.Atan2(double3.Dot(context.Nose, context.Up), double3.Dot(context.Nose, toward))) { Spin = spin };

    }

    // The end of a climb into orbit as its own guidance has it, for a craft over ground that moves so fast along its way.
    public static AbortCourse Insertion(GuideContext context, double spin) {

        var phase = context.Phase;
        var gravity = context.Body.GravitationalParameter;
        var low = context.Body.Radius + phase.Get("altitude", 200_000);
        var axis = (low + context.Body.Radius + phase.Get("other", low - context.Body.Radius)) / 2;
        var target = phase.Get("cutoff", 0) is > 0 and var cutoff ? context.Body.Radius + cutoff : low;
        var speed = Math.Sqrt(gravity * (2 / target - 1 / axis));
        var level = Math.Sqrt(gravity * low * (2 - low / axis)) / target;

        return new AbortCourse(gravity, target, Math.Sqrt(Math.Max(speed * speed - level * level, 0)), level - spin, 0, 0);

    }

    // Attitude with its belly down and its nose an angle over the way it flies, whichever way it is pushed.
    public static doubleQuat Along(GuideContext context, double alpha) {

        var way = double3.Normalize(context.AirVelocity);
        var lift = double3.Normalize(GuideMath.Horizontal(context.Up, way));
        var attitude = GuideMath.Attitude(way * Math.Cos(alpha) + lift * Math.Sin(alpha), way * Math.Sin(alpha) - lift * Math.Cos(alpha));

        return Hull(context, attitude);

    }

    // An attitude meant for the craft itself, as the way its push is to point.
    public static doubleQuat Hull(GuideContext context, doubleQuat attitude) => context.Phase.Get("line", 0) > 0 ? doubleQuat.Normalize(attitude * doubleQuat.Conjugate(SpaceMath.FromTo(context.PushLine(), double3.UnitY))) : attitude;

    // Lets out what the orbital engines and thrusters would burn, for less weight and a balance further forward.
    public static void Dump(GuideContext context, in GuideState state) {

        var phase = context.Phase;
        var rate = phase.Get("dump", 0);

        if (rate <= 0 || !state.Engaged) {

            return;

        }

        var vessel = context.Vessel;
        var stage = vessel.Vehicle.Stages[vessel.HighestStage];
        var total = 0.0;

        foreach (var t in stage.Tanks) {

            total += Own(vessel, t) ? vessel.Tanks[t] : 0;

        }

        if (total <= phase.Get("dumpTo", 0)) {

            return;

        }

        foreach (var t in stage.Tanks) {

            vessel.Tanks[t] *= Own(vessel, t) ? Math.Max(1 - rate * context.DeltaTime / total, 0) : 1;

        }

    }

    private static bool Own(Vessel vessel, int tank) => !vessel.Vehicle.Tanks[tank].Bottle;

    // Keeps what the displays show of the way home up to date before the glide begins.
    public static void Show(GuideContext context, ref GuideState state) {

        ref var glide = ref state.Glide;

        var sight = new GlideSight(context);

        new GlidePlan(context).Lay(context, ref glide, sight);
        GlideHelm.Report(context, ref glide, sight);

    }

}
