using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// What a guidance program sees of one vessel in one step. Reused from step to step.
public sealed class GuideContext {

    public Vessel Vessel = null!;
    public PhaseData Phase = null!;
    public CelestialSystem System = null!;
    public CelestialBody Body = null!;

    // The pad it left from, and where it is to land.
    public LaunchPad? Home;
    public LandingSpot? Pad;

    public double Time;
    public double DeltaTime;

    // Seconds into the phase, and whether this is its first step.
    public double Elapsed;
    public bool First;

    // Centre of mass from the middle of the body, and its velocity, along the world's axes.
    public double3 Position;
    public double3 Velocity;

    public double3 Up;
    public double3 AirVelocity;

    // Turns the pad's axes into the world's at this moment.
    public doubleQuat PadToWorld;

    // Of what comes to rest there, from where it does, and the velocity over the ground; both along the pad's axes.
    public double3 Offset;
    public double3 GroundVelocity;

    public int Stage;

    // Working space of the landing program.
    public readonly LandingForecast Landing = new();

    public double Mass => Vessel.Mass.Mass;

    public double Gravity => Vessel.Environment.Gravity.Length();

    public double Pressure => Vessel.Environment.Air.Pressure;

    public double3 Nose => Vessel.Rotation * double3.UnitY;

    public StageDefinition StageDefinition => Vessel.Vehicle.Stages[Stage];

    // How the tower takes hold of it, if that is where it is going.
    public CatchData? Catch => Pad is LaunchPad ? StageDefinition.Data.Catch : null;

    public void Set(Vessel vessel, PhaseData phase, CelestialSystem system, LaunchPad? home, LandingSpot? pad, double time, double deltaTime) {

        Vessel = vessel;
        Phase = phase;
        System = system;
        Body = system[vessel.Environment.Body];
        Home = home is not null && home.Body == Body.Index ? home : null;
        Pad = pad is not null && pad.Body == Body.Index ? pad : null;
        Time = time;
        DeltaTime = deltaTime;
        Elapsed = time - vessel.Guide.PhaseStart;
        First = Elapsed < deltaTime * 0.5;
        Stage = Math.Max(vessel.ActiveStage, 0);

        var frame = system.StateAt(Body.Index, time);

        Position = vessel.CenterOfMass - frame.Position;
        Velocity = vessel.Velocity - frame.Velocity;
        Up = double3.Normalize(Position);
        AirVelocity = vessel.Environment.AirVelocity;

        if (Pad is null) {

            return;

        }

        PadToWorld = doubleQuat.Normalize(Body.RotationAt(time) * Pad.Frame);
        Offset = Pad.Offset(vessel, system, time);
        GroundVelocity = doubleQuat.Conjugate(PadToWorld) * AirVelocity;

    }

    // From the middle of the running engines to the centre of mass, along the vessel's own axes.
    public double3 ThrustLine() {

        var middle = double3.Zero;
        var count = 0;

        foreach (var e in StageDefinition.Engines) {

            if (Vessel.EngineOn[e] && !Vessel.Engines[e].Failed) {

                middle += Vessel.Vehicle.Engines[e].Position;
                count++;

            }

        }

        return count > 0 ? double3.Normalize(Vessel.Mass.CenterOfMass - middle / count) : double3.UnitY;

    }

    // Thrust at a full lever of the engines now asked for, and of what burns strapped to the side, with the mass they use a second.
    public double FullThrust(double pressure, out double massFlow) {

        var total = 0.0;

        massFlow = 0;

        for (var s = 0; s <= Stage; s++) {

            if (s != Stage && !(Vessel.Aside(s) && Vessel.StageLit[s])) {

                continue;

            }

            foreach (var e in Vessel.Vehicle.Stages[s].Engines) {

                if (Vessel.EngineOn[e] && !Vessel.Engines[e].Failed) {

                    var engine = Vessel.Vehicle.Engines[e].Engine;

                    total += engine.ThrustAt(pressure) * Vessel.StageThrottle[s];
                    massFlow += engine.MassFlow * Vessel.StageThrottle[s];

                }

            }

        }

        return total;

    }

    // What the engines of its own stage now asked for use a second at a full lever, as what is strapped to the side burns its own.
    public double OwnFlow() {

        var flow = 0.0;

        foreach (var e in Vessel.Vehicle.Stages[Stage].Engines) {

            if (Vessel.EngineOn[e] && !Vessel.Engines[e].Failed) {

                flow += Vessel.Vehicle.Engines[e].Engine.MassFlow * Vessel.StageThrottle[Stage];

            }

        }

        return flow;

    }

    // Throttle that keeps the push under a number of gravities.
    public double Limited(double gravities) {

        var full = FullThrust(Pressure, out _);

        return full > 0 ? Math.Min(1, gravities * EngineDefinition.StandardGravity * Mass / full) : 1;

    }

}

// Flies one kind of phase. Programs keep nothing themselves: whatever they remember lives in the vessel's guide state.
public abstract class GuideProgram {

    // Sets the advice in `state`; true once the phase is over.
    public abstract bool Update(GuideContext context, ref GuideState state);

    // Whether the step key has something to do now, for phases a step ends.
    public virtual bool Ready(GuideContext context, in GuideState state) => true;

}

public static class GuideMath {

    // Orbits that lean further than this are flown southwards, and metres a second north or south that settle the matter.
    private const double Steep = 60;
    private const double Settled = 100;

    // The level way to fly from here for an orbit that leans so many degrees; due east if it cannot lean so little. The sea off the Cape lies south for the steep ones, north for the rest.
    public static double3 Way(GuideContext context, double inclination) {

        var axis = double3.NormalizeOrZero(context.Body.AngularVelocity);
        var east = double3.Normalize(double3.Cross(axis, context.Up));
        var north = double3.Cross(context.Up, east);
        var latitude = Math.Asin(Math.Clamp(double3.Dot(axis, context.Up), -1, 1));
        var sine = Math.Cos(inclination * Math.PI / 180) / Math.Cos(latitude);

        if (Math.Abs(sine) >= 1) {

            return east * Math.Sign(sine);

        }

        var speed = double3.Dot(context.Velocity, north);
        var side = Math.Abs(speed) > Settled ? Math.Sign(speed) : inclination > Steep ? -1 : 1;

        return east * sine + north * (Math.Sqrt(1 - sine * sine) * side);

    }

    // The attitude with the nose along one direction and the vehicle's +X as near another as that allows.
    public static doubleQuat Attitude(double3 nose, double3 belly) {

        nose = double3.Normalize(nose);

        var x = belly - nose * double3.Dot(belly, nose);

        if (x.LengthSquared() < 1e-8) {

            x = double3.Cross(nose, Math.Abs(nose.Y) < 0.9 ? double3.UnitY : double3.UnitX);

        }

        x = double3.Normalize(x);

        var z = double3.Cross(x, nose);

        double4x4 basis;

        basis.X = new double4(x, 0);
        basis.Y = new double4(nose, 0);
        basis.Z = new double4(z, 0);
        basis.W = new double4(0, 0, 0, 1);

        return doubleQuat.Normalize(doubleQuat.CreateFromRotationMatrix(basis));

    }

    // 0 to 1 as a value goes from one end to the other, level at both.
    public static double Smooth(double value, double from, double to) {

        var share = Math.Clamp((value - from) / (to - from), 0, 1);

        return share * share * (3 - 2 * share);

    }

    public static double3 Horizontal(double3 vector, double3 up) => vector - up * double3.Dot(vector, up);

    public static double Angle(double3 a, double3 b) => Math.Acos(Math.Clamp(double3.Dot(a, b) / Math.Max(a.Length() * b.Length(), 1e-12), -1, 1));

    public static double3 Clamp(double3 vector, double length) {

        var size = vector.Length();

        return size > length ? vector * (length / size) : vector;

    }

    // `from` turned towards `to` by at most an angle.
    public static double3 Toward(double3 from, double3 to, double angle) {

        var between = Angle(from, to);

        if (between <= angle) {

            return double3.Normalize(to);

        }

        var axis = double3.Cross(from, to);

        if (axis.LengthSquared() < 1e-12) {

            axis = double3.Cross(from, Math.Abs(from.Y) < 0.9 ? double3.UnitY : double3.UnitX);

        }

        return doubleQuat.CreateFromAxisAngle(double3.Normalize(axis), angle) * double3.Normalize(from);

    }

}
