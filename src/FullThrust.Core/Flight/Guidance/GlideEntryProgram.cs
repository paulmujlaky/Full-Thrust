using Brutal.Numerics;
using FullThrust.Core.Simulation;

namespace FullThrust.Core.Flight.Guidance;

// Belly first out of orbit and down to where the runway is in reach: the bank keeps the drag on a profile whose length fits the way left. After the Shuttle's own entry guidance, its constants in metres (PUB).
public sealed class GlideEntryProgram : GuideProgram {

    private const double Degree = Math.PI / 180;

    // Angle to the air by speed through it, as the last flights flew it (PUB).
    private static readonly double[] Speeds = [305, 457, 610, 762, 914, 1219, 1524, 1829, 2134, 2438, 2743, 3048, 3353, 3658];
    private static readonly double[] Angles = [8, 9, 13, 14, 16, 19, 23, 27, 30, 34, 36, 38, 39, 40];

    // Load at which it begins to steer by drag.
    private const double Felt = 1.73;
    private const double Skipping = 0.2;

    // The profile: speeds its parts meet at and that its balance is reckoned by, its most drag, the speed the last part takes over at, and the metres flown from there.
    private const double Middle = 5791;
    private const double Upper = 6401;
    private const double Balance = 7093.3;
    private const double MostDrag = 10.06;
    private const double Last = 3200;
    private const double LastRange = 723_000;

    // Drag, energy and metres to go at which the last part ends.
    private const double EndDrag = 6.34;
    private const double EndEnergy = 185_800;
    private const double EndRange = 54_500;
    public const double EndSpeed = 762;

    private const double Gravity = 9.80665;

    // Heading errors in degrees at which it banks to the other side: the first time, later, and at the least.
    private const double FirstBand = 10.5;
    private const double Band = 17.5;
    private const double LeastBand = 10;

    // Seconds between two looks at the profile, and gravities it is held under by easing the angle.
    private const double Look = 1;
    private const double MostLoad = 2.2;

    public override bool Update(GuideContext context, ref GuideState state) {

        ref var glide = ref state.Glide;

        var sight = new GlideSight(context);
        var plan = new GlidePlan(context);

        if (context.First || glide.Leg is < GlideLeg.Fall or > GlideLeg.Transition) {

            glide = new GlideState { Profile = 6, Turn = double.NaN };
            glide.Enter(GlideLeg.Fall, context.Time);

        }

        AbortCraft.Dump(context, state);
        plan.Lay(context, ref glide, sight);
        GlideHelm.Report(context, ref glide, sight);

        var alpha = Schedule(sight.Speed);

        state.Throttle = 0;
        state.Engines = 0;

        if (glide.Leg == GlideLeg.Fall) {

            Fall(context, ref state, sight, alpha);

            return false;

        }

        glide.Next -= context.DeltaTime;

        var look = glide.Next <= 0;

        if (look) {

            glide.Next = Look;

            // Far out the cone may still be laid round the other way.
            glide.Coned &= !GlidePlan.Roundabout(glide);

        }

        var (drag, rate, share) = Profile(ref glide, sight, context.Time, look);
        var scale = Scale(sight.Speed);
        var sink = glide.Leg switch {

            GlideLeg.Transition => -scale * sight.Speed * (2 * sight.Drag - share * sight.Speed * sight.Speed) / (2 * Gravity * scale + sight.Speed * sight.Speed),
            GlideLeg.Drag => -2 * scale * sight.Drag / sight.Speed,
            _ => -scale * (rate * -sight.Drag / drag + 2 * sight.Drag / sight.Speed),

        };

        var firm = Math.Clamp(0.394 * Math.Pow(Math.Max(sight.Drag, 0.1), -0.1), 0.082, 1.15);
        var damp = Math.Clamp(0.0252 * Math.Pow(Math.Max(drag, 0.1), -0.58), 0.0082, 0.046);
        var lift = sight.Weight / drag + (2 * sink + share * scale) / sight.Speed + firm * (sight.Drag - drag) + damp * (sink - sight.Climb);

        // Usually no more than 70 deg (PUB), but over on its side where it floats too high.
        var most = sight.Speed > 2440 ? 70 + 20 * GuideMath.Smooth(drag / Math.Max(sight.Drag, 0.1), 1.3, 1.8) : Math.Clamp(-370 + 0.525 * sight.Speed, 30, 70);
        var ratio = sight.Raise / Math.Max(sight.Drag, 0.01);
        var bank = Math.Acos(Math.Clamp(lift / Math.Max(ratio, 0.1), Math.Cos(most * Degree), 1));

        glide.DragWanted = drag;
        glide.HeightWanted = glide.Height + Math.Clamp(scale * Math.Log(Math.Max(sight.Drag, 0.01) / drag), -10_000, 10_000);
        glide.Surplus = glide.Height - glide.HeightWanted;
        glide.SpeedWanted = 0;

        Choose(ref glide, sight, look);

        // A little more or less angle takes up what the bank is too slow for.
        if (sight.Speed < 7010) {

            var steep = (sight.Air(alpha + Degree).Drag - sight.Air(alpha - Degree).Drag) / 2;

            alpha += steep > 0 ? Math.Clamp((drag - sight.Drag) / steep, -2, 2) * Degree : 0;

        }

        alpha = Ease(sight, alpha);
        glide.BrakeWanted = Brake(sight.Speed, sight.Mach);
        GlideHelm.Set(context, state, "speedbrake", glide.BrakeWanted);
        GlideHelm.Fly(context, ref state, sight, alpha, bank * glide.BankSide);

        return sight.Speed < EndSpeed || sight.Speed < 1200 && glide.Range < EndRange;

    }

    // Down to the air with its belly ahead and its wings level.
    private static void Fall(GuideContext context, ref GuideState state, in GlideSight sight, double alpha) {

        ref var glide = ref state.Glide;

        glide.Next -= context.DeltaTime;

        if (glide.Next <= 0) {

            var seconds = AirMeeting.Seconds(context.Body.GravitationalParameter, context.Body.Radius + AirMeeting.Interface, new StateVector(context.Position, context.Velocity));

            state.EventTime = double.IsFinite(seconds) && seconds > 0 ? context.Time + seconds : 0;
            glide.Next = Look;

        }

        state.Loose = state.EventTime > 0 && context.Time < state.EventTime - context.Phase.Get("lead", 300);
        state.Until = state.EventTime - context.Phase.Get("lead", 300);

        if (state.Loose) {

            state.Attitude = context.Vessel.Rotation;
            state.HasAttitude = true;
            state.Spin = double3.Zero;
            glide.Held = false;

            return;

        }

        glide.BrakeWanted = 0;
        GlideHelm.Set(context, state, "speedbrake", 0);
        GlideHelm.Fly(context, ref state, sight, alpha, 0);

        var load = Math.Sqrt(sight.Raise * sight.Raise + sight.Drag * sight.Drag);

        // Sooner where the lift is about to carry it out of the air again.
        if (load > Felt || load > Skipping && sight.Climb > -30) {

            state.EventTime = 0;
            glide.Next = 0;
            glide.Enter(GlideLeg.Heat, context.Time);

        }

    }

    // The drag to have now, how it changes with speed, and in the last part with energy.
    private static (double Drag, double Rate, double Share) Profile(ref GlideState glide, in GlideSight sight, double time, bool look) {

        var speed = sight.Speed;
        var left = Math.Max(glide.Range, 1);

        if (glide.Leg == GlideLeg.Transition || speed < Last + 200) {

            look |= glide.Leg != GlideLeg.Transition;
            glide.Enter(GlideLeg.Transition, time);

            // From here the drag runs straight down with energy to where the last leg begins.
            var energy = Gravity * Math.Max(glide.Height, 0) + speed * speed / 2;
            var over = Math.Max(energy - EndEnergy, 1000);

            if (look) {

                var wanted = Math.Max(left - EndRange, 1000);
                var (least, most) = (1.0, 25.0);

                for (var i = 0; i < 24; i++) {

                    var middle = (least + most) / 2;
                    var past = middle - EndDrag;

                    if (over * (Math.Abs(past) > 1e-4 ? Math.Log(middle / EndDrag) / past : 1 / EndDrag) > wanted) {

                        least = middle;

                    } else {

                        most = middle;

                    }

                }

                glide.Profile = (least + most) / 2;

            }

            return (glide.Profile, 0, (glide.Profile - EndDrag) / over);

        }

        var level = (speed * speed - Last * Last) / (2 * Math.Max(left - LastRange, 1000));

        if (glide.Leg != GlideLeg.Drag) {

            if (look) {

                var (least, most) = (0.5, 15.0);

                for (var i = 0; i < 20; i++) {

                    var middle = (least + most) / 2;

                    if (Reach(speed, middle) > left - LastRange) {

                        least = middle;

                    } else {

                        most = middle;

                    }

                }

                glide.Profile = (least + most) / 2;

            }

            glide.Enter(speed > Middle ? GlideLeg.Heat : GlideLeg.Balance, time);

            if (speed > 5330 || At(speed, glide.Profile) < level) {

                return (Math.Min(At(speed, glide.Profile), MostDrag), (At(speed + 1, glide.Profile) - At(speed - 1, glide.Profile)) / 2, 0);

            }

        }

        glide.Enter(GlideLeg.Drag, time);

        return (Math.Clamp(level, 4.5, 1.3 * MostDrag), 0, 0);

    }

    // Drag at a speed, by the one number that sets the whole profile.
    private static double At(double speed, double profile) {

        static double Curve(double speed, double from, double vertex, double steep) {

            var bend = -steep / (2 * (vertex - from) * from);

            return 1 + bend * ((speed - vertex) * (speed - vertex) - (from - vertex) * (from - vertex));

        }

        if (speed < Middle) {

            return profile * (1 - speed * speed / (Balance * Balance)) / (1 - Middle * Middle / (Balance * Balance));

        }

        const double Vertex = 7060.3;
        const double Steep = -4.5128;

        return speed < Upper ? profile * Curve(speed, Middle, Vertex, Steep) : Math.Max(profile * Curve(Upper, Middle, Vertex, Steep) * Curve(speed, Upper, 8289.8, -4.1768), 0.05);

    }

    // Metres flown down the profile to where the last part takes over.
    private static double Reach(double speed, double profile) {

        const int Steps = 60;

        var step = (speed - Last) / Steps;
        var total = 0.0;

        for (var i = 0; i < Steps; i++) {

            var middle = Last + step * (i + 0.5);

            total += middle * step / Math.Min(At(middle, profile), MostDrag);

        }

        return total;

    }

    // Metres over which the air thins as the craft sees it on its way down.
    private static double Scale(double speed) => Math.Max(speed < 3752 ? 5509 + 0.725 * speed : speed < 5997 ? 8230 : 13_894 - 0.9445 * speed, 6248);

    public static double Schedule(double speed) {

        if (speed <= Speeds[0]) {

            return Angles[0] * Degree;

        }

        var i = 0;

        while (i < Speeds.Length - 1 && speed > Speeds[i + 1]) {

            i++;

        }

        return (i == Speeds.Length - 1 ? Angles[^1] : double.Lerp(Angles[i], Angles[i + 1], (speed - Speeds[i]) / (Speeds[i + 1] - Speeds[i]))) * Degree;

    }

    // Open through the middle of the entry so that the elevons stay in the flow (PUB).
    private static double Brake(double speed, double mach) => mach < 3.2 ? 0.65 : 0.81 * Math.Clamp((3050 - speed) / 300, 0, 1);

    // Less angle where the air would pull harder than the craft should bear.
    private static double Ease(in GlideSight sight, double alpha) {

        var (raise, drag) = sight.Air(alpha);
        var load = Math.Sqrt(raise * raise + drag * drag) / Gravity;

        return load > MostLoad ? Math.Max(alpha * MostLoad / load, 10 * Degree) : alpha;

    }

    // Banks towards the runway, and over to the other side once it lies too far off there.
    private static void Choose(ref GlideState glide, in GlideSight sight, bool look) {

        if (glide.BankSide == 0) {

            glide.BankSide = glide.Off >= 0 ? 1 : -1;
            glide.OffBefore = glide.Off;

            return;

        }

        if (!look) {

            return;

        }

        var band = Math.Max(Math.Min(glide.Reversals == 0 ? FirstBand : Band, -7.5 + 0.0205 * sight.Speed), LeastBand) * Degree;

        if (glide.Off * glide.BankSide < -band && Math.Abs(glide.Off) >= Math.Abs(glide.OffBefore)) {

            glide.BankSide = -glide.BankSide;
            glide.Reversals++;

        }

        glide.OffBefore = glide.Off;

    }

}
