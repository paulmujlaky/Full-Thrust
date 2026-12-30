using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// Works through the phase's steps by the clock: the countdown.
public sealed class HoldProgram : GuideProgram {

    public override bool Update(GuideContext context, ref GuideState state) {

        state.HasAttitude = false;
        state.Throttle = 1;
        state.Until = state.Step < context.Phase.Steps.Count ? state.StepTime + context.Phase.Steps[state.Step].After : 0;

        return false;

    }

}

// Straight up, then a gravity turn into the plane that brings the ship home, until only the landing propellant is left.
public sealed class AscentProgram : GuideProgram {

    public override bool Update(GuideContext context, ref GuideState state) {

        if (state.PlaneNormal == double3.Zero) {

            state.PlaneNormal = Plane(context);

        }

        // Something is parting company: hold still for it.
        if (state.Step >= context.Phase.Steps.Count && state.Step > 0 || context.Vessel.Pending.Exists(p => p.Action.Do != "pad")) {

            // Shut down on purpose, it stays that way.
            state.Throttle = Array.Exists(context.Vessel.StageLit, lit => lit) ? state.Throttle : 0;

            return false;

        }

        var phase = context.Phase;
        var environment = context.Vessel.Environment;
        var downrange = double3.Normalize(double3.Cross(state.PlaneNormal, context.Up));
        var start = phase.Get("turnStart", 400);
        var share = Math.Clamp((environment.GroundAltitude - start) / (phase.Get("turnEnd", 60_000) - start), 0, 1);
        var pitch = (phase.Settings.ContainsKey("pitchSpeeds") ? Pitch(phase, environment.AirSpeed) : 90 - (90 - phase.Get("endPitch", 30)) * Math.Pow(share, phase.Get("shape", 0.6))) * Math.PI / 180;
        var nose = phase.Get("short", -1) >= 0 && context.Pad is not null && context.Home is not null ? Lob(context, ref state) : context.Up * Math.Sin(pitch) + downrange * Math.Cos(pitch);

        // In thick air the nose stays close to the flow, whatever the programme says.
        if (environment.DynamicPressure > phase.Get("windLimit", 3000)) {

            nose = GuideMath.Toward(context.AirVelocity, nose, phase.Get("windAngle", 3) * Math.PI / 180);

        }

        nose = Dodge(context, nose);

        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 0;
        state.Throttle = Math.Min(context.Limited(phase.Get("maxG", 3.5)), Eased(environment.DynamicPressure, phase.Get("maxQ", 0)) * Bucket(phase, environment.AirSpeed));

        var flow = context.OwnFlow();

        state.EventTime = flow > 0 ? context.Time + Math.Max(0, Spare(context)) / (flow * Math.Max(state.Throttle, 0.1)) : 0;

        var belly = (state.HasAttitude ? state.Attitude : context.Vessel.Rotation) * double3.UnitX;

        state.Attitude = GuideMath.Attitude(nose, Roll(context, state, nose, belly));
        state.HasAttitude = true;

        return false;

    }

    public override bool Ready(GuideContext context, in GuideState state) => Spent(context);

    // For a flight that only goes up and comes down: all but upright, leaning just so far that it falls a little short of its landing pad.
    private static double3 Lob(GuideContext context, ref GuideState state) {

        const double LeanSeconds = 8;
        const double MostLean = 0.06;

        var phase = context.Phase;
        var miss = ReturnTarget.Predict(context, ref state, 0.25, 0);
        var home = GuideMath.Horizontal(context.Pad!.ToPad(context.Home!.Center), double3.UnitY);
        var mark = home * Math.Min(phase.Get("short", 0) / Math.Max(home.Length(), 1), 1);

        // Early on a fall from here is a short one, which asks for less of the way.
        var fall = Math.Max(state.ImpactTime - context.Time, 10);
        var whole = 2 * Math.Sqrt(2 * phase.Get("apogee", 100_000) / context.Gravity);
        var needed = (double3.Lerp(home, mark, Math.Min(fall / whole, 1)) - miss) / fall;
        var push = Math.Max(context.FullThrust(context.Pressure, out _) / context.Mass, 1);

        return double3.Normalize(context.Up + context.PadToWorld * GuideMath.Clamp(needed / (push * LeanSeconds), MostLean));

    }

    // Throttle that eases off as the air's pressure comes near a limit; none for 0.
    private static double Eased(double pressure, double limit) => limit > 0 ? 1 - Math.Clamp((pressure / limit - 0.8) / 0.2, 0, 1) : 1;

    // Degrees over the horizon by speed, straight on between the places of a table.
    private static double Pitch(Vehicles.PhaseData phase, double speed) {

        var last = (Speed: phase.Get("pitchSpeeds", 0, 0), Degrees: phase.Get("pitchDegs", 0, 90));

        for (var i = 1; phase.Get("pitchSpeeds", i, -1) is > 0 and var next; i++) {

            if (speed < next) {

                return double.Lerp(last.Degrees, phase.Get("pitchDegs", i, 90), Math.Clamp((speed - last.Speed) / (next - last.Speed), 0, 1));

            }

            last = (next, phase.Get("pitchDegs", i, 90));

        }

        return last.Degrees;

    }

    // Throttle by speed, for engines that ease off on a schedule through the highest air load.
    private static double Bucket(Vehicles.PhaseData phase, double speed) {

        for (var i = 3; i >= 0; i--) {

            if (phase.Get("bucketSpeeds", i, double.PositiveInfinity) <= speed) {

                return phase.Get("bucketThrottles", i, 1);

            }

        }

        return 1;

    }

    // Leans away from the tower as soon as it is clear of the mount, and most of the way back once past the top.
    private static double3 Dodge(GuideContext context, double3 nose) {

        if (context.Home is not { Data.Catch: { } tower }) {

            return nose;

        }

        var height = context.Vessel.Environment.GroundAltitude - context.Vessel.Mass.CenterOfMass.Y - context.Home.Data.Height;
        var lean = GuideMath.Smooth(height, 5, 60) * (1 - 0.75 * GuideMath.Smooth(height, 160, 420)) * (1 - GuideMath.Smooth(height, 500, 1500));

        return double3.Normalize(nose + context.Body.RotationAt(context.Time) * (context.Home.Frame * tower.Away) * (Math.Tan(context.Phase.Get("dodge", 0) * Math.PI / 180) * lean));

    }

    // As it stood on the pad, then edge on so the fins and flaps lie in the plane it pitches in, then heat shield up for staging.
    private static double3 Roll(GuideContext context, in GuideState state, double3 nose, double3 belly) {

        var phase = context.Phase;
        var wanted = belly;

        if (state.EventTime > 0 && state.EventTime - context.Time < phase.Get("stagingRoll", 0)) {

            wanted = context.Up;

        } else if (phase.Get("headsDown", 0) > 0) {

            // Under its tank: its back to the ground, and before it leans over at all already turned that way.
            var downrange = double3.Normalize(double3.Cross(state.PlaneNormal, context.Up));

            wanted = context.Vessel.Environment.GroundAltitude > phase.Get("rollStart", 0) ? context.Up * Math.Max(double3.Dot(nose, downrange), 0.02) - downrange * double3.Dot(nose, context.Up) : belly;

        } else if (context.Vessel.Environment.GroundAltitude > phase.Get("rollStart", 0)) {

            wanted = state.PlaneNormal * (double3.Dot(state.PlaneNormal, belly) < 0 ? -1 : 1);

        }

        belly = GuideMath.Horizontal(belly, nose);
        wanted = GuideMath.Horizontal(wanted, nose);

        return GuideMath.Toward(belly, wanted, phase.Get("rollRate", 8) * Math.PI / 180 * context.DeltaTime);

    }

    // Down to what its stage keeps back, or out of one of the two it burns.
    public static bool Spent(GuideContext context) => Spare(context) <= 0 || Array.TrueForAll(context.StageDefinition.Engines, e => context.Vessel.Engines[e].Starved);

    private static double Spare(GuideContext context) => (context.StageDefinition.Data.Feed is null ? context.Vessel.Propellant(context.Stage) : context.Drawn()) - context.Phase.Get("reserve", 0);

    // The orbit through the site now and through where the turning planet has carried it when the ship is back.
    private static double3 Plane(GuideContext context) {

        var spin = context.Body.AngularVelocity;
        var turn = spin.Length() * context.Phase.Get("returnMinutes", 0) * 60;

        if (turn > 0.01) {

            return double3.Normalize(double3.Cross(context.Up, doubleQuat.CreateFromAxisAngle(double3.NormalizeOrZero(spin), turn) * context.Up));

        }

        // The planet's turn already carries it eastwards, so it sets out aside from the orbit's own way by that much.
        var way = GuideMath.Way(context, context.Phase.Get("inclination", 0)) * Math.Sqrt(context.Body.GravitationalParameter / context.Position.Length()) - double3.Cross(spin, context.Position);

        return double3.Normalize(double3.Cross(context.Up, way));

    }

}

// Steers level into an orbit at the asked height, reaching height, climb rate and plane together as the speed comes up.
public sealed class InsertionProgram : GuideProgram {

    // Guidance stops chasing position this close to the end, where small errors would swing the nose about.
    private const double Settle = 12;

    public override bool Update(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var vessel = context.Vessel;

        if (state.PlaneNormal == double3.Zero) {

            state.PlaneNormal = double3.Normalize(double3.Cross(context.Position, context.Velocity));

        }

        if (state.Step > 0) {

            state.Throttle = 0;

            return false;

        }

        // Any orbit that leans as asked will do, so it is the one through where it is by now.
        if (phase.Get("inclination", 0) > 0) {

            state.PlaneNormal = double3.Normalize(double3.Cross(context.Up, GuideMath.Way(context, phase.Get("inclination", 0))));

        }

        var mu = context.Body.GravitationalParameter;
        var radius = context.Position.Length();
        var low = context.Body.Radius + phase.Get("altitude", 200_000);

        // Cut off on the way up between the orbit's two ends rather than level at one of them.
        var early = phase.Get("cutoff", 0) > 0;
        var target = early ? context.Body.Radius + phase.Get("cutoff", 0) : low;
        var final = Math.Sqrt(mu * (2 / target - 1 / Axis(context, low)));
        var level = Math.Sqrt(mu * low * (2 - low / Axis(context, low))) / target;
        var rising = early ? Math.Sqrt(Math.Max(final * final - level * level, 0)) : 0;
        var normal = state.PlaneNormal;
        var downrange = double3.Normalize(double3.Cross(normal, context.Up));
        var climb = double3.Dot(context.Velocity, context.Up);
        var along = double3.Dot(context.Velocity, downrange);
        var limit = phase.Get("maxG", 3.5) * Vehicles.EngineDefinition.StandardGravity;
        var full = context.FullThrust(context.Pressure, out var flow) * phase.Get("throttle", 1);

        flow *= phase.Get("throttle", 1);

        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 0;
        state.HasAttitude = true;

        if (full <= 0) {

            state.Attitude = GuideMath.Attitude(downrange, context.Up);

            return false;

        }

        var push = Math.Min(full / context.Mass, limit);
        var remaining = Math.Max(level - along, 0);
        var ahead = Math.Max(double3.Dot(context.Nose, downrange), 0.5);
        var left = BurnTime(remaining / ahead, full, flow, context.Mass, limit);
        var horizon = Math.Max(left, Settle);
        var weight = mu / (radius * radius) - along * along / radius;

        // The straight-line guidance law: the acceleration that brings both height and climb to their ends at once.
        var rise = 6 * (target - radius) / (horizon * horizon) - (4 * climb + 2 * rising) / horizon + weight;

        // Where it is cut off on the way up, the climb it leaves with matters more at the end than the height.
        if (early && left < Settle) {

            rise = (rising - climb) / Math.Max(left, 2) + weight;

        }

        var across = -6 * double3.Dot(context.Position, normal) / (horizon * horizon) - 4 * double3.Dot(context.Velocity, normal) / horizon;
        var vertical = Math.Clamp(rise / push, -0.45, 0.85);
        var sideways = Math.Clamp(across / push, -0.2, 0.2);
        var forward = Math.Sqrt(Math.Max(1 - vertical * vertical - sideways * sideways, 0.05));

        var after = phase.Get("rollAfter", 0);
        var roll = phase.Get("roll", 0) * Math.PI / 180 * GuideMath.Smooth(context.Elapsed, after, after + phase.Get("rollTime", 30));

        state.Attitude = GuideMath.Attitude(context.Up * vertical + normal * sideways + downrange * forward, context.Up * Math.Cos(roll) - normal * Math.Sin(roll));
        state.Throttle = Math.Min(phase.Get("throttle", 1), limit * context.Mass / full);
        state.ToGo = remaining;
        state.EventTime = context.Time + left;

        return false;

    }

    // Cut a moment early for what the engines still push as they run down.
    public override bool Ready(GuideContext context, in GuideState state) {

        var vessel = context.Vessel;
        var mu = context.Body.GravitationalParameter;
        var speed = context.Velocity.Length();
        var energy = speed * speed / 2 - mu / context.Position.Length();
        var wanted = -mu / (2 * Axis(context, context.Body.Radius + context.Phase.Get("altitude", 200_000)));
        var tail = vessel.Thrust / context.Mass * context.Engine.Cycle.TailPush;

        // One with others above it hands over to them once it is spent.
        return (wanted - energy) / speed <= tail || context.Phase.Settings.ContainsKey("reserve") && AscentProgram.Spent(context);

    }

    // Half the length of the orbit that is level at a radius and has its other end at the asked height, even under the ground.
    private static double Axis(GuideContext context, double radius) => (radius + context.Body.Radius + context.Phase.Get("other", radius - context.Body.Radius)) / 2;

    private static double BurnTime(double speed, double thrust, double flow, double mass, double limit) {

        var exhaust = thrust / flow;
        var limited = thrust / limit;
        var free = mass > limited ? exhaust * Math.Log(mass / limited) : 0;

        if (speed <= free) {

            return mass * (1 - Math.Exp(-speed / exhaust)) / flow;

        }

        return Math.Max(0, mass - limited) / flow + (speed - free) / limit;

    }

}
