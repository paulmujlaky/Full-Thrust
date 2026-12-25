using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// Where a returning stage is headed and how far off it is.
public static class ReturnTarget {

    // The point aimed at on the ground, in the pad's axes: under the tower's arms, or the safe spot offshore.
    public static double3 Point(LaunchPad pad, in GuideState state) {

        return state.Away && pad.Data.Catch is { } tower ? LaunchPad.Vector(tower.Divert) : double3.Zero;

    }

    // From where the stage should come to rest to where it is, in the pad's axes, height included.
    public static double3 Offset(GuideContext context, in GuideState state) {

        if (!state.Away) {

            return context.Offset;

        }

        var vessel = context.Vessel;
        var foot = vessel.Rotation * new double3(0, context.StageDefinition.Base - vessel.Mass.CenterOfMass.Y, 0);
        var place = context.Pad!.ToPad(context.System.WorldToBodyFixed(context.Body.Index, vessel.CenterOfMass + foot, context.Time)) - Point(context.Pad, state);

        return new double3(place.X, vessel.Environment.GroundAltitude + double3.Dot(foot, context.Up), place.Z);

    }

    // Altitude over the body's reference radius at which a predicted fall ends.
    public static double EndAltitude(GuideContext context, in GuideState state) {

        return state.Away ? 0 : context.Pad!.Center.Length() - context.Body.Radius + context.Pad.RailHeight;

    }

    // Refreshes where an unpowered fall ends, and the miss from the aim point: x and z of the pad's axes, metres.
    public static double3 Predict(GuideContext context, ref GuideState state, double interval, double standoff) {

        var pad = context.Pad!;

        if (!state.HasImpact || state.ImpactAge >= interval) {

            var fall = FallPredictor.Run(context.Body, context.Position, context.Velocity, context.Time, EndAltitude(context, state), FallPredictor.EndFirst(context.Vessel));

            state.Impact = fall.Point;
            state.ImpactTime = fall.Time;
            state.ImpactAge = 0;
            state.HasImpact = true;

        }

        state.ImpactAge += context.DeltaTime;

        var miss = pad.ToPad(state.Impact) - Point(pad, state) - new double3(state.Away ? 0 : standoff, 0, 0);

        miss.Y = 0;
        Report(context, ref state, miss);

        return miss;

    }

    // Splits a miss into along and across the way the vehicle travels, for the pilot.
    public static void Report(GuideContext context, ref GuideState state, double3 miss) {

        var track = new double3(context.GroundVelocity.X, 0, context.GroundVelocity.Z);

        // Near vertical there is no telling long from short, so the way to the pad stands in.
        if (track.Length() < 20) {

            track = new double3(-Math.Sign(context.Offset.X), 0, 0);

        }

        track = double3.NormalizeOrZero(track);
        state.MissAlong = double3.Dot(miss, track);
        state.MissAcross = double3.Dot(miss, new double3(-track.Z, 0, track.X));

    }

}

// Turns the spent booster round and throws it back at its launch site, on ever fewer engines.
public sealed class BoostbackProgram : GuideProgram {

    private const int Clear = 0;
    private const int Turn = 1;
    private const int Burn = 2;

    // A turn longer than this is led by a point this far ahead of the nose, up and over the top.
    private const double LongTurn = 1.6;
    private const double TurnLead = 1.5;

    public override bool Update(GuideContext context, ref GuideState state) {

        if (context.Pad is null) {

            return true;

        }

        var phase = context.Phase;
        var miss = ReturnTarget.Predict(context, ref state, 0.1, phase.Get("standoff", 0));
        var fall = Math.Max(state.ImpactTime - context.Time, 10);
        var needed = GuideMath.Horizontal(context.PadToWorld * (miss * (-1 / fall)), context.Up);
        var pitch = phase.Get("pitch", 6) * Math.PI / 180;
        var way = double3.NormalizeOrZero(needed);

        state.ToGo = needed.Length();
        state.Goal = Math.Max(state.Goal, state.ToGo);

        // Close to the end the way to push swings about, so it is held.
        if (state.Part < Burn || state.ToGo > phase.Get("hold", 25)) {

            var nose = way * Math.Cos(pitch) + context.Up * Math.Sin(pitch);
            var turn = GuideMath.Angle(context.Nose, nose) > LongTurn
                ? doubleQuat.CreateFromAxisAngle(double3.Normalize(double3.Cross(context.Up, way)), TurnLead)
                : Space.SpaceMath.FromTo(context.Nose, nose);

            state.Attitude = doubleQuat.Normalize(turn * context.Vessel.Rotation);

        }

        state.HasAttitude = state.Part > Clear;

        switch (state.Part) {

            case Clear:
                state.Engines = (int)phase.Get("turnEngines", 5);
                state.Throttle = context.Vessel.Controls.Throttle;

                if (context.Elapsed > phase.Get("clear", 3)) {

                    state.Part = Turn;

                }

                return false;

            case Turn:
                // A few engines stay lit through the turn for their gimbals.
                state.Engines = (int)phase.Get("turnEngines", 5);
                state.Throttle = 0.01;

                if (GuideMath.Angle(context.Nose, way * Math.Cos(pitch) + context.Up * Math.Sin(pitch)) < phase.Get("lightWithin", 25) * Math.PI / 180) {

                    state.Part = Burn;

                }

                return false;

        }

        var step = 0;

        while (step < phase.Engines.Count - 1 && state.ToGo < phase.Get("handover", step, 0)) {

            step++;

        }

        // Never back up to more engines once some are down.
        state.Engines = state.Engines > 0 && state.PartStart > 0 ? Math.Min(state.Engines, phase.Engines[step]) : phase.Engines[step];
        state.PartStart = context.Time;
        state.Throttle = state.ToGo < 15 ? 0.01 : context.Limited(phase.Get("maxG", 4));

        var tail = context.Vessel.Thrust / context.Mass * context.Vessel.Vehicle.Engines[context.StageDefinition.Engines[0]].Engine.Data.Cycle.TailPush;

        return state.ToGo < tail || double3.Dot(needed, context.Nose) < 0 && state.ToGo < 60;

    }

}

// Falls engines first and leans against the air to bring the landing point onto the tower.
public sealed class DescentProgram : GuideProgram {

    // Dynamic pressure below which leaning does nothing worth having.
    private const double Bite = 800;

    public override bool Update(GuideContext context, ref GuideState state) {

        if (context.Pad is null) {

            return false;

        }

        var phase = context.Phase;
        var vessel = context.Vessel;
        var environment = vessel.Environment;
        var miss = ReturnTarget.Predict(context, ref state, 0.2, phase.Get("standoff", 0));
        var back = environment.DynamicPressure > 50 && double3.Dot(context.AirVelocity, context.Up) < 0 ? -context.AirVelocity / environment.AirSpeed : double3.Normalize(context.Up - double3.NormalizeOrZero(GuideMath.Horizontal(context.AirVelocity, context.Up)) * 0.25);
        var lean = double3.Zero;

        if (environment.DynamicPressure > Bite) {

            var left = Math.Clamp(state.ImpactTime - context.Time, phase.Get("quickest", 9), 60);
            var wanted = GuideMath.Horizontal(context.PadToWorld * (miss * (-phase.Get("gain", 3.5) / (left * left))), back);

            lean = wanted * (Lean(context, wanted.Length()) / Math.Max(wanted.Length(), 1e-6));

        }

        // Air pushes a falling hull away from the side its top leans to.
        state.Attitude = GuideMath.Attitude(back - lean, context.PadToWorld * double3.UnitX);
        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;
        state.EventTime = state.ImpactTime - phase.Get("warpMargin", 75);

        var next = vessel.Vehicle.PhaseIndex(phase.Next);

        if (next < 0) {

            return false;

        }

        var speed = -double3.Dot(context.AirVelocity, context.Up);
        var height = ReturnTarget.Offset(context, state).Y - speed * phase.Get("lightLead", 1.4);

        // Higher up the air does the braking.
        return speed > 20 && height < phase.Get("lightBelow", 3000) && speed >= LandingProgram.Profile(vessel.Vehicle.Data.Phases[next], height);

    }

    // Tangent of the lean that makes a sideways acceleration, from the hull's own lift and crossflow drag.
    private static double Lean(GuideContext context, double acceleration) {

        const double Probe = 0.1;

        var limit = Math.Tan(context.Phase.Get("lean", 10) * Math.PI / 180);
        var pressure = context.Vessel.Environment.DynamicPressure;
        var local = new double3(Math.Sin(Probe), -Math.Cos(Probe), 0);
        var push = -FlightDynamics.AirForce(context.Vessel, local * Math.Sqrt(2), 1, context.Vessel.Environment.Mach).X / Probe;

        return push <= 0 ? 0 : Math.Min(acceleration * context.Mass / (pressure * push), limit);

    }

}

// Brakes along a fixed profile of speed against height, down to a crawl between the arms or onto the water.
public sealed class LandingProgram : GuideProgram {

    // Speed towards a height it waits at, per metre left.
    private const double Approach = 0.8;

    // Speed the profile allows at a height above the resting point: a steady crawl at the end, harder braking further up.
    public static double Profile(PhaseData phase, double height) {

        var speed = phase.Get("crawl", 2.5);
        var bottom = phase.Get("crawlHeight", 12);

        for (var i = 0; ; i++) {

            var brake = Math.Max(phase.Get("brake", i, 5), 0.1);
            var next = i < phase.Engines.Count - 1 ? phase.Get("speeds", i, 1e9) : 1e9;
            var top = bottom + (next * next - speed * speed) / (2 * brake);

            if (height <= top || next >= 1e9) {

                return Math.Sqrt(speed * speed + 2 * brake * Math.Max(0, height - bottom));

            }

            speed = next;
            bottom = top;

        }

    }

    private static double Brake(PhaseData phase, double speed) {

        var i = 0;

        while (i < phase.Engines.Count - 1 && speed > phase.Get("speeds", i, 1e9)) {

            i++;

        }

        return phase.Get("brake", i, 5);

    }

    public override bool Update(GuideContext context, ref GuideState state) {

        if (context.Pad is null) {

            return false;

        }

        var phase = context.Phase;
        var vessel = context.Vessel;
        var offset = ReturnTarget.Offset(context, state);
        var velocity = context.GroundVelocity;
        var height = offset.Y;
        var speed = -velocity.Y;
        var wanted = Profile(phase, height);
        var brake = height > phase.Get("crawlHeight", 12) ? Brake(phase, speed) : 0;

        var place = new double3(offset.X, 0, offset.Z);
        var drift = new double3(velocity.X, 0, velocity.Z);
        var off = place.Length();

        // Everything is timed to arrive together; only if it does not does the vehicle wait over the arms.
        if (!state.Away) {

            var gate = off > FlightSimulation.CatchRadius * 0.95 || drift.Length() > FlightSimulation.CatchDrift ? phase.Get("gate", 6) : context.Pad.ArmsClosed ? 0 : 2;
            var above = Math.Max(height - gate, 0);
            var firm = phase.Get("brake", 0, 5) * 1.5;
            var ease = firm / (Approach * Approach);
            var slow = above < ease ? Approach * above : Math.Sqrt(firm * (2 * above - ease));

            // Only ever cuts in close to the arms, below the first change of engines.
            if (gate > 0 && slow < wanted && wanted < phase.Get("speeds", 0, 1e9)) {

                wanted = slow;
                brake = Math.Min(Approach * wanted, firm);

            }

        }

        // How fast the wanted speed falls depends on how fast the height does.
        brake *= Math.Clamp(speed / Math.Max(wanted, 0.1), 0, 1.5);

        var full = Math.Max(context.FullThrust(context.Pressure, out _), 1);
        var least = full * context.Vessel.Vehicle.Engines[context.StageDefinition.Engines[0]].Engine.Data.MinThrottle / context.Mass;
        var up = Math.Clamp(context.Gravity + brake + (speed - wanted) * phase.Get("stiffness", 0.9), 1, 200);
        var held = Math.Max(up, least);
        var share = Math.Clamp(Math.Max(height - 8, (off - 2) * 3) / 30, 0, 1);
        var close = Math.Tan(phase.Get("closeLean", 4) * Math.PI / 180);
        var lean = double.Lerp(close, Math.Tan(phase.Get("lean", 14) * Math.PI / 180), share);
        var left = Clock(phase, height, speed);

        // What the air does by itself is taken off the engines' share: it helps the braking and fights the lean.
        var local = doubleQuat.Conjugate(vessel.Rotation) * context.AirVelocity;
        var air = vessel.Rotation * FlightDynamics.AirForce(vessel, local, vessel.Environment.Air.Density, vessel.Environment.Mach) / context.Mass;

        // The hull answers late, so it is steered by where its present lean will have taken it.
        var shove = doubleQuat.Conjugate(context.PadToWorld) * (vessel.Rotation * context.ThrustLine() * (vessel.Thrust / context.Mass) + air);
        var lag = phase.Get("lag", 1);
        var moved = new double3(shove.X, 0, shove.Z) * lag;
        var soon = drift + moved;
        var there = place + (drift + moved * 0.5) * lag;

        // In line with the gap between the arms before the hull drops into it, then in towards the tower along them.
        // Away from it one spot is as good as another, so it just stops drifting.
        var side = state.Away ? soon * -0.7 : new double3(
            Arrive(there.X, soon.X, left - lag - Clock(phase, phase.Get("reachAt", 12), 0), phase.Get("quickest", 3), speed), 0,
            Arrive(there.Z, soon.Z, left - lag - Clock(phase, phase.Get("lineUpAt", 50), 0), phase.Get("quickest", 3), speed));

        up = Math.Max(up - Math.Max(double3.Dot(air, context.Up), 0), 1);
        held = Math.Max(up, least);

        var sideways = GuideMath.Horizontal(context.PadToWorld * GuideMath.Clamp(Lean(context, side, held, air) * held, held * lean), context.Up);

        var upright = double3.Dot(context.Nose, context.Up);

        var push = sideways + context.Up * held;

        state.Attitude = GuideMath.Attitude(push, context.PadToWorld * (doubleQuat.CreateFromAxisAngle(double3.UnitY, (context.Catch?.YawDeg ?? 0) * Math.PI / 180) * double3.UnitX));

        // Engines off the axis only stop turning the hull once they push through its middle, so that line is what gets aimed.
        state.Attitude = doubleQuat.Normalize(Space.SpaceMath.FromTo(state.Attitude * context.ThrustLine(), double3.Normalize(push)) * state.Attitude);
        state.HasAttitude = true;
        state.EventTime = context.Time + left;
        ReturnTarget.Report(context, ref state, place);

        var needed = up * context.Mass;

        state.Engines = Engines(context, state, needed, speed);

        // Tipping upright takes the engines' full swing but little push; once upright the throttle makes up for the lean.
        state.Throttle = upright < 0.7 ? 0.01 : Math.Clamp(needed / upright / full, 0.01, 1);

        return false;

    }

    // Down the scheduled counts as the speed comes off, once fewer can push hard enough; back up if they turn out not to.
    private static int Engines(GuideContext context, in GuideState state, double needed, double speed) {

        var phase = context.Phase;
        var counts = phase.Engines;
        var current = counts.IndexOf(state.Engines);

        if (current < 0) {

            return counts[0];

        }

        var stage = context.Stage;
        var vehicle = context.Vessel.Vehicle;

        if (current < counts.Count - 1 && speed < phase.Get("speeds", counts.Count - 2 - current, 0) * 1.1 && needed < EngineSelector.Thrust(vehicle, stage, counts[current + 1], context.Pressure) * phase.Get("handover", 0.85) && context.Elapsed > 1) {

            return counts[current + 1];

        }

        if (current > 0 && needed > context.FullThrust(context.Pressure, out _) * 1.05) {

            return counts[current - 1];

        }

        return counts[current];

    }

    // Seconds from a height down to the arms: at the present speed until that meets the profile, if it is still under it, and then along it.
    public static double Clock(PhaseData phase, double height, double speed) {

        var from = phase.Get("crawl", 2.5);
        var bottom = phase.Get("crawlHeight", 12);

        if (height <= bottom) {

            return Math.Max(height, 0) / from;

        }

        var total = bottom / from;

        for (var i = 0; ; i++) {

            var brake = Math.Max(phase.Get("brake", i, 5), 0.1);
            var next = i < phase.Engines.Count - 1 ? phase.Get("speeds", i, 1e9) : 1e9;
            var fast = Math.Sqrt(from * from + 2 * brake * (height - bottom));

            // Slower than the profile is here: it falls on as it does until they meet.
            if (speed > from && speed < Math.Min(next, fast)) {

                return total + (speed - from) / brake + (height - bottom - (speed * speed - from * from) / (2 * brake)) / speed;

            }

            if (fast <= next) {

                return total + (fast - from) / brake;

            }

            total += (next - from) / brake;
            bottom += (next * next - from * from) / (2 * brake);
            from = next;

        }

    }

    // Slope of the nose, in the pad's axes, that gives a sideways acceleration. Engines push the way it leans and air the other way,
    // so fast it follows the flow, and only leans off that as far as one of the two clearly wins.
    private static double3 Lean(GuideContext context, double3 wanted, double thrust, double3 air) {

        const double Probe = 0.2;

        var environment = context.Vessel.Environment;
        var speed = Math.Max(environment.AirSpeed, 1);
        var local = new double3(Math.Sin(Probe), -Math.Cos(Probe), 0);
        var push = -FlightDynamics.AirForce(context.Vessel, local * Math.Sqrt(2), 1, environment.Mach).X / Probe * environment.DynamicPressure / context.Mass;
        var drag = Math.Max(-double3.Dot(air, context.AirVelocity) / speed, 0);

        // Close to a hover there is no flow worth following.
        var follow = new double3(context.GroundVelocity.X, 0, context.GroundVelocity.Z) * (-GuideMath.Smooth(speed, 10, 40) / speed);
        var gain = thrust - push;
        var sure = GuideMath.Smooth(Math.Abs(gain) / thrust, 0.1, 0.5);

        return follow + (wanted - follow * (thrust + drag)) * (sure / (Math.Sign(gain) * Math.Max(Math.Abs(gain), thrust * 0.25)));

    }

    // Sideways acceleration that ends a drift at the right place and moment. Fast it comes off along with the rest of the speed;
    // slow it eases to nothing by the end, so the hull arrives upright.
    private static double Arrive(double off, double drift, double left, double quickest, double speed) {

        var fast = GuideMath.Smooth(speed, 45, 100);

        left = Math.Max(left, quickest);

        return -(12 - 6 * fast) * off / (left * left) - (6 - 2 * fast) * drift / left;

    }

}
