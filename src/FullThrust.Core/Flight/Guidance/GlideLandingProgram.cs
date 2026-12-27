using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// Down the steep slope, out of it, on to the runway and to a stop.
public sealed class GlideLandingProgram : GuideProgram {

    private const double Degree = Math.PI / 180;
    private const double Gravity = 9.80665;

    // Metres over the runway at which the speedbrake is set for the landing, set once more, the gear goes out, and the last flare may begin (PUB).
    private const double Retract = 914;
    private const double Again = 152;
    private const double Gear = 91;
    private const double Last = 24;

    // Metres a second it touches down at, and per metre of height that it may sink faster.
    private const double Settle = 0.65;
    private const double Ease = 0.15;

    // Metres a second as shown at which it glides furthest, metres over the ground at which it is let down from that, and those under the slope at which it cannot get back to it.
    private const double Furthest = 125;
    private const double Low = 120;
    private const double Short = 15;

    // Degrees to the air it is not taken past so close to the ground, or its tail would scrape.
    private const double MostAlpha = 14;

    // Metres over which it takes the crab off for the wind before it touches down, and degrees of that at most.
    private const double Straighten = 12;
    private const double MostSlip = 6;

    // Metres nearer the strip it aims against the wind (PUB), and metres a second of that up at the slope for all of it.
    private const double MostCloser = 305;
    private const double StrongWind = 13;

    // Metres it may be off the strip's line for the slope to mean anything.
    private const double Astray = 1_500;

    // Metres a second at which the nose comes down, and those over the ground at which the brakes come on, ease and let go of the chute (PUB).
    private const double NoseDown = 95;
    private const double NoseRate = 1.75;
    private const double Braking = 72;
    private const double Easing = 20;
    private const double ChuteOut = 100.3;
    private const double ChuteGone = 31;
    private const double ChutePitch = 6;
    private const double Remaining = 1_524;

    public override bool Update(GuideContext context, ref GuideState state) {

        ref var glide = ref state.Glide;

        var sight = new GlideSight(context);

        state.EventTime = 0;
        state.Throttle = 0;
        state.Engines = 0;

        if (glide.Leg < GlideLeg.Capture) {

            var wind = doubleQuat.Conjugate(context.PadToWorld) * context.Vessel.Environment.Wind;

            glide.Enter(GlideLeg.Capture, context.Time);
            glide.Closer = MostCloser * Math.Clamp(-wind.X / StrongWind, 0, 1);
            glide.HeightSum = 0;
            glide.SpeedSum = 0;
            glide.BrakeLooks = 0;

        }

        var plan = new GlidePlan(context, glide.Closer);

        GlideHelm.Report(context, ref glide, sight);
        glide.Range = Math.Max(-sight.Along, 0);
        glide.Off = -sight.Heading;
        glide.DragWanted = 0;

        if (glide.Down || glide.Leg == GlideLeg.Roll) {

            Roll(context, ref state, sight);

            return false;

        }

        if (sight.Strip is null || Math.Abs(sight.Side) > Astray || sight.Along > sight.Strip.Length || sight.Height < Again && sight.Along < -4 * Astray) {

            Ditch(context, ref state, sight);

            return false;

        }

        var (height, rise, _) = plan.Slope.At(sight.Along);
        var ahead = Math.Max(sight.Ahead, 1);
        var bend = plan.Slope.At(sight.Along + 0.4 * ahead).Bend;
        var error = height - sight.Height;
        var sink = rise * ahead;
        var flaring = sight.Along + 0.4 * ahead > plan.Slope.Pull;

        glide.HeightWanted = height;
        glide.SpeedWanted = flaring ? plan.Touch : plan.Speed;
        glide.Surplus = -error + (sight.Speed * sight.Speed - plan.Speed * plan.Speed * Square(sight.Speed / Math.Max(sight.Equivalent, 1))) / (2 * Gravity);

        if (glide.Leg != GlideLeg.Float) {

            glide.Enter(flaring ? GlideLeg.Flare : glide.Leg == GlideLeg.Slope || Math.Abs(error) < 15 && Math.Abs(sink - sight.Climb) < 3 ? GlideLeg.Slope : GlideLeg.Capture, context.Time);

            if (sight.Height < Last && Sink(sight.Height) > Math.Min(sink, sight.Climb)) {

                glide.Enter(GlideLeg.Float, context.Time);

            }

        }

        double pull;

        if (glide.Leg == GlideLeg.Float) {

            pull = 1.1 * (Sink(sight.Height) - sight.Climb) - Ease * sight.Climb;

        } else {

            var (stiff, damp) = flaring ? (0.16, 0.75) : (0.08, 0.42);

            if (state.Engaged && Math.Abs(error) < 60) {

                glide.HeightSum = Math.Clamp(glide.HeightSum + error * context.DeltaTime * 0.01, -1, 1);

            }

            pull = Math.Clamp(stiff * Math.Clamp(error, -40, 40) + damp * (sink - sight.Climb) + glide.HeightSum, -0.75 * Gravity, Gravity) + bend * ahead * ahead;

            // Too low and slow for the slope, it stretches its glide and is let down where that ends.
            if (error > Short) {

                pull = sight.Height > Low ? Math.Min(pull, Stretch(sight)) : Down(sight, sight.Height);

            }

        }

        Brakes(context, ref state, sight, plan);

        if (sight.Height < Gear) {

            GlideHelm.Set(context, state, "gear", 1);

        }

        var (bank, slip) = Line(context, sight);
        var most = Math.Min(GlideHelm.Limits(sight.Mach).Most, MostAlpha * Degree);
        var alpha = sight.AlphaFor(Math.Clamp((sight.Weight + pull * Math.Sqrt(1 - sight.Rise * sight.Rise)) / Math.Cos(bank), 0, 2 * Gravity), 0, most);

        GlideHelm.Fly(context, ref state, sight, alpha, bank, slip);

        return false;

    }

    private static double Square(double value) => value * value;

    // Metres a second it climbs by in the last flare: less and less down.
    private static double Sink(double height) => -(Settle + Ease * Math.Max(height, 0));

    // Along the middle of the strip, and at the end with its nose along it too.
    private static (double Bank, double Slip) Line(GuideContext context, in GlideSight sight) {

        var wind = doubleQuat.Conjugate(context.PadToWorld) * context.Vessel.Environment.Wind;
        var most = Math.Clamp(sight.Height / 15, 5, 45) * Degree;
        var share = 1 - Math.Clamp(sight.Height / Straighten, 0, 1);
        var slip = Math.Clamp(-Math.Atan2(sight.Drift - wind.Z, Math.Max(sight.Ahead - wind.X, 1)), -MostSlip * Degree, MostSlip * Degree) * Math.Min(share * 1.5, 1);

        // Its side to the wind, it is pushed off the line unless a wing goes down.
        var shove = sight.Wing.Side * slip * sight.Pressure * sight.Wing.Area / sight.Mass;

        return (Math.Clamp(-0.23 * (sight.Side + 8 * sight.Drift) * Degree, -most, most) - Math.Atan(shove / Gravity), slip);

    }

    // Holds its speed down the slope, then is set once for the speed to touch down at.
    private static void Brakes(GuideContext context, ref GuideState state, in GlideSight sight, in GlidePlan plan) {

        ref var glide = ref state.Glide;

        if (sight.Height > Retract) {

            var error = sight.Equivalent - plan.Speed;

            if (state.Engaged && Math.Abs(error) < 12) {

                glide.SpeedSum = Math.Clamp(glide.SpeedSum + error * context.DeltaTime * 0.006, -0.5, 0.5);

            }

            glide.BrakeWanted = Math.Clamp(0.5 + 0.067 * error + glide.SpeedSum, 0, 1);
            glide.BrakeLooks = 0;

        } else if (glide.BrakeLooks == 0 || glide.BrakeLooks == 1 && sight.Height < Again) {

            glide.BrakeLooks++;
            glide.BrakeSet = context.Phase.Get("shut", 0) > 0 ? 0 : Setting(sight, plan, context, glide.BrakeLooks == 1 ? 0.15 : 0, glide.BrakeLooks == 1 ? 0.8 : 0.5);
            glide.BrakeWanted = glide.BrakeSet;

        }

        GlideHelm.Set(context, state, "speedbrake", glide.BrakeWanted);

    }

    // How far open it has to stay for the way down to end at the speed to touch down at.
    private static double Setting(in GlideSight sight, in GlidePlan plan, GuideContext context, double least, double most) {

        for (var i = 0; i < 7; i++) {

            var middle = (least + most) / 2;

            if (Rehearse(sight, plan, context, middle) > plan.Touch) {

                least = middle;

            } else {

                most = middle;

            }

        }

        return (least + most) / 2;

    }

    // Speed it would touch down at, as its instruments show it.
    private static double Rehearse(in GlideSight sight, in GlidePlan plan, GuideContext context, double brake) {

        const double Step = 0.25;

        var wing = sight.Wing;
        var gear = GlideHelm.Out(sight.Vessel, "gear");
        var open = GlideHelm.Out(sight.Vessel, "speedbrake");
        var wind = sight.Ground - Math.Sqrt(Math.Max(sight.Speed * sight.Speed - sight.Climb * sight.Climb, 1));
        var floor = sight.Strip!.Center.Length() - context.Body.Radius;
        var (x, h, speed, climb) = (sight.Along, sight.Height, sight.Speed, sight.Climb);
        var shown = 0.0;

        for (var i = 0; i < 300 && h > 0.2; i++) {

            var air = context.Body.SampleAtmosphere(h + floor);
            var push = 0.5 * air.Density * speed * speed * wing.Area / sight.Mass;
            var ground = Math.Sqrt(Math.Max(speed * speed - climb * climb, 1)) + wind;
            var (_, rise, bend) = plan.Slope.At(x);
            var wanted = rise * ground;
            var pull = bend * ground * ground;

            if (h < Last && Sink(h) > wanted) {

                wanted = Sink(h);
                pull = -Ease * wanted;

            }

            // The angle is found from the slope of the tables, which is all but straight down here.
            var cushion = 1 + Wings.Cushion * Math.Exp(-(h + 5.5) / (Wings.CushionHeight * wing.Span));
            var need = (Gravity + pull) / (push * cushion);
            var mach = speed / air.SpeedOfSound;
            var (low, _) = Wings.Coefficients(wing, 4 * Degree, mach);
            var (high, _) = Wings.Coefficients(wing, 10 * Degree, mach);
            var alpha = (4 + 6 * (need - low) / (high - low)) * Degree;
            var (_, drag) = Wings.Coefficients(wing, Math.Clamp(alpha, 0, 15 * Degree), mach);

            open = Vessel.Approach(open, brake, Step / 9);
            gear = h < Gear ? Math.Min(gear + Step / 6, 1) : gear;
            drag += Wings.Swung(wing, "speedbrake", open) + Wings.Swung(wing, "gear", gear);

            speed += (-drag * push - Gravity * climb / speed) * Step;
            climb = wanted;
            h += climb * Step;
            x += ground * Step;
            shown = speed * Math.Sqrt(air.Density / EngineDefinition.SeaLevelDensity);

        }

        return shown;

    }

    // Metres a second squared up or down that keep the speed at which it glides furthest.
    private static double Stretch(in GlideSight sight) => Math.Clamp(0.56 * (sight.Equivalent - Furthest), -0.4 * Gravity, 0.6 * Gravity);

    // The same that let it down gently on ground so far below.
    private static double Down(in GlideSight sight, double height) => Math.Clamp(0.7 * (-(Settle + 0.16 * height) - sight.Climb), -0.4 * Gravity, 0.6 * Gravity);

    // Nowhere near the runway: glides as far as it can, and down gently wherever that is.
    private static void Ditch(GuideContext context, ref GuideState state, in GlideSight sight) {

        ref var glide = ref state.Glide;

        var height = Math.Max(context.Vessel.Environment.GroundAltitude - (context.Offset.Y - sight.Height), 0);

        var pull = height < Low ? Down(sight, height) : Stretch(sight);
        var bank = sight.Strip is null || height < 300 ? 0 : Math.Clamp(1.5 * GlidePlan.Bearing(context, sight, sight.Strip.Center), -30 * Degree, 30 * Degree);

        glide.HeightWanted = glide.Height;
        glide.SpeedWanted = 0;
        glide.BrakeWanted = 0;
        GlideHelm.Set(context, state, "speedbrake", 0);

        if (height < Gear) {

            GlideHelm.Set(context, state, "gear", 1);

        }

        var alpha = sight.AlphaFor(Math.Max(sight.Weight + pull, 0) / Math.Cos(bank), 0, Math.Min(GlideHelm.Limits(sight.Mach).Most, MostAlpha * Degree));

        GlideHelm.Fly(context, ref state, sight, alpha, bank);

    }

    // On its wheels: the nose held up while the air still carries it, then let down, the chute and the brakes.
    private static void Roll(GuideContext context, ref GuideState state, in GlideSight sight) {

        ref var glide = ref state.Glide;

        var vessel = context.Vessel;

        if (glide.Leg != GlideLeg.Roll) {

            glide.Enter(GlideLeg.Roll, context.Time);
            glide.Touched = context.Time;
            glide.PitchNow = sight.Pitch;
            glide.Level = false;

        }

        glide.HeightWanted = 0;
        glide.SpeedWanted = 0;
        glide.Surplus = 0;
        glide.BankWanted = 0;
        glide.AlphaWanted = glide.Alpha;
        glide.BrakeWanted = 1;
        glide.Level |= vessel.WheelsDown > 2;
        GlideHelm.Set(context, state, "speedbrake", 1);

        var lowering = glide.Level ? 0 : sight.Equivalent < NoseDown || context.Time - glide.Touched > 6 ? -NoseRate * Degree : 0;

        glide.PitchNow = glide.Level || !state.Engaged ? sight.Pitch : Math.Max(glide.PitchNow + lowering * context.DeltaTime, -4 * Degree);

        var here = vessel.Rotation * double3.UnitY;
        var level = double3.Normalize(GuideMath.Horizontal(here, context.Up));
        var side = double3.Cross(level, context.Up);
        var strip = context.PadToWorld * double3.UnitX;

        // Towards the middle of the strip, by where its nose points now.
        var turn = sight.Strip is null ? 0 : Math.Clamp(Math.Atan2(double3.Dot(strip, side), double3.Dot(strip, level)) - Math.Clamp((sight.Side + 2.5 * sight.Drift) / 180, -0.06, 0.06), -0.2, 0.2);
        var way = level * Math.Cos(turn) + side * Math.Sin(turn);

        state.HasAttitude = true;
        state.Attitude = GuideMath.Attitude(way * Math.Cos(glide.PitchNow) + context.Up * Math.Sin(glide.PitchNow), way * Math.Sin(glide.PitchNow) - context.Up * Math.Cos(glide.PitchNow));
        state.Spin = side * lowering;

        var remaining = sight.Strip is null ? Remaining : sight.Strip.Length - sight.Along;

        // It pulls from high up on the tail, so the nose is nearly down before it fills.
        GlideHelm.Set(context, state, "chute", (glide.Level || sight.Pitch < ChutePitch * Degree) && sight.Equivalent < ChuteOut && sight.Ground > ChuteGone ? 1 : 0);

        // They come on by themselves whoever has the stick.
        vessel.Braked = glide.Level && (sight.Ground < Braking || remaining < Remaining) ? sight.Ground < Easing ? 0.65 : 1 : 0;
        vessel.Steering = state.Engaged ? Math.Clamp(turn * 180 / Math.PI / 4, -1, 1) : Math.Clamp(vessel.Controls.Input.X + vessel.Controls.Input.Y, -1, 1);

    }

}
