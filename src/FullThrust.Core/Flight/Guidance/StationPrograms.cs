using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Simulation;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// Where something in orbit has to be so that a flight from a site can meet it.
public static class StationOrbit {

    // Its state about the body at a time, for a craft that lifts off from a place fixed to the body.
    public static StateVector At(CelestialBody body, double3 site, StationData station, double liftoff, double time) {

        var overhead = double3.Normalize(body.RotationAt(liftoff + station.PlaneAfter) * site);
        var axis = double3.NormalizeOrZero(body.AngularVelocity);
        var east = double3.Normalize(double3.Cross(axis, overhead));
        var north = double3.Cross(overhead, east);
        var latitude = Math.Asin(Math.Clamp(double3.Dot(axis, overhead), -1, 1));
        var sine = Math.Clamp(Math.Cos(station.InclinationDeg * Math.PI / 180) / Math.Cos(latitude), -1, 1);
        var way = east * sine + north * Math.Sqrt(1 - sine * sine);

        var radius = body.Radius + station.Altitude;
        var speed = Math.Sqrt(body.GravitationalParameter / radius);
        var angle = station.AheadDeg * Math.PI / 180 + speed / radius * (time - liftoff);

        return new StateVector((overhead * Math.Cos(angle) + way * Math.Sin(angle)) * radius, (way * Math.Cos(angle) - overhead * Math.Sin(angle)) * speed);

    }

}

// Goes round with its collar ahead and the same side to the ground all the way, and takes whatever is docked to it along.
public sealed class StationProgram : GuideProgram {

    public override bool Update(GuideContext context, ref GuideState state) {

        state.HasAttitude = true;
        state.Throttle = 0;
        state.Engines = 0;
        state.Fixed = true;
        state.Attitude = Facing(context.Vessel, context.Guest, context.Position, context.Velocity);
        state.Spin = double3.Cross(context.Position, context.Velocity) / context.Position.LengthSquared();
        state.Until = double.PositiveInfinity;

        // Docked, it stays for a while.
        if (context.Phase.Get("hours", 0) is > 0 and var hours) {

            state.EventTime = context.Vessel.Guide.PhaseStart + hours * 3600;
            state.Until = state.EventTime;

        }

        return false;

    }

    public override bool Ready(GuideContext context, in GuideState state) => context.Elapsed >= context.Phase.Get("hours", 0) * 3600;

    public static doubleQuat Facing(double3 position, double3 velocity) => GuideMath.Attitude(double3.Normalize(GuideMath.Horizontal(velocity, double3.Normalize(position))), -position);

    // Of a craft that flies as the station does, or carries it at its collar.
    public static doubleQuat Facing(Vessel vessel, Vessel? guest, double3 position, double3 velocity) {

        var facing = Facing(position, velocity);

        return guest is not null && guest.Vehicle.Stages[guest.LowestStage].Data.Abroad is not null ? doubleQuat.Normalize(facing * doubleQuat.Conjugate(guest.SeatRotation)) : facing;

    }

}

// Works in orbit with its nose and its back held to the way it flies and to the ground, until its steps are done or its time is up.
public sealed class AttendProgram : GuideProgram {

    public override bool Update(GuideContext context, ref GuideState state) {

        var phase = context.Phase;
        var ahead = double3.Normalize(GuideMath.Horizontal(context.Velocity, context.Up));
        var side = double3.Cross(ahead, context.Up);

        // Degrees: the nose round from the way it flies towards the right, then up from level, and the roll about it from belly down.
        var yaw = phase.Get("yaw", 0) * Math.PI / 180;
        var pitch = phase.Get("pitch", 0) * Math.PI / 180;
        var roll = phase.Get("roll", 180) * Math.PI / 180;
        var level = ahead * Math.Cos(yaw) + side * Math.Sin(yaw);
        var nose = level * Math.Cos(pitch) + context.Up * Math.Sin(pitch);
        var belly = level * Math.Sin(pitch) - context.Up * Math.Cos(pitch);

        state.HasAttitude = true;
        state.Attitude = doubleQuat.Normalize(doubleQuat.CreateFromAxisAngle(nose, roll) * GuideMath.Attitude(nose, belly));
        state.Throttle = 0;
        state.Engines = 0;
        state.Loose = phase.Get("loose", 1) > 0 && phase.Steps.Count == 0;

        // Pushes off what it has just let go of, its back first.
        if (phase.Get("away", 0) is > 0 and var push && context.Elapsed < phase.Get("awaySeconds", 10)) {

            state.HasAttitude = false;
            state.Loose = false;
            state.Shove = context.Vessel.Rotation * double3.UnitX * -push;

        }
        context.Vessel.StageLit[context.Stage] &= !state.Engaged;

        // What comes next may need the sun for a while.
        var seconds = phase.Get("seconds", 0);
        var left = Math.Max(seconds - context.Elapsed, 0);

        left += Daylight.Wait(context, phase.Get("light", 0), left);

        state.EventTime = phase.Steps.Count == 0 ? context.Time + left : state.Step < phase.Steps.Count ? context.Vessel.Guide.StepTime + phase.Steps[state.Step].After : 0;
        state.Until = state.EventTime;

        return phase.Steps.Count == 0 && left <= 0;

    }

}
