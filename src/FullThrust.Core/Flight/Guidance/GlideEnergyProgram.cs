using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// From twice the speed of sound to in line with the runway: on to the heading cone and round it, with its height held by pitch and its speed by the speedbrake. After the Shuttle's own terminal guidance, its constants in metres (PUB).
public sealed class GlideEnergyProgram : GuideProgram {

    private const double Degree = Math.PI / 180;
    private const double Gravity = 9.80665;

    // Metres of height, speed counted in, over which it weaves and to which that brings it, radians of cone and metres to go under which it no longer does.
    private const double TooHigh = 3_500;
    private const double HighEnough = 1_200;
    private const double WeaveTurn = 200 * Degree;
    private const double WeaveRange = 48_000;

    // Radians left to turn that are no turn to speak of.
    private const double Nearly = 0.45;

    // Metres over which it goes round once more, of what that costs the share it must have, and of height it needs.
    private const double Again = 7_000;
    private const double Enough = 0.6;
    private const double AgainHeight = 6_000;

    // The same under which it takes a shorter way, once its speedbrake is all but shut, and that this may leave it over.
    private const double Shut = 0.45;
    private const double TooLow = -1_500;
    private const double Shrink = -500;
    private const double Brakes = 4_000;

    // Metres over the runway at which it hands over at best and at the latest, and what may still be off then.
    private const double Best = GlideProfile.Handover;
    private const double Latest = 1_525;
    private const double Off = 305;
    private const double OffSlope = 4 * Degree;

    // Gravities it may pull or push from what holds its way straight, and altogether.
    private const double Nudge = 0.5;
    private const double MostLoad = 2.1;

    // Pascals of oncoming air it is held between, below the speed of sound and above.
    private const double LeastPressure = 8_000;
    private const double MostPressure = 16_300;
    private const double MostFast = 14_400;

    public override bool Update(GuideContext context, ref GuideState state) {

        ref var glide = ref state.Glide;

        var sight = new GlideSight(context);
        var plan = new GlidePlan(context);

        state.EventTime = 0;

        if (sight.Strip is null) {

            GlideHelm.Report(context, ref glide, sight);
            GlideHelm.Fly(context, ref state, sight, GlideEntryProgram.Schedule(sight.Speed), 0);

            return false;

        }

        if (glide.Leg is < GlideLeg.Weave or > GlideLeg.Prefinal) {

            glide.Enter(GlideLeg.Acquire, context.Time);
            glide.SpeedSum = 0;

        }

        if (glide.Leg == GlideLeg.Prefinal) {

            glide.Range = Math.Max(-sight.Along, 0);
            glide.Off = -sight.Heading;
            glide.Turn = 0;

        } else {

            plan.Lay(context, ref glide, sight);

        }

        GlideHelm.Report(context, ref glide, sight);

        var left = glide.Range + plan.Handover;
        var (height, rise) = GlideProfile.At(left, plan.Slope.Angle);
        var pressure = GlideProfile.Pressure(left, plan.Pressure);

        glide.HeightWanted = height;
        glide.SpeedWanted = Math.Sqrt(2 * pressure / EngineDefinition.SeaLevelDensity);
        glide.DragWanted = 0;
        glide.Surplus = sight.Height + sight.Speed * sight.Speed / (2 * Gravity) - Energy(context, plan, left);

        Route(context, ref glide, sight, plan);

        var bank = Bank(context, ref glide, sight);

        glide.BrakeWanted = Brake(context, ref glide, sight, plan);
        GlideHelm.Set(context, state, "speedbrake", glide.BrakeWanted);

        var alpha = Climb(glide, sight, height, rise, bank);

        GlideHelm.Fly(context, ref state, sight, alpha, bank);

        var sloped = Math.Abs(Math.Asin(-sight.Rise) - plan.Slope.Angle) < OffSlope && Math.Abs(sight.Height - height) < Off;

        return sight.Height < Latest || glide.Leg == GlideLeg.Prefinal && sight.Height < Best && sloped;

    }

    // Which part of the way it is on, and whether that way should be longer or shorter.
    private static void Route(GuideContext context, ref GlideState glide, in GlideSight sight, in GlidePlan plan) {

        var cone = new GlideCone(glide.ConeEnd, glide.Hand, glide.ConeRadius);

        if (glide.Leg != GlideLeg.Weave && glide.Surplus > Again && sight.Height > AgainHeight && glide.Turn < Math.Tau && (glide.Range < WeaveRange || glide.Turn > WeaveTurn) && glide.Surplus > -Enough * Worth(context, glide, plan, cone.Arc(glide.Turn) - cone.Arc(glide.Turn + Math.Tau))) {

            glide.Turn += Math.Tau;
            glide.Enter(GlideLeg.Acquire, context.Time);

            return;

        }

        if (glide.Leg is GlideLeg.Weave or GlideLeg.Acquire) {

            // All but in line already, it only has to roll out on the line of the strip.
            if (Math.Abs(glide.Turn) < Nearly && sight.Along < cone.End && Final(sight, 1) * sight.Side >= 0) {

                glide.Enter(GlideLeg.Prefinal, context.Time);

                return;

            }

            if (cone.Off(sight.Along, sight.Side) < 1.1 * cone.RadiusAt(glide.Turn)) {

                glide.Enter(GlideLeg.Align, context.Time);

                return;

            }

            var weaving = glide.Leg == GlideLeg.Weave;

            weaving = glide.Turn < WeaveTurn && glide.Range > WeaveRange && glide.Surplus > (weaving ? HighEnough : TooHigh) && Math.Abs(glide.Off) < 1.2;
            glide.Enter(weaving ? GlideLeg.Weave : GlideLeg.Acquire, context.Time);

            if (glide.Surplus < TooLow && glide.Brake < Shut && context.Time - glide.LegStart > 5) {

                Shorten(context, ref glide, sight, plan);

            }

        }

        if (glide.Leg == GlideLeg.Align) {

            // Thrown far out of it, it heads for it anew.
            if (cone.Off(sight.Along, sight.Side) > 1.6 * cone.RadiusAt(glide.Turn)) {

                glide.Turn = double.NaN;
                glide.Enter(GlideLeg.Acquire, context.Time);

            } else if (glide.Surplus < TooLow && glide.Turn > Math.Tau) {

                glide.Turn -= Math.Tau;

            } else if (glide.Surplus < Shrink) {

                glide.ConeRadius = Math.Max(glide.ConeRadius - 40 * context.DeltaTime, GlideCone.Least);

            }

        }

    }

    // Metres of height that so many metres less to fly are worth.
    private static double Worth(GuideContext context, in GlideState glide, in GlidePlan plan, double saved) {

        var left = glide.Range + plan.Handover;

        return Energy(context, plan, left) - Energy(context, plan, left - saved);

    }

    // Metres of height, speed counted in, that it should have with so many metres left.
    private static double Energy(GuideContext context, in GlidePlan plan, double left) {

        var height = GlideProfile.At(left, plan.Slope.Angle).Height;

        return height + GlideProfile.Pressure(left, plan.Pressure) / (Density(context, height) * Gravity);

    }

    private static double Density(GuideContext context, double height) => context.Body.SampleAtmosphere(height + context.Pad!.Center.Length() - context.Body.Radius).Density;

    // A turn less, straight in rather than over the field, or a cone that ends nearer the runway.
    private static void Shorten(GuideContext context, ref GlideState glide, in GlideSight sight, in GlidePlan plan) {

        if (glide.Turn > Math.Tau) {

            glide.Turn -= Math.Tau;

        } else if (new GlideCone(glide.ConeEnd, -glide.Hand, glide.ConeRadius) is var other && other.Tangent(sight.Along, sight.Side, double.NaN, out var turn, out var distance) && turn < glide.Turn - 0.3 && Worth(context, glide, plan, glide.Range - distance - other.Arc(turn) + other.End) < Brakes - 2 * glide.Surplus) {

            glide.Hand = -glide.Hand;
            glide.Turn = turn;

        } else if (glide.ConeEnd < plan.ConeEnd(true) - 1) {

            glide.ConeEnd = plan.ConeEnd(true);

        }

        // Whatever that brings shows before anything else is tried.
        glide.LegStart = context.Time;

    }

    private static double Bank(GuideContext context, ref GlideState glide, in GlideSight sight) {

        var most = double.Lerp(50, 30, Math.Clamp((sight.Mach - 0.85) / 0.1, 0, 1)) * Degree;
        var final = Final(sight, 45 * Degree);

        switch (glide.Leg) {

            case GlideLeg.Weave:
                return -glide.Hand * most;

            case GlideLeg.Acquire:
                return Math.Clamp(2.5 * glide.Off, -most, most);

            case GlideLeg.Align:
                var cone = new GlideCone(glide.ConeEnd, glide.Hand, glide.ConeRadius);
                var off = Math.Max(cone.Off(sight.Along, sight.Side), 500);
                var turn = cone.TurnAt(sight.Along, sight.Side, glide.Turn);
                var (x, z) = ((sight.Along - cone.End) / off, (sight.Side - cone.Hand * cone.Inner) / off);
                var outward = sight.Ahead * x + sight.Drift * z;
                var round = Math.Sqrt(Math.Max(sight.Ground * sight.Ground - outward * outward, 0));
                var closing = (cone.RadiusAt(turn + 0.01) - cone.RadiusAt(turn - 0.01)) / 0.02;
                var bank = Math.Atan(round * round / (off * sight.Weight)) + (0.03 * (off - cone.RadiusAt(turn)) + 0.7 * (outward + closing * round / off)) * Degree;

                bank = Math.Clamp(bank, 0, 60 * Degree);

                // It rolls out as soon as the way on to the strip's own line asks for less.
                if (turn < 0.6 && final * glide.Hand < bank) {

                    glide.Enter(GlideLeg.Prefinal, context.Time);

                    return final;

                }

                return bank * glide.Hand;

            default:
                return final;

        }

    }

    // On to the line of the strip.
    public static double Final(in GlideSight sight, double most) => Math.Clamp(-(0.164 * sight.Side + 1.97 * sight.Drift) * Degree, -most, most);

    // The angle that brings it to its height, without going too slow or too fast for that.
    private static double Climb(in GlideState glide, in GlideSight sight, double height, double rise, double bank) {

        var firm = Math.Clamp(2 - 2.3e-4 * sight.Height, 0.3, 1);
        var sink = -sight.Ground * rise * Math.Cos(Math.Min(Math.Abs(glide.Off), 1.5));
        var pull = 0.0328 * firm * (sink - sight.Climb + 0.1 * firm * (height - sight.Height));

        // How fast the oncoming air is gaining, as it slows and sinks.
        var change = sight.Pressure * (2 * (-sight.Drag - Gravity * sight.Rise) / sight.Speed - sight.Climb / 7000);
        var most = sight.Mach > 1.2 ? MostFast : double.Lerp(MostPressure, MostFast, Math.Clamp((sight.Mach - 1) / 0.2, 0, 1));

        pull = Math.Clamp(pull, -Nudge, Nudge);
        pull = Math.Min(pull, 4e-4 * (sight.Pressure - LeastPressure) + 1.6e-3 * change);
        pull = Math.Max(pull, -4e-4 * (most - sight.Pressure) + 1.6e-3 * change);
        pull = Math.Clamp(pull, -0.75, 1);

        var (least, limit) = GlideHelm.Limits(sight.Mach);

        return sight.AlphaFor(Math.Min((sight.Weight + pull * Gravity) / Math.Cos(bank), MostLoad * Gravity), Math.Max(least, 0), limit);

    }

    private static double Brake(GuideContext context, ref GlideState glide, in GlideSight sight, in GlidePlan plan) {

        if (glide.Leg == GlideLeg.Weave && sight.Mach < 1) {

            return 1;

        }

        var energy = Math.Clamp(0.65 + glide.Surplus / 8000, 0.35, 0.85);

        if (sight.Mach > 0.95) {

            return energy;

        }

        var error = sight.Equivalent - glide.SpeedWanted;
        var low = 1 - Math.Clamp((sight.Height - 3050) / 1520, 0, 1);

        energy = Math.Clamp(0.5 + glide.Surplus / 2000, 0, 1);

        return double.Lerp(energy, Math.Clamp(0.5 + 0.06 * error, 0, 1), low);

    }

}
