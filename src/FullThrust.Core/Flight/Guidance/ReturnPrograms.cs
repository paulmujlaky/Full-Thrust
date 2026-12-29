using Brutal.Numerics;
using FullThrust.Core.Terrain;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// Where a returning stage is headed and how far off it is.
public static class ReturnTarget {

    // The point aimed at on the ground, in the pad's axes: where it is to come to rest, or the safe spot aside.
    public static double3 Point(LandingSpot pad, in GuideState state) => state.Aborted ? state.Aside : state.Away ? pad.Divert : double3.Zero;

    // From where the stage should come to rest to where it is, in the pad's axes, height included.
    public static double3 Offset(GuideContext context, in GuideState state) {

        if (!state.Away) {

            return context.Offset;

        }

        var vessel = context.Vessel;
        var foot = vessel.Rotation * new double3(0, context.StageDefinition.Base + context.StageDefinition.Foot - vessel.Mass.CenterOfMass.Y, 0);
        var place = context.Pad!.ToPad(context.System.WorldToBodyFixed(context.Body.Index, vessel.CenterOfMass + foot, context.Time)) - Point(context.Pad, state);

        return new double3(place.X, vessel.Environment.GroundAltitude + double3.Dot(foot, context.Up), place.Z);

    }

    // Altitude over the body's reference radius at which a predicted fall ends.
    public static double EndAltitude(GuideContext context, in GuideState state) {

        return state.Away ? 0 : context.Pad!.Center.Length() - context.Body.Radius + context.Pad.RestHeight;

    }

    // Refreshes where an unpowered fall ends, and the miss from the aim point: x and z of the pad's axes, metres.
    public static double3 Predict(GuideContext context, ref GuideState state, double interval, double standoff) {

        var pad = context.Pad!;

        if (!state.HasImpact || state.ImpactAge >= interval) {

            state.Shape = FallPredictor.EndFirst(context.Vessel);
            Burns(context, ref state.Shape);

            var fall = FallPredictor.Run(context.Body, context.Position, context.Velocity, context.Time, EndAltitude(context, state), state.Shape);

            state.Impact = fall.Point;
            state.ImpactTime = fall.Time;
            state.BurnTime = Math.Max(fall.BurnTime - context.Phase.Get("lightLead", 1.4), 0);
            state.ImpactAge = 0;
            state.HasImpact = true;

        }

        state.ImpactAge += context.DeltaTime;

        var miss = pad.ToPad(state.Impact) - Point(pad, state) - new double3(state.Away ? 0 : standoff, 0, 0);

        miss.Y = 0;
        Report(context, ref state, miss);

        return miss;

    }

    // Counts in the burns still to come, or under way.
    private static void Burns(GuideContext context, ref FallShape shape) {

        var vehicle = context.Vessel.Vehicle;
        var phase = context.Phase;

        while (true) {

            if (phase.Program == "brake") {

                var count = phase.Engines.Count > 0 ? phase.Engines[0] : 1;
                var engine = vehicle.Engines[context.StageDefinition.Engines[0]].Engine;

                shape.BrakeAltitude = context.Phase == phase ? double.MaxValue : phase.Get("altitude", 60_000);
                shape.BrakeFloor = phase.Get("floor", 0);
                shape.BrakeSpeed = phase.Get("until", 800);
                shape.BrakeRate = Math.Min(EngineSelector.Thrust(vehicle, context.Stage, count, 0) / context.Mass, phase.Get("maxG", 4) * EngineDefinition.StandardGravity);
                shape.BrakeExhaust = engine.Data.IspVacuum * EngineDefinition.StandardGravity;

            } else if (phase.Program == "landing") {

                shape.Burn = new LandingProfile(phase);
                shape.Landing = phase.Get("ahead", 0) > 0 ? shape.Burn : null;

            }

            if (vehicle.PhaseIndex(phase.Next) is not (>= 0 and var next)) {

                return;

            }

            phase = vehicle.Data.Phases[next];

        }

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
                state.Throttle = state.Engines > 0 ? context.Vessel.Controls.Throttle : 0;

                if (context.Elapsed > phase.Get("clear", 3)) {

                    state.Part = Turn;

                }

                return false;

            case Turn:
                // A few engines stay lit through the turn for their gimbals.
                state.Engines = (int)phase.Get("turnEngines", 5);
                state.Throttle = state.Engines > 0 ? 0.01 : 0;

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

    // Seconds from the start command until engines push hard enough to count.
    private const double Starting = 1.5;

    public override bool Update(GuideContext context, ref GuideState state) {

        if (context.Pad is null) {

            return false;

        }

        var phase = context.Phase;
        var vessel = context.Vessel;
        var environment = vessel.Environment;
        var miss = ReturnTarget.Predict(context, ref state, 0.2, phase.Get("standoff", 0));
        var next = vessel.Vehicle.PhaseIndex(phase.Next);

        // With an entry burn ahead it turns its engines to the flow slowly, long before there is any.
        var early = next >= 0 && vessel.Vehicle.Data.Phases[next].Program == "brake";
        var back = (early || environment.DynamicPressure > 50) && double3.Dot(context.AirVelocity, context.Up) < 0 ? -context.AirVelocity / environment.AirSpeed : double3.Normalize(context.Up - double3.NormalizeOrZero(GuideMath.Horizontal(context.AirVelocity, context.Up)) * 0.25);
        var lean = double3.Zero;

        if (environment.DynamicPressure > Bite) {

            var left = Math.Clamp(state.ImpactTime - context.Time, phase.Get("quickest", 9), 60);

            // The air takes sideways speed off again as it takes off the rest, so a push now moves the landing point by less than the time left would.
            var fading = vessel.Load / environment.AirSpeed;
            var lever = fading > 1e-6 ? (1 - Math.Exp(-fading * left)) / fading : left;
            var wanted = GuideMath.Horizontal(context.PadToWorld * (miss * (-phase.Get("gain", 3.5) / (left * lever))), back);

            lean = wanted * (Lean(context, wanted.Length()) / Math.Max(wanted.Length(), 1e-6));

        }

        // The path bends down all the while, and the hull follows what it is told a moment late: enough to push it off course.
        if (environment.DynamicPressure > Bite) {

            var bend = double3.Cross(context.AirVelocity, context.Up * -context.Gravity) / (environment.AirSpeed * environment.AirSpeed);
            var late = 2 * FlightDynamics.SasDamping / (vessel.Stiffness > 0 ? vessel.Stiffness : FlightDynamics.SasFrequency);

            back += double3.Cross(bend, back) * late;

        }

        // Air pushes a falling hull away from the side its top leans to.
        state.Attitude = GuideMath.Attitude(back - lean, context.PadToWorld * double3.UnitX);
        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;
        state.EventTime = state.ImpactTime - phase.Get("warpMargin", 75);

        if (next < 0) {

            return false;

        }

        // Ahead of an entry burn there is only its height to wait for.
        if (early) {

            // Ahead of it by the time the engines take to push, their propellant settled first if it floats.
            var sink = -double3.Dot(context.AirVelocity, context.Up);
            var start = Starting + (vessel.Load < Thrusters.FreeFall ? Thrusters.SettleSeconds : 0);

            state.EventTime = 0;

            return state.Shape.BrakeRate > 0 && state.Shape.Brakes(environment.Altitude - sink * start, environment.AirSpeed, sink);

        }

        var speed = -double3.Dot(context.AirVelocity, context.Up);
        var height = ReturnTarget.Offset(context, state).Y - speed * phase.Get("lightLead", 1.4);

        // Higher up the air does the braking.
        return speed > 20 && height < phase.Get("lightBelow", 3000) && speed >= new LandingProfile(vessel.Vehicle.Data.Phases[next]).Speed(height);

    }

    // Tangent of the lean that makes a sideways acceleration, from the hull's own lift and crossflow drag.
    private static double Lean(GuideContext context, double acceleration) {

        const int Tries = 4;

        var most = context.Phase.Get("lean", 10) * Math.PI / 180;
        if (most <= 0) {

            return 0;

        }

        var needed = acceleration * context.Mass / context.Vessel.Environment.DynamicPressure;
        var angle = most * 0.5;

        // The push grows faster than the angle.
        for (var i = 0; i < Tries; i++) {

            var push = -FlightDynamics.TrimmedForce(context.Vessel, new double3(Math.Sin(angle), -Math.Cos(angle), 0) * Math.Sqrt(2), 1, context.Vessel.Environment.Mach, 1, 0).X;

            if (push <= 0) {

                return 0;

            }

            angle = Math.Clamp(angle * needed / push, 1e-5, most);

        }

        return Math.Tan(angle);

    }

}

// Brakes along a fixed profile of speed against height, down to a crawl between the arms or onto the water.
public sealed class LandingProgram : GuideProgram {

    // How the lean allowed grows with what it does, and the share of it always allowed.
    private const double FullLean = 2;
    private const double LeastLean = 0.25;

    // Metres a second it may still be forecast to come in at, and more for each metre left, as much can change on the way.
    private const double HardImpact = 15;
    private const double Doubt = 0.012;

    // Share of the propellant the forecast asks for that has to be there, and metres over the arms below which it is too late to go elsewhere.
    private const double LeastPropellant = 0.95;
    private const double LateAbort = 20;

    // Metres from the tower's middle at which it comes down after an abort, and those it keeps on the way.
    private const double AsideReach = 90;
    private const double AsideClear = 40;

    // Metres over a pad below which there is no going up again.
    private const double CutBelow = 5;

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
        var profile = new LandingProfile(phase);
        var wanted = profile.Speed(height);
        var brake = profile.Brake(height, speed);

        var place = new double3(offset.X, 0, offset.Z);
        var drift = Math.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
        var off = place.Length();

        // Everything is timed to arrive together; only if it does not does the vehicle wait over the arms.
        if (!state.Away && context.Pad is LaunchPad tower) {

            var gate = off > FlightSimulation.CatchRadius * 0.95 || drift > FlightSimulation.CatchDrift ? phase.Get("gate", 6) : tower.ArmsClosed ? 0 : LandingProfile.Clear;

            (wanted, brake) = profile.Wait(height, gate, wanted, brake);

        }

        // What the air does by itself is taken off the engines' share: it helps the braking and fights the lean.
        var local = doubleQuat.Conjugate(vessel.Rotation) * context.AirVelocity;
        var air = vessel.Rotation * FlightDynamics.AirForce(vessel, local, vessel.Environment.Air.Density, vessel.Environment.Mach) / context.Mass;
        var up = Math.Max(profile.Push(context.Gravity, brake, speed, wanted) - Math.Max(double3.Dot(air, context.Up), 0), 1);
        var share = Math.Clamp(Math.Max(height - 8, (off - 2) * 3) / 30, 0, 1);
        var close = Math.Tan(phase.Get("closeLean", 4) * Math.PI / 180);
        var lean = double.Lerp(close, Math.Tan(phase.Get("lean", 14) * Math.PI / 180), share);

        // In line with the gap between the arms before the hull drops into it, then in towards the tower along them.
        // Away from it one spot is as good as another, so it just stops drifting.
        var forecast = context.Landing;
        var quickest = phase.Get("quickest", 6);

        var sound = EngineSelector.Swinging(vessel, context.Stage);
        var maimed = sound < phase.Engines[0] && !state.Aborted;

        forecast.Run(context, profile, state, offset, quickest, sound, maimed);

        // Between two sets of engines it cannot tell yet, unless it reckons with them all.
        var fast = (maimed || phase.Engines.IndexOf(state.Engines) <= 0) && forecast.Impact > HardImpact + height * Doubt;

        if (!state.Away && context.Pad is LaunchPad { Data.Catch: { } arms } && height > LateAbort && (fast || Dry(context, forecast))) {

            state.Aborted = true;
            state.Aside = Aside(arms, place, place + new double3(velocity.X, 0, velocity.Z) * forecast.Arrival);

        }

        // Steering by the whole set is what keeps the way in wide of the tower, even with one dead.
        if (maimed && !state.Aborted) {

            forecast.Run(context, profile, state, offset, quickest, int.MaxValue, false);

        }

        var slope = forecast.Steer(Math.Max(forecast.Time(phase.Get("reachAt", 12)), quickest), Math.Max(forecast.Time(phase.Get("lineUpAt", 50)), quickest), state.Away && !state.Aborted);

        // An engine that cannot throttle down to a hover is cut at the bottom, or it would carry the stage off again.
        if (context.Pad is LandingDeck && height < CutBelow && velocity.Y > 0) {

            vessel.StageLit[context.Stage] = false;
            state.Throttle = 0;

            return false;

        }

        // Leaning far while it does next to nothing only has to be undone later.
        lean *= Math.Clamp(Math.Abs(forecast.Authority) * FullLean, LeastLean, 1);

        var push = GuideMath.Horizontal(context.PadToWorld * GuideMath.Clamp(slope, lean), context.Up) + context.Up;

        state.Attitude = GuideMath.Attitude(push, context.PadToWorld * (doubleQuat.CreateFromAxisAngle(double3.UnitY, (context.Catch?.YawDeg ?? 0) * Math.PI / 180) * double3.UnitX));

        // Engines off the axis only stop turning the hull once they push through its middle, so that line is what gets aimed.
        state.Attitude = doubleQuat.Normalize(Space.SpaceMath.FromTo(state.Attitude * context.ThrustLine(), double3.Normalize(push)) * state.Attitude);
        state.HasAttitude = true;
        state.EventTime = context.Time + forecast.Arrival;
        ReturnTarget.Report(context, ref state, place);

        state.Engines = Engines(context, profile, state, up * context.Mass, speed);

        // Nothing stands in for the dead ones once too few can swing, so the rest push harder.
        var burning = state.EngineOverride ? vessel.EngineCount[context.Stage] : EngineSelector.Standing(vessel, context.Stage, state.Engines);

        state.Throttle = Math.Clamp(forecast.Thrust(up, speed, double3.Dot(context.Nose, context.Up)) * context.Mass / EngineSelector.Thrust(vessel.Vehicle, context.Stage, burning, context.Pressure), 0.01, LandingProfile.Most(context, state.Engines));

        return false;

    }

    // Whether what is left in the tanks can no longer stop it at the arms.
    private static bool Dry(GuideContext context, LandingForecast forecast) {

        var engine = context.Vessel.Vehicle.Engines[context.StageDefinition.Engines[0]].Engine;
        var needed = context.Mass * (1 - Math.Exp(-forecast.Effort * engine.MassFlow / engine.ThrustAt(context.Pressure)));

        return context.Vessel.Propellant(context.Stage) < needed * LeastPropellant;

    }

    // Straight away from the tower, on the side it falls to anyway unless the tower stands in the way there.
    private static double3 Aside(TowerCatchData arms, double3 from, double3 to) {

        var tower = new double3(arms.Hinge[0], 0, arms.Hinge[2]);
        var way = to - from;
        var nearest = from + way * Math.Clamp(double3.Dot(tower - from, way) / Math.Max(way.LengthSquared(), 1), 0, 1);
        var clear = (nearest - tower).Length() > AsideClear;

        return tower + double3.Normalize((clear ? to : from) - tower) * AsideReach;

    }

    // Down the scheduled counts as the speed comes off, once fewer can push hard enough; back up if they turn out not to.
    private static int Engines(GuideContext context, LandingProfile profile, in GuideState state, double needed, double speed) {

        var counts = context.Phase.Engines;
        var current = Math.Max(counts.IndexOf(state.Engines), 0);
        var fewer = EngineSelector.Thrust(context.Vessel.Vehicle, context.Stage, counts[Math.Min(current + 1, counts.Count - 1)], context.Pressure);

        // Short of an engine, it goes on to the next set as soon as that pushes hard enough.
        var maimed = counts[current] > EngineSelector.Swinging(context.Vessel, context.Stage) && needed < fewer && profile.Covers(current, context.Mass * context.Gravity, context.Mass, fewer);

        if (maimed || context.Elapsed > 1 && profile.HandsOver(current, speed, needed, fewer)) {

            return counts[current + 1];

        }

        if (current > 0 && needed > context.FullThrust(context.Pressure, out _) * 1.05) {

            return counts[current - 1];

        }

        return counts[current];

    }

}

// Falls engines first and brakes above the thick air, leaning to bring the end of the fall onto its mark.
public sealed class BrakeProgram : GuideProgram {

    public override bool Update(GuideContext context, ref GuideState state) {

        if (context.Pad is null) {

            return true;

        }

        var phase = context.Phase;
        var miss = ReturnTarget.Predict(context, ref state, 0.1, 0);
        var speed = context.Vessel.Environment.AirSpeed;
        var left = Math.Max(speed - phase.Get("until", 800), 0);
        var fall = Math.Max(state.ImpactTime - context.Time, 10);
        var back = -context.AirVelocity / Math.Max(speed, 1);
        var needed = GuideMath.Horizontal(context.PadToWorld * (miss * (-1 / fall)), back);
        var lean = GuideMath.Clamp(needed * (phase.Get("gain", 1.5) / Math.Max(left, 50)), Math.Tan(phase.Get("lean", 14) * Math.PI / 180));

        state.ToGo = left;
        state.Attitude = GuideMath.Attitude(back + lean, context.PadToWorld * double3.UnitX);
        state.HasAttitude = true;
        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 1;
        state.Throttle = GuideMath.Angle(context.Nose, back) > 0.5 ? 0 : context.Limited(phase.Get("maxG", 4));

        return left <= 0;

    }

}
