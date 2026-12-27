using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// Craft on wheels: what their struts, tyres and brakes do, and when they have come to a stop.
public sealed partial class FlightSimulation {

    // Metres over the ground under which wheels are looked at.
    private const double WheelHeight = 60;

    // Of the weight on a tyre: what it holds sideways, and what it costs to roll, on hard ground and off it.
    private const double Grip = 0.55;
    private const double Rolling = 0.018;
    private const double SoftRolling = 0.12;

    // Seconds in which a tyre takes up a slip, longer in coarse steps, and a strut's damping by what would stop it dead.
    private const double Bite = 0.12;
    private const double StrutDamping = 0.55;

    // Metres a second at which it counts as stopped, how fast it may come down on its wheels, and seconds a tyre takes to spin up.
    private const double Stopped = 0.25;
    public const double HardLanding = 4.6;
    private const double SpinUp = 0.12;

    // The strip a place fixed to the body lies on, however far down it.
    public Runway? RunwayAt(int body, double3 bodyFixed) {

        foreach (var spot in _spots) {

            if (spot is Runway strip && strip.Body == body && (strip.Center - bodyFixed).LengthSquared() < strip.Length * strip.Length * 1.5 && strip.Holds(strip.Along(bodyFixed))) {

                return strip;

            }

        }

        return null;

    }

    // Metres of the ground over the body's radius at a place, a strip's face included.
    private double FloorAt(CelestialBody body, double3 bodyFixed, Runway? strip) {

        var ground = body.GroundHeight(bodyFixed);

        return strip is not null && strip.Holds(strip.Along(bodyFixed)) ? Math.Max(ground, strip.Center.Length() - body.Radius) : ground;

    }

    // Adds what a craft's wheels do to its force and torque.
    private void Roll(Vessel vessel, double time, double deltaTime) {

        vessel.WheelsDown = 0;

        if (vessel.IsDebris || vessel.Environment.GroundAltitude > WheelHeight) {

            return;

        }

        var body = _system[vessel.Environment.Body];
        var frame = _system.StateAt(body.Index, time);
        var strip = (Runway?)null;
        var looked = false;

        for (var p = 0; p < vessel.Parts.Length; p++) {

            ref var contact = ref vessel.Wheels[p];

            contact.Give = 0;
            contact.Load = 0;

            if (!vessel.Parts[p] || vessel.Vehicle.Parts[p].Data.Wheel is not { } wheel || vessel.GroupDeployed(vessel.Vehicle.GroupIndex(wheel.Requires)) < 0.99) {

                continue;

            }

            if (!looked) {

                strip = RunwayAt(body.Index, _system.WorldToBodyFixed(body.Index, vessel.CenterOfMass, time));
                looked = true;

            }

            var pose = vessel.PartPoses[p];
            var arm = vessel.Rotation * (pose.Position + pose.Rotation * VehicleDefinition.Vector(wheel.Point, "wheel point") - vessel.Mass.CenterOfMass);
            var place = vessel.CenterOfMass + arm;
            var fixedPlace = _system.WorldToBodyFixed(body.Index, place, time);
            var up = double3.Normalize(place - frame.Position);
            var deep = FloorAt(body, fixedPlace, strip) - (fixedPlace.Length() - body.Radius);

            contact.Turn += contact.Speed * deltaTime;

            if (deep <= 0) {

                continue;

            }

            var speed = vessel.Velocity + double3.Cross(vessel.AngularVelocity, arm) - frame.Velocity - double3.Cross(body.AngularVelocity, place - frame.Position);
            var stiffness = wheel.Load / (wheel.Stroke / 2);
            var share = wheel.Load / EngineDefinition.StandardGravity;
            var felt = Felt(vessel, arm, up);

            // No more of either than a coarse step can bear.
            var damping = Math.Min(2 * StrutDamping * Math.Sqrt(stiffness * share), 0.5 * felt / deltaTime);
            var stop = Math.Min(stiffness * 8, 0.5 * felt / (deltaTime * deltaTime));
            var past = Math.Max(deep - wheel.Stroke, 0);
            var load = Math.Max(stiffness * deep + past * stop - damping * double3.Dot(speed, up), 0);

            contact.Steer = Vessel.Approach(contact.Steer, wheel.SteerDeg > 0 ? Math.Clamp(vessel.Steering, -1, 1) * wheel.SteerDeg * Math.PI / 180 : 0, 0.5 * deltaTime);

            // Along the way it points over the ground, and to the right of that.
            var nose = vessel.Rotation * double3.UnitY;
            var ahead = double3.NormalizeOrZero(nose - up * double3.Dot(nose, up));

            ahead = doubleQuat.CreateFromAxisAngle(up, -contact.Steer) * ahead;

            var right = double3.Cross(ahead, up);
            var (along, across) = (double3.Dot(speed, ahead), double3.Dot(speed, right));
            var bite = Math.Max(Bite, 3 * deltaTime);
            var hold = (strip is null ? SoftRolling : Rolling) + wheel.Brake * vessel.Braked;
            var drag = Math.Clamp(along * share / bite, -hold * load, hold * load);
            var side = Math.Clamp(across * Math.Min(share, Felt(vessel, arm, right)) / bite, -Grip * load, Grip * load);
            var push = up * load - ahead * drag - right * side;

            contact.Give = Math.Min(deep, wheel.Stroke);
            contact.Load = load;
            contact.Speed += (along - contact.Speed) * Math.Min(deltaTime / SpinUp, 1);

            vessel.Force += push;
            vessel.Torque += double3.Cross(arm, push);
            vessel.WheelsDown++;

        }

    }

    // Kilograms a push one way at the end of an arm has to move, with the craft free to turn.
    private static double Felt(Vessel vessel, double3 arm, double3 way) {

        var turn = doubleQuat.Conjugate(vessel.Rotation) * double3.Cross(arm, way);

        return 1 / (1 / vessel.Mass.Mass + double3.Dot(turn, turn / vessel.Mass.Inertia.Diagonal));

    }

    // Sees a craft that is down on its wheels to its stop; whether it is.
    private bool Rolls(Vessel vessel, double3 up, double time) {

        if (vessel.WheelsDown == 0 || !vessel.Flown) {

            return false;

        }

        var speed = vessel.Environment.AirVelocity + vessel.Environment.Wind;
        var sink = -double3.Dot(speed, up);

        if (vessel.TouchTime <= 0) {

            vessel.TouchTime = time;
            vessel.SinkAtTouch = sink;
            vessel.SpeedAtTouch = vessel.Environment.AirSpeed;
            Note($"{vessel.Name} touched down.");

            if (sink > HardLanding) {

                Lose(vessel, "crashed", time);

                return true;

            }

        }

        // On its back or its side it is no longer on its wheels.
        if (double3.Dot(vessel.Rotation * double3.UnitX, up) > -0.8) {

            Lose(vessel, "crashed", time);

            return true;

        }

        if (Target(vessel) is Runway strip) {

            vessel.Guide.Offset = strip.Offset(vessel, _system, time);

        }

        if (speed.Length() < Stopped && vessel.Phase?.Next is null) {

            Anchor(vessel, time);
            End(vessel, VesselFate.Landed, "landed", time);

        }

        return true;

    }

}
