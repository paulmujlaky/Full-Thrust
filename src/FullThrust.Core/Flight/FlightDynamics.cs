using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// The physics of one vessel for one step: where it is, what its engines and controls do, and the force and torque that result.
public static class FlightDynamics {

    // How briskly attitude hold answers: natural frequency in rad/s and damping ratio.
    private const double SasFrequency = 0.6;
    private const double SasDamping = 0.9;

    private const double SteerRate = 1.0;

    private const double CrossflowDrag = 1.2;

    public static void UpdateEnvironment(Vessel vessel, CelestialSystem system, double time) {

        var position = vessel.CenterOfMass;
        var body = system.DominantBodyAt(position, time);
        var frame = system.StateAt(body.Index, time);
        var relative = position - frame.Position;
        var radius = relative.Length();
        var altitude = radius - body.Radius;
        var bodyFixed = doubleQuat.Conjugate(body.RotationAt(time)) * relative;
        var air = body.SampleAtmosphere(altitude);
        var airVelocity = vessel.Velocity - frame.Velocity - double3.Cross(body.AngularVelocity, relative);
        var speed = airVelocity.Length();

        vessel.Environment = new VesselEnvironment {

            Body = body.Index,
            Altitude = altitude,
            GroundAltitude = altitude - body.GroundHeight(bodyFixed, 4.0),
            Air = air,
            AirVelocity = airVelocity,
            AirSpeed = speed,
            Mach = air.SpeedOfSound > 0 ? speed / air.SpeedOfSound : 0,
            DynamicPressure = 0.5 * air.Density * speed * speed,
            Gravity = relative * (-body.GravitationalParameter / (radius * radius * radius)) + system.FrameAcceleration(body.Index, time),

        };

    }

    // Spools the engines, burns propellant and records each engine's thrust.
    public static void UpdateEngines(Vessel vessel, double deltaTime) {

        var vehicle = vessel.Vehicle;
        var pressure = vessel.Environment.Air.Pressure;
        var total = 0.0;

        for (var e = 0; e < vehicle.Engines.Length; e++) {

            var slot = vehicle.Engines[e];
            ref var state = ref vessel.Engines[e];

            if (!vessel.Stages[slot.Stage]) {

                state.Level = 0;
                state.Thrust = 0;

                continue;

            }

            var engine = slot.Engine;

            // Below a sliver of throttle the engine stays shut down regardless of stage arming; above it, it cannot run under its floor.
            var throttle = vessel.Controls.Throttle < 0.005 ? 0 : Math.Max(vessel.Controls.Throttle, engine.Data.MinThrottle);
            var wanted = vessel.StageLit[slot.Stage] && vessel.InMode(slot) && !state.Starved && throttle > 0;

            state.Level = Vessel.Approach(state.Level, wanted ? 1 : 0, deltaTime / Math.Max(wanted ? engine.Data.SpoolUp : engine.Data.SpoolDown, 0.05));

            var burned = state.Level * throttle * engine.MassFlow * deltaTime;

            if (burned > 0 && !(Draw(vessel, slot.Stage, engine.Data.Oxidizer, burned * engine.OxidizerShare) & Draw(vessel, slot.Stage, engine.Data.Fuel, burned * (1 - engine.OxidizerShare)))) {

                state.Starved = true;
                state.Level = 0;

            }

            state.Thrust = state.Level * throttle * engine.ThrustAt(pressure);
            total += state.Thrust;

        }

        vessel.Thrust = total;

    }

    private static bool Draw(Vessel vessel, int stage, string propellant, double amount) {

        var vehicle = vessel.Vehicle;

        foreach (var t in vehicle.Stages[stage].Tanks) {

            if (vehicle.Tanks[t].Propellant != propellant || vessel.Tanks[t] <= 0) {

                continue;

            }

            var taken = Math.Min(amount, vessel.Tanks[t]);

            vessel.Tanks[t] -= taken;
            amount -= taken;

            if (amount <= 1e-9) {

                return true;

            }

        }

        return false;

    }

    // Attitude hold and the pilot's demand, shared out between engine gimbals, cold-gas thrusters and steering surfaces.
    public static void UpdateControl(Vessel vessel, double deltaTime) {

        var vehicle = vessel.Vehicle;
        var toLocal = doubleQuat.Conjugate(vessel.Rotation);
        var center = vessel.Mass.CenterOfMass;
        var authority = double3.Zero;
        var rcs = double3.Zero;

        for (var e = 0; e < vehicle.Engines.Length; e++) {

            var slot = vehicle.Engines[e];

            if (!slot.Gimbal || vessel.Engines[e].Thrust <= 0) {

                continue;

            }

            var side = vessel.Engines[e].Thrust * Math.Sin(slot.Engine.Data.GimbalDeg * Math.PI / 180);
            var lever = Math.Abs(slot.Position.Y - center.Y);

            authority += new double3(side * lever, side * Math.Sqrt(slot.Position.X * slot.Position.X + slot.Position.Z * slot.Position.Z), side * lever);

        }

        if (vessel.Controls.Rcs) {

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (vessel.Stages[s] && vehicle.Stages[s].Data.Rcs is { } thrusters) {

                    var lever = Math.Abs(vehicle.Stages[s].Base + thrusters.Y - center.Y);

                    rcs += new double3(thrusters.Thrust * lever, thrusters.Thrust * vehicle.Stages[s].Radius, thrusters.Thrust * lever);

                }

            }

        }

        authority += rcs;

        for (var p = 0; p < vehicle.Parts.Length; p++) {

            vessel.SteerEffect[p] = SteerEffect(vessel, p, toLocal);

            var range = SteerRange(vehicle.Parts[p].Data);

            authority += new double3(Math.Abs(vessel.SteerEffect[p].X), Math.Abs(vessel.SteerEffect[p].Y), Math.Abs(vessel.SteerEffect[p].Z)) * range;

        }

        var command = vessel.Controls.Input;
        var piloting = command.LengthSquared() > 1e-4;

        if (!vessel.HasGuidance) {

            command = double3.Zero;

        } else if (vessel.Controls.Sas) {

            if (piloting) {

                vessel.SasTarget = vessel.Rotation;

            }

            // The pilot's axes are theirs; attitude hold damps the rest, and holds the heading once the pilot lets go.
            var error = piloting ? double3.Zero : toLocal * RotationVector(vessel.SasTarget * toLocal);
            var rate = toLocal * vessel.AngularVelocity;
            var wanted = vessel.Mass.Inertia.Multiply(error * (SasFrequency * SasFrequency) - rate * (2 * SasDamping * SasFrequency));
            var hold = new double3(Share(wanted.X, authority.X), Share(wanted.Y, authority.Y), Share(wanted.Z, authority.Z));

            command = new double3(Math.Abs(command.X) > 0.01 ? command.X : hold.X, Math.Abs(command.Y) > 0.01 ? command.Y : hold.Y, Math.Abs(command.Z) > 0.01 ? command.Z : hold.Z);

        }

        for (var e = 0; e < vehicle.Engines.Length; e++) {

            var slot = vehicle.Engines[e];

            if (!slot.Gimbal) {

                continue;

            }

            var limit = slot.Engine.Data.GimbalDeg * Math.PI / 180;
            var outward = double3.NormalizeOrZero(new double3(slot.Position.X, 0, slot.Position.Z));

            // Turning the thrust line about -a makes torque about +a while the engine is aft of the centre of mass; rolling tilts each engine around the ring.
            var target = (new double3(command.X, 0, command.Z) + outward * command.Y) * -limit;
            var length = target.Length();

            if (length > limit) {

                target *= limit / length;

            }

            var change = target - vessel.Engines[e].Gimbal;
            var step = slot.Engine.Data.GimbalRateDeg * Math.PI / 180 * deltaTime;
            var distance = change.Length();

            vessel.Engines[e].Gimbal += distance > step ? change * (step / distance) : change;

        }

        vessel.RcsTorque = new double3(command.X * rcs.X, command.Y * rcs.Y, command.Z * rcs.Z);

        for (var p = 0; p < vehicle.Parts.Length; p++) {

            var range = SteerRange(vehicle.Parts[p].Data);

            if (range <= 0 || !vessel.Parts[p]) {

                continue;

            }

            var effect = vessel.SteerEffect[p];
            var strength = effect.Length();
            var target = strength > 1 ? range * Math.Clamp(1.5 * double3.Dot(command, effect) / strength, -1, 1) : 0;

            vessel.Steer[p] = Vessel.Approach(vessel.Steer[p], target, SteerRate * deltaTime);

        }

    }

    private static double Share(double wanted, double available) => available > 1e-3 ? Math.Clamp(wanted / available, -1, 1) : 0;

    private static double SteerRange(PartData part) {

        foreach (var motion in part.Motions) {

            if (motion.Kind == "steer") {

                return motion.RangeDeg * Math.PI / 180;

            }

        }

        return 0;

    }

    private static double3 RotationVector(doubleQuat rotation) {

        if (rotation.W < 0) {

            rotation = new doubleQuat(-rotation.X, -rotation.Y, -rotation.Z, -rotation.W);

        }

        var axis = new double3(rotation.X, rotation.Y, rotation.Z);
        var sine = axis.Length();

        return sine < 1e-9 ? double3.Zero : axis * (2 * Math.Atan2(sine, rotation.W) / sine);

    }

    // Torque per radian of a steering surface's deflection in the present airflow, in the vehicle frame; zero when it cannot steer.
    private static double3 SteerEffect(Vessel vessel, int part, doubleQuat toLocal) {

        var data = vessel.Vehicle.Parts[part].Data;

        if (!vessel.Parts[part] || data.Surface is null || vessel.Environment.Air.Density < 1e-6) {

            return double3.Zero;

        }

        foreach (var motion in data.Motions) {

            if (motion.Kind != "steer") {

                continue;

            }

            if (vessel.GroupDeployed(vessel.Vehicle.GroupIndex(motion.Requires)) < 0.99) {

                return double3.Zero;

            }

            const double Probe = 0.05;

            var axis = vessel.PartPoses[part].Rotation * double3.Normalize(VehicleDefinition.Vector(motion.Axis, "axis"));
            var forward = Plate(vessel, part, toLocal, doubleQuat.CreateFromAxisAngle(axis, Probe), out var arm);
            var back = Plate(vessel, part, toLocal, doubleQuat.CreateFromAxisAngle(axis, -Probe), out _);

            return double3.Cross(arm, forward - back) / (2 * Probe);

        }

        return double3.Zero;

    }

    // Force on a part's plate in the vehicle frame, with its normal turned by `tilt`; `arm` runs from the centre of mass to the plate.
    private static double3 Plate(Vessel vessel, int part, doubleQuat toLocal, doubleQuat tilt, out double3 arm) {

        var surface = vessel.Vehicle.Parts[part].Data.Surface!;
        var pose = vessel.PartPoses[part];
        var normal = tilt * (pose.Rotation * double3.Normalize(VehicleDefinition.Vector(surface.Normal, "normal")));

        arm = pose.Position + pose.Rotation * VehicleDefinition.Vector(surface.Center, "center") - vessel.Mass.CenterOfMass;

        var flow = toLocal * vessel.Environment.AirVelocity + double3.Cross(toLocal * vessel.AngularVelocity, arm);
        var speed = flow.Length();

        if (speed < 0.1) {

            return double3.Zero;

        }

        // Lift-curve slope while the flow is attached, a flat plate's drag once broadside.
        var sine = double3.Dot(flow, normal) / speed;
        var attached = 1 - sine * sine;
        var coefficient = sine * (surface.Slope * Math.Sqrt(attached) * attached + CrossflowDrag * (1 - attached));

        return normal * (-0.5 * vessel.Environment.Air.Density * speed * speed * surface.Area * coefficient * vessel.GroupDeployed(vessel.Vehicle.GroupIndex(surface.Requires)));

    }

    // Net force and the torque about the centre of mass, both in world axes.
    public static void Accumulate(Vessel vessel, out double3 force, out double3 torque) {

        var vehicle = vessel.Vehicle;
        var center = vessel.Mass.CenterOfMass;
        var local = double3.Zero;
        var turning = vessel.RcsTorque;

        for (var e = 0; e < vehicle.Engines.Length; e++) {

            var thrust = vessel.Engines[e].Thrust;

            if (thrust <= 0) {

                continue;

            }

            var push = double3.Normalize(double3.UnitY + double3.Cross(vessel.Engines[e].Gimbal, double3.UnitY)) * thrust;

            local += push;
            turning += double3.Cross(vehicle.Engines[e].Position - center, push);

        }

        if (vessel.Environment.Air.Density > 1e-7) {

            Aerodynamics(vessel, ref local, ref turning);

        }

        force = vessel.Rotation * local + vessel.Environment.Gravity * vessel.Mass.Mass;
        torque = vessel.Rotation * turning;

    }

    private static void Aerodynamics(Vessel vessel, ref double3 force, ref double3 torque) {

        var vehicle = vessel.Vehicle;
        var density = vessel.Environment.Air.Density;
        var toLocal = doubleQuat.Conjugate(vessel.Rotation);
        var center = vessel.Mass.CenterOfMass;
        var flow = toLocal * vessel.Environment.AirVelocity;
        var spin = toLocal * vessel.AngularVelocity;

        for (var p = 0; p < vehicle.Parts.Length; p++) {

            if (vessel.Parts[p] && vehicle.Parts[p].Data.Surface is not null) {

                var push = Plate(vessel, p, toLocal, doubleQuat.Identity, out var arm);

                force += push;
                torque += double3.Cross(arm, push);

            }

        }

        var bottom = vessel.LowestStage;
        var top = vessel.HighestStage;
        var speed = flow.Length();

        if (bottom < 0 || speed < 0.1) {

            return;

        }

        var radius = 0.0;

        for (var s = bottom; s <= top; s++) {

            if (!vessel.Stages[s]) {

                continue;

            }

            var stage = vehicle.Stages[s];

            radius = Math.Max(radius, stage.Radius);

            // Broadside drag on each length of the body, with the air's speed where that length is, so tumbling is damped.
            var middle = new double3(0, stage.Base + stage.Data.Length * 0.5, 0);
            var there = flow + double3.Cross(spin, middle - center);
            var across = new double3(there.X, 0, there.Z);
            var push = across * (-0.5 * density * CrossflowDrag * stage.Data.Diameter * stage.Data.Length * across.Length());

            force += push;
            torque += double3.Cross(middle - center, push);

        }

        var direction = flow / speed;
        var area = Math.PI * radius * radius;
        var pressure = 0.5 * density * speed * speed;
        // `flow` is the vessel's own velocity through the air, so +Y is nose first.
        var noseFirst = direction.Y > 0;
        var fineness = noseFirst ? vehicle.Stages[top].Data.NoseFineness : 0;

        force += double3.UnitY * (-pressure * area * AxialDrag(vessel.Environment.Mach, fineness) * direction.Y * Math.Abs(direction.Y));

        // Slender-body lift acts on whichever end leads.
        var lead = new double3(0, noseFirst ? vehicle.Stages[top].Top - radius : vehicle.Stages[bottom].Base + radius, 0);
        var lift = new double3(direction.X, 0, direction.Z) * (-pressure * area * 2 * Math.Abs(direction.Y));

        force += lift;
        torque += double3.Cross(lead - center, lift);

    }

    // Drag coefficient on the frontal area: flat below Mach 0.8, a transonic peak, then a slow fall. A blunt end triples it.
    public static double AxialDrag(double mach, double fineness) {

        var slender = mach < 0.8 ? 0.30
            : mach < 1.2 ? 0.30 + (mach - 0.8) * 0.5
            : mach < 5 ? 0.50 - (mach - 1.2) * 0.066
            : 0.25;

        var blunt = 1 - Math.Clamp(fineness, 0, 1);

        return slender * (1 + 2 * blunt * blunt);

    }

}
