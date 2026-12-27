using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// On to a cutoff short of orbit from which it glides down to a runway across the ocean. After the Shuttle's own transatlantic abort (PUB).
public sealed class AbortAcrossProgram : GuideProgram {

    private const double Degree = Math.PI / 180;

    // Seconds of flight left, more or less, by when the runway has turned on with the Earth (EST).
    private const double Later = 1_500;

    // Most of the push that goes sideways.
    private const double MostAside = 0.35;

    public override bool Update(GuideContext context, ref GuideState state) {

        AbortCraft.Dump(context, state);

        if (state.Step > 0 || context.Pad is not { } pad) {

            state.Throttle = 0;

            return false;

        }

        AbortCraft.Show(context, ref state);

        var phase = context.Phase;
        var way = Way(context, pad);
        var side = double3.Cross(way, context.Up);
        var point = AbortCraft.Point(context, pad, way);
        var course = Course(context);
        var drive = AbortDrive.Of(context, 1);

        state.PlaneNormal = -side;
        state.HasAttitude = true;
        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 0;

        if (drive.Thrust <= 0) {

            state.Attitude = GuideMath.Attitude(way, -context.Up);

            return false;

        }

        var aim = course.Aim(point, drive, out var seconds);
        var aside = Math.Clamp(-3 * double3.Dot(context.Velocity, side) / Math.Max(seconds, 12) / drive.Push(point.Mass), -MostAside, MostAside);

        // Under its tank until it is well on its way, then heads up.
        if (state.Part == 0 && context.Velocity.Length() > phase.Get("rollSpeed", 4_267)) {

            state.Part = 1;
            state.PartStart = context.Time;

        }

        var roll = state.Part == 0 ? 0 : Math.Min((context.Time - state.PartStart) * phase.Get("rollRate", 5) * Degree, Math.PI);
        var over = way * -Math.Sin(aim) + context.Up * Math.Cos(aim);

        state.Attitude = GuideMath.Attitude(way * Math.Cos(aim) + context.Up * Math.Sin(aim) + side * aside, over * Math.Cos(roll) + side * Math.Sin(roll));
        state.Throttle = context.Limited(phase.Get("maxG", 3));
        state.ToGo = Math.Max(course.Wanted(point.Range) - point.Speed, 0);
        state.EventTime = context.Time + seconds;

        return false;

    }

    public override bool Ready(GuideContext context, in GuideState state) {

        if (context.Pad is not { } pad) {

            return false;

        }

        var point = AbortCraft.Point(context, pad, Way(context, pad));
        var tail = context.Vessel.Thrust / context.Mass * context.Engine.Cycle.TailPush;

        return point.Speed + tail >= Course(context).Wanted(point.Range) || context.Drawn() < context.Phase.Get("kept", 1_500);

    }

    public static AbortCourse Course(GuideContext context) {

        var phase = context.Phase;

        return new AbortCourse(context.Body.GravitationalParameter, context.Body.Radius + phase.Get("height", 109_700), phase.Get("climb", 18), phase.Get("speed", 6_930), phase.Get("range", 5_200_000), phase.Get("metres", 4_000));

    }

    // The level way to fly: as it goes already, or turned just so far that it passes the runway close enough.
    public static double3 Way(GuideContext context, LandingSpot spot) {

        var way = double3.Normalize(GuideMath.Horizontal(context.Velocity, context.Up));
        var side = double3.Cross(way, context.Up);
        var place = double3.Normalize(context.Body.RotationAt(context.Time + Later) * spot.Center);
        var most = Math.Sin(context.Phase.Get("crossRange", 900_000) / context.Body.Radius);

        // How far aside the runway lies of a way turned to the right by an angle: off * cos + ahead * sin.
        var off = -double3.Dot(side, place);
        var ahead = double3.Dot(way, place);

        if (Math.Abs(off) <= most) {

            return way;

        }

        var size = Math.Sqrt(off * off + ahead * ahead);
        var middle = Math.Atan2(ahead, off);
        var spread = Math.Acos(Math.Clamp(Math.Sign(off) * most / size, -1, 1));
        var (one, other) = (Math.IEEERemainder(middle + spread, Math.Tau), Math.IEEERemainder(middle - spread, Math.Tau));
        var turn = Math.Abs(one) < Math.Abs(other) ? one : other;

        return way * Math.Cos(turn) + side * Math.Sin(turn);

    }

}
