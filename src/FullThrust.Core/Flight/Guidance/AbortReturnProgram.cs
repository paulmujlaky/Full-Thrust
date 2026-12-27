using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// Back to the runway beside the pad on what the tank still holds: on outwards until that only just suffices, round against its own speed, and back until it can glide the rest. After the Shuttle's own return to launch site, its figures in metres (PUB).
public sealed class AbortReturnProgram : GuideProgram {

    private const double Degree = Math.PI / 180;

    // Engines the figures are for; more of them push no harder than so many.
    private const double Counted = 2;

    // The part it is in: outwards, back, and nose down to let go of the tank.
    private const int Outward = 0;
    private const int Back = 1;
    private const int Down = 2;

    // Seconds between two looks ahead, and kilograms more than it means to keep that it turns round with (EST).
    private const double Look = 1;
    private const double Spare = 5_000;

    // Lever for letting go of the tank, and the least it is trimmed to on the way back (PUB).
    private const double Least = 0.64;

    public override bool Update(GuideContext context, ref GuideState state) {

        AbortCraft.Dump(context, state);

        if (context.Pad is not { } pad) {

            state.Throttle = 0;

            return false;

        }

        AbortCraft.Show(context, ref state);
        state.HasAttitude = true;
        state.Engines = context.Phase.Engines.Count > 0 ? context.Phase.Engines[0] : 0;

        if (state.Step > 0 || state.Part == Down) {

            state.Attitude = AbortCraft.Along(context, context.Phase.Get("partAngle", -2) * Degree);
            state.Throttle = state.Step > 0 ? 0 : Least * Full(context);

            return false;

        }

        var phase = context.Phase;
        var toward = AbortCraft.Toward(context, pad);
        var point = AbortCraft.Point(context, pad, toward);
        var course = Course(context);
        var full = Full(context);
        var turn = phase.Get("turnRate", 8) * Degree;

        state.Glide.Next -= context.DeltaTime;

        var look = state.Glide.Next <= 0;

        if (look) {

            state.Glide.Next = Look;

        }

        if (state.Part == Outward) {

            var ahead = AbortDrive.Of(context, full);
            var left = look ? course.Left(point, ahead, turn) - Kept(context) - Spare : double.PositiveInfinity;

            state.Throttle = Math.Min(full, context.Limited(phase.Get("maxG", 3)));

            // Every second outwards costs about what the engines burn in it.
            if (look) {

                state.EventTime = left > 0 && !Early(context) ? context.Time + left / ahead.Flow : 0;

            }

            if (left > 0 || Early(context)) {

                var pitch = Pitch(context, state) * Degree;
                var away = double3.Normalize(GuideMath.Horizontal(context.AirVelocity, context.Up));

                state.Attitude = AbortCraft.Hull(context, GuideMath.Attitude(away * Math.Cos(pitch) + context.Up * Math.Sin(pitch), context.Up * Math.Cos(pitch) - away * Math.Sin(pitch)));

                return false;

            }

            state.Part = Back;
            state.PartStart = context.Time;
            look = true;

        }

        var drive = AbortDrive.Of(context, full);

        // Too much left over is burnt off by pushing less for longer.
        if (look) {

            var most = course.Left(point, drive, turn) - Kept(context);
            var least = course.Left(point, AbortDrive.Of(context, full * Least), turn) - Kept(context);

            state.Bank = most <= 0 || double.IsNegativeInfinity(least) ? 1 : least >= 0 ? Least : double.Lerp(Least, 1, Math.Clamp(least / (least - most), 0, 1));

        }

        var aim = course.Aim(point, AbortDrive.Of(context, full * state.Bank), out var seconds);
        var side = double3.Cross(toward, context.Up);
        var aside = Math.Clamp(-2 * double3.Dot(context.AirVelocity, side) / Math.Max(seconds, 20) / drive.Push(point.Mass), -0.3, 0.3);

        state.Attitude = GuideMath.Attitude(toward * Math.Cos(aim) + context.Up * Math.Sin(aim) + side * aside, toward * Math.Sin(aim) - context.Up * Math.Cos(aim));
        state.Throttle = Math.Min(full * state.Bank, context.Limited(phase.Get("maxG", 3)));
        state.ToGo = Math.Max(course.Wanted(point.Range) - point.Speed, 0);
        state.EventTime = context.Time + seconds;

        if (seconds < phase.Get("downAt", 20)) {

            state.Part = Down;
            state.PartStart = context.Time;

        }

        return false;

    }

    // Off once it is fast enough for the way that is left, or has nothing more to burn.
    public override bool Ready(GuideContext context, in GuideState state) {

        if (context.Pad is not { } pad) {

            return false;

        }

        var toward = AbortCraft.Toward(context, pad);
        var point = AbortCraft.Point(context, pad, toward);
        var tail = context.Vessel.Thrust / context.Mass * context.Engine.Cycle.TailPush;

        return state.Part == Down && point.Speed + tail >= Course(context).Wanted(point.Range) || context.Drawn() < Kept(context) / 4;

    }

    public static AbortCourse Course(GuideContext context) {

        var phase = context.Phase;

        return new AbortCourse(context.Body.GravitationalParameter, context.Body.Radius + phase.Get("height", 75_000), phase.Get("climb", 150), phase.Get("speed", 1_878), phase.Get("range", 420_000), phase.Get("metres", 270));

    }

    // Whether it is still too heavy to hold its height on the way back.
    public static bool Early(GuideContext context) => context.Drawn() > context.Phase.Get("early", 400_000);

    // Kilograms it is to have left.
    public static double Kept(GuideContext context) => context.Phase.Get("kept", 11_000);

    // The lever that makes any number of engines push like those the figures are for.
    public static double Full(GuideContext context) => Math.Min(1, Counted / Math.Max(Running(context), 1));

    public static int Running(GuideContext context) {

        var running = 0;

        foreach (var e in context.StageDefinition.Engines) {

            running += context.Vessel.EngineOn[e] && !context.Vessel.Engines[e].Failed ? 1 : 0;

        }

        return running;

    }

    // Degrees over the horizon on the way out, by when the engine was lost.
    private static double Pitch(GuideContext context, in GuideState state) {

        var phase = context.Phase;
        var after = (state.LostAt > 0 ? state.LostAt : context.Vessel.Guide.PhaseStart) - context.Vessel.LiftoffTime;
        var place = Math.Max(after, 0) / 30;
        var row = (int)place;

        return double.Lerp(phase.Get("outward", row, 50), phase.Get("outward", row + 1, 50), place - row);

    }

}
