using Brutal.Numerics;
using FullThrust.Core.Orbits;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;

namespace FullThrust.Core.Flight.Guidance;

// Coasts in orbit and works out when to leave it, so that the site lies under the end of the fall.
public sealed class OrbitProgram : GuideProgram {

    private const int Refinements = 8;
    private const double Close = 2_000;

    // Seconds before searching anew.
    private const double Again = 60;

    // How high the sun has to stand to land by, as the sine of that.
    private const double Day = 0.15;

    public override bool Update(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var lead = phase.Get("lead", 90);

        if (context.First) {

            state.EventTime = 0;
            state.Mark = double3.Zero;

        }

        // Planned once settled on the orbit, and again when a chance has gone by.
        if (context.Mark is not null && context.Elapsed > 2 && context.Time > state.PartStart && (state.EventTime <= 0 || context.Time > state.EventTime)) {

            state.Mark = double3.Zero;
            state.EventTime = Plan(context, lead, out var mark);
            state.Mark = mark;

            // A capsule cannot glide off what a long burn is late by.
            if (state.EventTime > 0 && context.Country is not null) {

                var push = new Push(context.FullThrust(0, out var flow), flow, context.Mass);
                var burn = context.Vessel.Vehicle.Data.Phases[context.Vessel.Vehicle.PhaseIndex(phase.Next)];

                state.EventTime -= push.Seconds(DeorbitProgram.Brake(context.Position, context.Velocity, context.Body, burn)) / 2;

            }
            state.PartStart = context.Time + Again;

        }

        state.Until = state.EventTime > 0 ? state.EventTime - lead : state.PartStart;
        state.Attitude = GuideMath.Attitude(double3.Normalize(-context.Velocity), context.Up);
        state.HasAttitude = true;
        state.Throttle = 0;
        context.Vessel.StageLit[context.Stage] &= !state.Engaged;
        state.Engines = 0;

        return state.EventTime > 0 && context.Time >= state.EventTime - lead;

    }

    // First moment to brake from which the fall ends beside the site, or 0 if none comes up in the time searched. In open country it comes down wherever its way crosses that, by day if it can.
    private static double Plan(GuideContext context, double lead, out double3 mark) {

        mark = double3.Zero;

        var phase = context.Phase;
        var body = context.Body;
        var next = context.Vessel.Vehicle.PhaseIndex(phase.Next);
        var mu = body.GravitationalParameter;
        var start = new StateVector(context.Position, context.Velocity);
        var elements = OrbitalElements.FromState(start, mu);
        var period = elements.Period(mu);

        if (next < 0 || !double.IsFinite(period)) {

            return 0;

        }

        var burn = context.Vessel.Vehicle.Data.Phases[next];
        var rate = 2 * Math.PI / period - body.AngularVelocity.Length() * Math.Cos(start.Inclination(body.AngularVelocity));
        var when = context.Time + lead + phase.Get("rest", 120);
        var latest = when + phase.Get("searchDays", 2) * 86_400;
        var reach = phase.Get("crossRange", 120_000);
        var dark = 0.0;

        while (when < latest) {

            for (var i = 0; i < Refinements; i++) {

                var miss = DeorbitProgram.Miss(context, context.System.Propagator.Propagate(start, mu, when - context.Time), when, burn, out var fall);

                if (i == 0 && miss.X > 0) {

                    miss.X -= 2 * Math.PI * body.Radius;

                }

                when -= miss.X / (rate * body.Radius);

                if (Math.Abs(miss.X) > Close) {

                    continue;

                }

                if (Math.Abs(miss.Y) >= reach) {

                    break;

                }

                if (context.Country is null) {

                    return when;

                }

                var day = double3.Dot(body.RotationAt(fall.Time) * double3.Normalize(fall.Point), context.System.Sun.DirectionAt(fall.Time)) > Day;

                if (day || dark <= 0) {

                    mark = fall.Point;

                }

                if (day) {

                    return when;

                }

                dark = dark > 0 ? dark : when;

                break;

            }

            when += period * 0.5;

        }

        return dark;

    }

}

// Brakes out of orbit until the fall, flown at its middling bank, ends at the site.
public sealed class DeorbitProgram : GuideProgram {

    // Metres per second the burn may end early or late by to land the fall on the site.
    private const double Trim = 5;

    public override bool Update(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var backward = double3.Normalize(-context.Velocity);

        state.Attitude = GuideMath.Attitude(backward, context.Up);
        state.HasAttitude = true;
        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 1;

        var off = GuideMath.Angle(context.Nose, backward);

        // The engine waits while its propellant settles, and a turn that comes round late takes about as long over its last stretch.
        if (context.Time < state.EventTime - Thrusters.SettleSeconds || off > (state.Part == 0 ? 0.2 : 0.1)) {

            state.Throttle = 0;
            state.ToGo = Brake(context.Position, context.Velocity, context.Body, phase);

            return false;

        }

        if (state.Part == 0) {

            state.Part = 1;
            state.PartStart = context.Time;
            state.Bank = context.Velocity.Length();

        }

        state.Throttle = phase.Get("throttle", 0.4);

        var done = state.Bank - context.Velocity.Length();

        state.ToGo = Brake(context.Position, context.Velocity, context.Body, phase);

        if (context.Mark is null) {

            return state.ToGo <= 0.5;

        }

        var miss = Fall(context, context.Position, context.Velocity, context.Time, phase, out var fall);

        state.Arrive = fall.AirTime;
        state.MissAlong = miss.X;
        state.MissAcross = miss.Y;

        // Every metre per second taken off pulls the end of the fall back towards the site.
        return done > 5 && (miss.X <= 0 && state.ToGo < Trim || state.ToGo <= -Trim);

    }

    // Speed to take off for the orbit's low point to reach the asked height.
    public static double Brake(double3 position, double3 velocity, Bodies.CelestialBody body, Vehicles.PhaseData phase) {

        var mu = body.GravitationalParameter;
        var radius = position.Length();
        var low = body.Radius + phase.Get("perigee", 40_000);
        var wanted = Math.Sqrt(2 * mu * low / (radius * (radius + low)));

        return velocity.Length() - wanted;

    }

    public static double3 Miss(GuideContext context, in StateVector state, double time, Vehicles.PhaseData burn, out FallResult fall) {

        var slowed = state.Velocity - double3.Normalize(state.Velocity) * Brake(state.Position, state.Velocity, context.Body, burn);

        return Fall(context, state.Position, slowed, time, burn, out fall);

    }

    // Metres long of the site along the ground track, and to its right.
    private static double3 Fall(GuideContext context, double3 position, double3 velocity, double time, Vehicles.PhaseData burn, out FallResult fall) {

        // A capsule comes in alone, a ship as it is.
        var askew = burn.Get("askew", 0) * Math.PI / 180;
        var shape = askew > 0 ? ReentryProgram.Shape(context.Vessel, askew) : EntryProgram.Shape(context.Vessel, burn.Get("angle", 65) * Math.PI / 180, burn.Get("glideSpeed", 300));

        shape.Bank = burn.Get("bank", 50) * Math.PI / 180;

        // Lift to both sides in turn leaves the track straight, so only its upward share counts here.
        shape.LiftArea *= Math.Cos(shape.Bank);
        shape.Bank = 0;

        fall = FallPredictor.Run(context.Body, position, velocity, time, burn.Get("endAltitude", 1_000), shape);

        var turn = context.Body.RotationAt(fall.Time);
        var site = double3.Normalize(turn * context.Mark!.Value);
        var normal = double3.Normalize(double3.Cross(position, velocity));

        return EntryProgram.Split(context.Body, double3.Normalize(turn * fall.Point), site, normal);

    }

}

// Belly first through the atmosphere: banks to stretch or shorten the fall, then glides over the site.
public sealed class EntryProgram : GuideProgram {

    private const int Coast = 0;
    private const int Bank = 1;
    private const int Glide = 2;
    private const int Face = 3;

    private const double BankRate = 5;

    // Seconds before the air, or before it vents, from which it is watched over.
    private const double Early = 60;

    // Seconds it wants to face the right way for before the flip.
    private const double Settling = 14;

    // Radians ahead of the nose it is asked to turn to at most.
    private const double MostTurn = 1.4;

    // As a slope: the flaps can barely hold the nose above level.
    private const double LeastDip = 0.09;

    // Share of the turn rate it asks for, so there is some left to catch up with.
    private const double TurnShare = 0.9;

    // The hull with its landing propellant only and its flaps out, as it will be when it matters.
    public static FallShape Shape(Vessel vessel, double angle, double flatSpeed = 0) {

        var shape = FallPredictor.At(vessel, angle);

        shape.FlatSpeed = flatSpeed;
        shape.FlatArea = flatSpeed > 0 ? FallPredictor.At(vessel, Math.PI / 2).DragArea : 0;

        var stage = Math.Max(vessel.LowestStage, 0);

        foreach (var t in vessel.Vehicle.Stages[stage].Tanks) {

            if (!vessel.Vehicle.Tanks[t].Reserve) {

                shape.Mass -= vessel.Tanks[t];

            }

        }

        return shape;

    }

    // From one place on the ground to another, both as directions: metres along the track and to the right of it.
    public static double3 Split(Bodies.CelestialBody body, double3 place, double3 site, double3 normal) {

        var ahead = double3.Normalize(double3.Cross(normal, site));
        var along = Math.Atan2(double3.Dot(place, ahead), double3.Dot(place, double3.Normalize(site - normal * double3.Dot(site, normal))));
        var across = Math.Asin(Math.Clamp(double3.Dot(site, normal), -1, 1)) - Math.Asin(Math.Clamp(double3.Dot(place, normal), -1, 1));

        return new double3(along * body.Radius, across * body.Radius, 0);

    }

    public override bool Update(GuideContext context, ref GuideState state) {

        if (context.Pad is null) {

            return false;

        }

        var phase = context.Phase;
        var vessel = context.Vessel;
        var environment = vessel.Environment;
        var angle = phase.Get("angle", 65) * Math.PI / 180;

        state.Throttle = 0;
        state.Engines = 0;
        state.HasAttitude = true;

        if (context.First) {

            state.Attitude = vessel.Rotation;
            state.Part = Coast;
            state.Bank = phase.Get("bank", 50);
            state.BankSign = 0;
            state.EventTime = 0;

        }

        var along = context.AirVelocity / Math.Max(environment.AirSpeed, 1);

        if (state.Part < Glide) {

            var lift = double3.NormalizeOrZero(context.Up - along * double3.Dot(context.Up, along));
            var side = double3.Cross(along, lift);

            if (state.Part == Coast && environment.DynamicPressure > 20) {

                state.Part = Bank;

            }

            // What is left in the main tanks goes overboard just before the air is met: its weight would pull the tail down.
            if (!state.Dumped && phase.Get("ventLead", 0) is > 0 and var ahead && (state.Part == Bank || state.EventTime > 0 && context.Time > state.EventTime - ahead)) {

                state.Dumped = true;
                vessel.Venting = true;

            }

            if (state.ImpactAge <= 0) {

                Steer(context, ref state, angle, along, side);
                state.ImpactAge = state.Part == Coast ? 10 : 1;

            }

            state.ImpactAge -= context.DeltaTime;
            state.Until = state.Part == Coast ? state.EventTime - phase.Get("ventLead", 0) - Early : 0;

            var lean = state.Bank * Math.PI / 180 * state.BankSign;
            var pull = lift * Math.Cos(lean) + side * Math.Sin(lean);

            state.Attitude = Turn(context, state.Attitude, GuideMath.Attitude(along * Math.Cos(angle) + pull * Math.Sin(angle), along * Math.Sin(angle) - pull * Math.Cos(angle)));

            if (state.Part == Bank && (environment.AirSpeed < phase.Get("glideSpeed", 300) || environment.Altitude < phase.Get("glideAltitude", 12_000))) {

                state.Part = Glide;

            }

            return false;

        }

        return Fly(context, ref state);

    }

    // Finds the bank whose fall ends level with the site, and banks to whichever side the site lies once the track is off by enough.
    private static void Steer(GuideContext context, ref GuideState state, double angle, double3 along, double3 side) {

        const double Probe = 6;

        var phase = context.Phase;
        var shape = Shape(context.Vessel, angle, phase.Get("glideSpeed", 300));
        var end = phase.Get("endAltitude", 1_000);
        var normal = double3.Normalize(double3.Cross(context.Position, context.Velocity));

        double Long(double bank, out FallResult fall) {

            var flown = shape;

            flown.LiftArea *= Math.Cos(bank * Math.PI / 180);
            fall = FallPredictor.Run(context.Body, context.Position, context.Velocity, context.Time, end, flown);

            var turn = context.Body.RotationAt(fall.Time);

            return Split(context.Body, double3.Normalize(turn * fall.Point), double3.Normalize(turn * context.Pad!.Center), normal).X - phase.Get("aimLong", 0);

        }

        var now = Long(state.Bank, out var landing);
        var other = Long(state.Bank + Probe, out _);
        var slope = (other - now) / Probe;

        state.Impact = landing.Point;
        state.ImpactTime = landing.Time;
        state.EventTime = landing.AirTime > context.Time ? landing.AirTime : 0;
        state.HasImpact = true;
        state.Shape = shape;
        state.Shape.LiftArea *= Math.Cos(state.Bank * Math.PI / 180);
        state.MissAlong = now;

        if (Math.Abs(slope) > 1) {

            var change = Math.Clamp(-now / slope, -BankRate, BankRate);

            state.Bank = Math.Clamp(state.Bank + change, phase.Get("leastBank", 15), phase.Get("mostBank", 100));

        }

        var turnNow = context.Body.RotationAt(state.ImpactTime);
        var site = turnNow * context.Pad!.Center - context.Position;
        var level = GuideMath.Horizontal(along, context.Up);
        var way = GuideMath.Horizontal(site, context.Up);
        var off = Math.Atan2(double3.Dot(way, side), double3.Dot(way, level));

        state.MissAcross = -off * way.Length();

        if (state.BankSign == 0) {

            state.BankSign = off >= 0 ? 1 : -1;

        }

        var band = phase.Get("band", 4) * Math.PI / 180;

        if (off * state.BankSign < -band) {

            state.BankSign = -state.BankSign;

        }

    }

    // Falling flat, a round hull is only pushed along its own length, so the nose turns to where it has to go and dips.
    private static bool Fly(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var vessel = context.Vessel;
        var environment = vessel.Environment;
        var offset = ReturnTarget.Offset(context, state);
        var velocity = context.GroundVelocity;
        var heading = doubleQuat.CreateFromAxisAngle(double3.UnitY, (context.Catch?.YawDeg ?? 0) * Math.PI / 180) * double3.UnitX;

        // The flip throws the ship the way its nose points, so it starts from behind.
        var place = new double3(offset.X, 0, offset.Z) + heading * phase.Get("behind", 60);
        var drift = new double3(velocity.X, 0, velocity.Z);
        var speed = Math.Max(-velocity.Y, 20);
        var height = offset.Y - phase.Get("flipHeight", 700);
        var left = Math.Max(height / speed, 0);

        // At its terminal speed the air stops a drift in this many seconds.
        var decay = speed / context.Gravity;
        var coast = decay * (1 - Math.Exp(-left / decay));
        var miss = place + drift * coast;

        state.EventTime = context.Time + left;
        ReturnTarget.Report(context, ref state, miss);

        var hold = Math.Max(environment.DynamicPressure * Shape(vessel, Math.PI / 2).DragArea / context.Mass, 3);
        var most = Math.Tan(phase.Get("lean", 25) * Math.PI / 180);
        var push = GuideMath.Clamp(miss * (-phase.Get("gain", 2) / (decay * Math.Max(left - coast, phase.Get("quickest", 5)) * hold)), most);

        var up = -context.AirVelocity / Math.Max(environment.AirSpeed, 1);
        var from = double3.Normalize(GuideMath.Horizontal(context.Nose, up));
        var round = Math.Abs(Swing(from, context.PadToWorld * heading, up)) / (phase.Get("turnRate", 5) * TurnShare * Math.PI / 180);

        // A long way round has to begin early.
        if (left < Math.Max(phase.Get("turnTime", 15), round + Settling)) {

            state.Part = Face;

        }

        // With nothing left to correct, or no time to, it faces the way the flip needs. Never asked to go far round at once: the shortest way there would take it over its side or its nose.
        var ahead = context.PadToWorld * (state.Part == Face ? heading : push + heading * 0.05);
        var turn = Swing(from, ahead, up);
        var nose = Math.Abs(turn) > MostTurn ? doubleQuat.CreateFromAxisAngle(up, Math.CopySign(MostTurn, turn)) * from : double3.Normalize(GuideMath.Horizontal(ahead, up));
        var dip = Math.Atan(Math.Clamp(double3.Dot(context.PadToWorld * push, nose), -LeastDip, most));

        state.Attitude = GuideMath.Attitude(nose * Math.Cos(dip) - up * Math.Sin(dip), -up * Math.Cos(dip) - nose * Math.Sin(dip));

        return height <= 0;

    }

    // Radians about an axis from one direction round to another.
    private static double Swing(double3 from, double3 to, double3 axis) => Math.Atan2(double3.Dot(double3.Cross(from, to), axis), double3.Dot(from, GuideMath.Horizontal(to, axis)));

    // Rolls the attitude over at a steady rate, carried along as the flow swings round. The hold keeps close behind it, and so keeps the belly to the flow all the way.
    private static doubleQuat Turn(GuideContext context, doubleQuat from, doubleQuat to) {

        if (context.Vessel.Heading != double3.Zero && context.Vessel.Environment.AirSpeed > 1) {

            from = doubleQuat.Normalize(SpaceMath.FromTo(context.Vessel.Heading, context.AirVelocity / context.Vessel.Environment.AirSpeed) * from);

        }

        var near = doubleQuat.Dot(from, to);
        var angle = 2 * Math.Acos(Math.Min(Math.Abs(near), 1));
        var most = context.Phase.Get("turnRate", 5) * TurnShare * Math.PI / 180 * context.DeltaTime;

        return angle <= most ? to : doubleQuat.Normalize(doubleQuat.Slerp(from, near < 0 ? new doubleQuat(-to.X, -to.Y, -to.Z, -to.W) : to, most / angle));

    }

}
