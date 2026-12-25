using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// Works through the phase's steps by the clock: the countdown.
public sealed class HoldProgram : GuideProgram {

    public override bool Update(GuideContext context, ref GuideState state) {

        state.HasAttitude = false;
        state.Throttle = 1;

        return false;

    }

}

// Straight up, then a gravity turn into the plane that brings the ship home, until only the landing propellant is left.
public sealed class AscentProgram : GuideProgram {

    // Orbits that lean further than this are flown southwards.
    private const double Steep = 60 * Math.PI / 180;

    public override bool Update(GuideContext context, ref GuideState state) {

        if (state.PlaneNormal == double3.Zero) {

            state.PlaneNormal = Plane(context);

        }

        // Something is parting company: hold still for it.
        if (state.Step >= context.Phase.Steps.Count && state.Step > 0 || context.Vessel.Pending.Exists(p => p.Action.Do != "pad")) {

            // Shut down on purpose, it stays that way.
            state.Throttle = context.Vessel.StageLit[context.Stage] ? state.Throttle : 0;

            return false;

        }

        var phase = context.Phase;
        var environment = context.Vessel.Environment;
        var downrange = double3.Normalize(double3.Cross(state.PlaneNormal, context.Up));
        var start = phase.Get("turnStart", 400);
        var share = Math.Clamp((environment.GroundAltitude - start) / (phase.Get("turnEnd", 60_000) - start), 0, 1);
        var pitch = (90 - (90 - phase.Get("endPitch", 30)) * Math.Pow(share, phase.Get("shape", 0.6))) * Math.PI / 180;
        var nose = context.Up * Math.Sin(pitch) + downrange * Math.Cos(pitch);

        // In thick air the nose stays close to the flow, whatever the programme says.
        if (environment.DynamicPressure > phase.Get("windLimit", 3000)) {

            nose = GuideMath.Toward(context.AirVelocity, nose, phase.Get("windAngle", 3) * Math.PI / 180);

        }

        nose = Dodge(context, nose);

        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 0;
        state.Throttle = Math.Min(context.Limited(phase.Get("maxG", 3.5)), Eased(environment.DynamicPressure, phase.Get("maxQ", 0)));

        context.FullThrust(context.Pressure, out var flow);
        state.EventTime = flow > 0 ? context.Time + Math.Max(0, Spare(context)) / (flow * Math.Max(state.Throttle, 0.1)) : 0;

        var belly = (state.HasAttitude ? state.Attitude : context.Vessel.Rotation) * double3.UnitX;

        state.Attitude = GuideMath.Attitude(nose, Roll(context, state, nose, belly));
        state.HasAttitude = true;

        return false;

    }

    public override bool Ready(GuideContext context, in GuideState state) => Spare(context) <= 0;

    // Throttle that eases off as the air's pressure comes near a limit; none for 0.
    private static double Eased(double pressure, double limit) => limit > 0 ? 1 - Math.Clamp((pressure / limit - 0.8) / 0.2, 0, 1) : 1;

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

        } else if (context.Vessel.Environment.GroundAltitude > phase.Get("rollStart", 0)) {

            wanted = state.PlaneNormal * (double3.Dot(state.PlaneNormal, belly) < 0 ? -1 : 1);

        }

        belly = GuideMath.Horizontal(belly, nose);
        wanted = GuideMath.Horizontal(wanted, nose);

        return GuideMath.Toward(belly, wanted, phase.Get("rollRate", 8) * Math.PI / 180 * context.DeltaTime);

    }

    private static double Spare(GuideContext context) => context.Vessel.Propellant(context.Stage) - context.Phase.Get("reserve", 0);

    // The orbit through the site now and through where the turning planet has carried it when the ship is back.
    private static double3 Plane(GuideContext context) {

        var axis = double3.NormalizeOrZero(context.Body.AngularVelocity);
        var turn = context.Body.AngularVelocity.Length() * context.Phase.Get("returnMinutes", 0) * 60;
        var lean = context.Phase.Get("inclination", 0) * Math.PI / 180;

        if (turn > 0.01) {

            return double3.Normalize(double3.Cross(context.Up, doubleQuat.CreateFromAxisAngle(axis, turn) * context.Up));

        }

        var east = double3.Normalize(double3.Cross(axis, context.Up));
        var latitude = Math.Asin(Math.Clamp(double3.Dot(axis, context.Up), -1, 1));
        var sine = Math.Cos(lean) / Math.Cos(latitude);

        // The way to set out along for the orbit to lean this far; the sea off the Cape lies south for the steep ones, north for the rest.
        if (lean <= Math.Abs(latitude) || Math.Abs(sine) >= 1) {

            return double3.Normalize(double3.Cross(context.Up, east));

        }

        var north = double3.Cross(context.Up, east);
        var way = east * sine + north * (Math.Sqrt(1 - sine * sine) * (Math.Abs(lean) > Steep ? -1 : 1));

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

        var mu = context.Body.GravitationalParameter;
        var radius = context.Position.Length();
        var target = context.Body.Radius + phase.Get("altitude", 200_000);
        var normal = state.PlaneNormal;
        var downrange = double3.Normalize(double3.Cross(normal, context.Up));
        var climb = double3.Dot(context.Velocity, context.Up);
        var along = double3.Dot(context.Velocity, downrange);
        var limit = phase.Get("maxG", 3.5) * Vehicles.EngineDefinition.StandardGravity;
        var full = context.FullThrust(context.Pressure, out var flow);

        state.Engines = phase.Engines.Count > 0 ? phase.Engines[0] : 0;
        state.HasAttitude = true;

        if (full <= 0) {

            state.Attitude = GuideMath.Attitude(downrange, context.Up);

            return false;

        }

        var push = Math.Min(full / context.Mass, limit);
        var remaining = Math.Max(Math.Sqrt(mu * (2 / target - 1 / Axis(context, target))) - along, 0);
        var level = Math.Max(double3.Dot(context.Nose, downrange), 0.5);
        var left = BurnTime(remaining / level, full, flow, context.Mass, limit);
        var horizon = Math.Max(left, Settle);
        var weight = mu / (radius * radius) - along * along / radius;

        // The straight-line guidance law: the acceleration that brings both height and climb to their ends at once.
        var rise = 6 * (target - radius) / (horizon * horizon) - 4 * climb / horizon + weight;
        var across = -6 * double3.Dot(context.Position, normal) / (horizon * horizon) - 4 * double3.Dot(context.Velocity, normal) / horizon;
        var vertical = Math.Clamp(rise / push, -0.45, 0.85);
        var sideways = Math.Clamp(across / push, -0.2, 0.2);
        var forward = Math.Sqrt(Math.Max(1 - vertical * vertical - sideways * sideways, 0.05));

        state.Attitude = GuideMath.Attitude(context.Up * vertical + normal * sideways + downrange * forward, context.Up);
        state.Throttle = Math.Min(1, limit * context.Mass / full);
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
        var tail = vessel.Thrust / context.Mass * vessel.Vehicle.Engines[context.StageDefinition.Engines[0]].Engine.Data.Cycle.TailPush;

        return (wanted - energy) / speed <= tail;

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
