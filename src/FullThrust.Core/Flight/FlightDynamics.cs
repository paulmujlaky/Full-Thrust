using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// The physics of one vessel for one step: where it is, what its engines and controls do, and the force and torque that result.
public static class FlightDynamics {

    // How briskly attitude hold answers: natural frequency in rad/s and damping ratio.
    public const double SasFrequency = 0.6;
    public const double SasDamping = 0.9;

    // Radians a second a vessel may drift at while nothing hangs on where it points.
    private const double SlackRate = 0.003;

    private const double SteerRate = 1.0;

    private const double CrossflowDrag = 1.2;

    // Of a heat shield pressed on aslant: what the push along it comes to, against 2 for a slender nose.
    private const double ShieldLift = 0.15;

    private const int BodySlices = 12;

    // Dynamic pressures at which a falling stage takes up its flaps, and at which its attitude hold starts following the flow.
    private const double GlideOnset = 50;
    private const double GlidePressure = 500;

    // Share of a turn that the gimbals may miss it by before thrusters step in.
    private const double GimbalSlack = 0.1;

    // Turn rate a full stick asks for in a glide.
    private const double GlideRate = 0.15;

    private const double MixtureTrim = 0.02;

    // Gas striking a stage's end hard enough to make it glow, in pascals, and how fast the metal follows.
    private const double GlowFlux = 120_000;
    private const double HeatSeconds = 1.5;
    private const double CoolSeconds = 7;

    // Ice forms on cold tanks in thick, still air and leaves at these rates per second; stripping is per 10 kPa of dynamic pressure.
    private const double FrostPressure = 50_000;
    private const double FrostSpeed = 60;
    private const double FrostSeconds = 600;
    private const double ShakeRate = 0.004;
    private const double StripRate = 0.002;
    private const double SublimationRate = 0.0008;

    // A full tank keeps its skin cold and loses ice at this share of the rate of an empty one.
    private const double FullTankLoss = 0.3;

    public static void UpdateEnvironment(Vessel vessel, CelestialSystem system, double time, double3 wind = default) {

        var position = vessel.CenterOfMass;
        var body = system.DominantBodyAt(position, time);
        var frame = system.StateAt(body.Index, time);
        var relative = position - frame.Position;
        var radius = relative.Length();
        var altitude = radius - body.Radius;
        var bodyFixed = doubleQuat.Conjugate(body.RotationAt(time)) * relative;
        var air = body.SampleAtmosphere(altitude);
        var airVelocity = vessel.Velocity - frame.Velocity - double3.Cross(body.AngularVelocity, relative) - wind;
        var speed = airVelocity.Length();

        vessel.Environment = new VesselEnvironment {

            Body = body.Index,
            Altitude = altitude,
            GroundAltitude = altitude - body.GroundHeight(bodyFixed, 4.0),
            Air = air,
            AirVelocity = airVelocity,
            Wind = wind,
            AirSpeed = speed,
            Mach = air.SpeedOfSound > 0 ? speed / air.SpeedOfSound : 0,
            DynamicPressure = 0.5 * air.Density * speed * speed,
            Gravity = Orbits.SpacePath.Gravity(system, position, time),

        };

        vessel.Peak = Math.Max(vessel.Peak, altitude);

    }

    // Starts, throttles and stops the engines, burns propellant and records each engine's thrust.
    // Share of its thrust an engine loses as it burns through.
    private const double EatenLoss = 0.3;

    public static void UpdateEngines(Vessel vessel, double deltaTime) {

        var vehicle = vessel.Vehicle;
        var pressure = vessel.Environment.Air.Pressure;
        var total = 0.0;

        for (var e = 0; e < vehicle.Engines.Length; e++) {

            var slot = vehicle.Engines[e];
            ref var state = ref vessel.Engines[e];

            if (!vessel.Stages[slot.Stage]) {

                state = default;

                continue;

            }

            var engine = slot.Engine;

            // Below a sliver of throttle the engine stays shut down regardless of stage arming; above it, it cannot run under its floor.
            var throttle = vessel.Controls.Throttle < 0.005 ? 0 : Math.Max(vessel.Controls.Throttle * vessel.StageThrottle[slot.Stage], engine.Data.MinThrottle);
            var wanted = vessel.StageLit[slot.Stage] && vessel.EngineOn[e] && !state.Failed && !state.Starved && throttle > 0 && (vessel.Settle <= 0 || state.Phase != EnginePhase.Off);

            if (engine.Solid) {

                throttle = Grain(vessel, slot);
                wanted |= state.Phase is EnginePhase.Starting or EnginePhase.Running && !state.Starved;

            }

            if (wanted && state.Level <= 0 && !Fed(vessel, slot.Stage, engine.Data)) {

                state.Starved = true;
                wanted = false;

            }

            EngineCycle.Step(ref state, slot, wanted, throttle, deltaTime);

            var burned = state.Level * state.Throttle * engine.MassFlow * deltaTime;

            var share = burned > 0 ? OxidizerShare(vessel, slot.Stage, engine) : 0;

            if (burned > 0 && !(Draw(vessel, slot.Stage, engine.Data.Oxidizer, burned * share) & Draw(vessel, slot.Stage, engine.Data.Fuel, burned * (1 - share)))) {

                state.Starved = true;

            }

            state.Thrust = state.Level * state.Throttle * engine.ThrustAt(pressure) * (1 - EatenLoss * state.Copper);
            total += state.Thrust;

        }

        vessel.Thrust = total;

        if (vessel.Motor is not null) {

            vessel.MotorClock += deltaTime;

        }

    }

    // A part's own motor gives it its push over the burn. It leaves straight ahead, and only as it comes clear turns aside.
    private static void Drive(Vessel vessel, MotorSlot motor, ref double3 force, ref double3 torque) {

        var data = vessel.Vehicle.Parts[vessel.MotorPart].Data;
        var turn = VehicleDefinition.AboutAxis(motor.Slot.Azimuth);
        var push = VehicleDefinition.Vector(data.Push, "push") * (motor.Level(vessel.MotorClock) / motor.Seconds);
        var spin = VehicleDefinition.Vector(data.SpinDeg, "spinDeg") * (Math.PI / 180 * motor.Level(vessel.MotorClock) / motor.Seconds);
        var clear = 2 * vessel.MotorClock / motor.Ends;

        force += turn * new double3(push.X * clear, push.Y, push.Z * clear) * vessel.Mass.Mass;
        torque += turn * spin * clear * vessel.Mass.Inertia.Diagonal;

    }

    // Share of full thrust a solid motor's grain makes by now; 1 for engines that throttle.
    public static double Grain(Vessel vessel, EngineSlot slot) {

        if (!slot.Engine.Solid) {

            return 1;

        }

        var left = 0.0;
        var full = 0.0;

        foreach (var t in vessel.Vehicle.Stages[slot.Stage].Sources) {

            var tank = vessel.Vehicle.Tanks[t];
            var own = tank.Propellant == slot.Engine.Data.Oxidizer || tank.Propellant == slot.Engine.Data.Fuel;

            left += own ? vessel.Tanks[t] : 0;
            full += own ? tank.Capacity : 0;

        }

        return slot.Engine.GrainAt(1 - left / Math.Max(full, 1));

    }

    // Whether anything is left to start an engine on.
    private static bool Fed(Vessel vessel, int stage, EngineData engine) {

        var oxidizer = false;
        var fuel = false;

        foreach (var t in vessel.Vehicle.Stages[stage].Sources) {

            var tank = vessel.Vehicle.Tanks[t];
            var open = vessel.Tanks[t] > 0 && (!tank.Reserve || vessel.ReserveOpen[stage]);

            oxidizer |= open && tank.Propellant == engine.Oxidizer;
            fuel |= open && tank.Propellant == engine.Fuel;

        }

        return oxidizer && fuel;

    }

    // Engines trim their mixture a little so both tanks run dry together.
    private static double OxidizerShare(Vessel vessel, int stage, EngineDefinition engine) {

        var oxidizer = 0.0;
        var fuel = 0.0;

        foreach (var t in vessel.Vehicle.Stages[stage].Sources) {

            var tank = vessel.Vehicle.Tanks[t];

            if (tank.Reserve && !vessel.ReserveOpen[stage]) {

                continue;

            }

            oxidizer += tank.Propellant == engine.Data.Oxidizer ? vessel.Tanks[t] : 0;
            fuel += tank.Propellant == engine.Data.Fuel ? vessel.Tanks[t] : 0;

        }

        var share = engine.OxidizerShare;

        return oxidizer + fuel > 0 ? Math.Clamp(oxidizer / (oxidizer + fuel), share - MixtureTrim, share + MixtureTrim) : share;

    }

    private static bool Draw(Vessel vessel, int stage, string propellant, double amount) {

        var vehicle = vessel.Vehicle;

        foreach (var t in vehicle.Stages[stage].Sources) {

            if (vehicle.Tanks[t].Propellant != propellant || vessel.Tanks[t] <= 0 || (vehicle.Tanks[t].Reserve && !vessel.ReserveOpen[stage])) {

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

    // Switches a lone stage's flaps on as it starts falling through air, and off once it no longer is; in between the pilot may override.
    public static void UpdateGlide(Vessel vessel) {

        var stage = vessel.LowestStage;

        if (stage >= 0 && vessel.Winged) {

            vessel.Gliding = vessel.Situation == VesselSituation.Flying && vessel.Environment.DynamicPressure > (vessel.Gliding ? 0.5 : 1) * GlideOnset;

            return;

        }

        if (stage < 0 || stage != vessel.HighestStage || vessel.Vehicle.GroupIndex(vessel.Vehicle.Stages[stage].Data.GlideGroup) is not (>= 0 and var group)) {

            return;

        }

        var environment = vessel.Environment;
        var gliding = double3.Dot(environment.AirVelocity, environment.Gravity) > 0 && environment.DynamicPressure > (vessel.Gliding ? 0.5 : 1) * GlideOnset;

        if (gliding != vessel.Gliding) {

            vessel.Gliding = gliding;
            vessel.GroupTarget[group] = gliding ? 1 : 0;

        }

    }

    // Attitude hold and the pilot's demand, shared out between engine gimbals, cold-gas thrusters and steering surfaces.
    public static void UpdateControl(Vessel vessel, double deltaTime) {

        var vehicle = vessel.Vehicle;
        var toLocal = doubleQuat.Conjugate(vessel.Rotation);
        var center = vessel.Mass.CenterOfMass;
        var middle = GimbalMiddle(vessel);
        var made = double3.Zero;
        var gimbals = double3.Zero;
        var surfaces = double3.Zero;

        for (var e = 0; e < vehicle.Engines.Length; e++) {

            var slot = vehicle.Engines[e];

            if (!slot.Gimbal || vessel.Engines[e].Thrust <= 0) {

                continue;

            }

            var side = vessel.Engines[e].Thrust * Math.Sin(slot.Engine.Data.GimbalDeg * Math.PI / 180);
            var lever = Math.Abs(slot.Position.Y - center.Y);

            gimbals += new double3(side * lever, side * Aside(slot.Position - middle).Length(), side * lever);

        }

        gimbals += double3.One * (vessel.LowestStage >= 0 ? vehicle.Stages[vessel.LowestStage].Data.Gyro : 0);

        for (var p = 0; p < vehicle.Parts.Length; p++) {

            vessel.SteerEffect[p] = SteerEffect(vessel, p, toLocal);
            surfaces += new double3(Math.Abs(vessel.SteerEffect[p].X), Math.Abs(vessel.SteerEffect[p].Y), Math.Abs(vessel.SteerEffect[p].Z)) * vehicle.Parts[p].SteerRange;

        }

        var steady = gimbals + surfaces;
        var rcs = Thrusters.Authority(vessel);
        var command = vessel.Controls.Input;
        var turn = new double3(command.X * Math.Max(steady.X, rcs.X), command.Y * Math.Max(steady.Y, rcs.Y), command.Z * Math.Max(steady.Z, rcs.Z));
        var piloting = command.LengthSquared() > 1e-4;

        if (!vessel.HasGuidance) {

            command = double3.Zero;
            turn = double3.Zero;

        } else if (vessel.Adrift && !piloting) {

            vessel.SasTarget = vessel.Rotation;

        } else if (vessel.Controls.Sas) {

            vessel.Adrift = false;

            var gliding = vessel.Gliding && vessel.Thrust <= 0;
            var winged = gliding && vessel.Winged && !vessel.Guide.Engaged;

            vessel.Swing = vessel.Guide.Engaged ? vessel.Swing : double3.Zero;
            vessel.Guide.Glide.Handed &= winged;

            if (winged) {

                Guidance.GlideStick.Fly(vessel, deltaTime);

            } else if (piloting) {

                vessel.SasTarget = vessel.Rotation;

            } else if (gliding && vessel.Environment.DynamicPressure > GlidePressure && vessel.Heading != double3.Zero) {

                // Falling through air, the angle to the flow is what is held, not the one to the stars.
                vessel.SasTarget = doubleQuat.Normalize(Space.SpaceMath.FromTo(vessel.Heading, double3.Normalize(vessel.Environment.AirVelocity)) * vessel.SasTarget);

            }

            // The pilot's axes are theirs; attitude hold damps the rest, and holds the heading once the pilot lets go. In a glide the stick asks for a turn rate instead.
            var error = piloting && !winged ? double3.Zero : toLocal * RotationVector(vessel.SasTarget * toLocal);
            var rate = toLocal * (vessel.AngularVelocity - vessel.Swing) - (gliding && !winged ? command * GlideRate : double3.Zero);
            var frequency = vessel.Stiffness > 0 ? vessel.Stiffness : SasFrequency;

            // A long turn settles at the rate where its pull and the damping balance; on thrusters alone it is a slow one.
            var limit = vessel.TurnLimit > 0 ? vessel.TurnLimit : double.MaxValue;
            var furthest = (steady.X < rcs.X && steady.Z < rcs.Z ? Math.Min(limit, Thrusters.TurnRate(vessel, rcs)) : limit) * 2 * SasDamping / frequency;
            var size = error.Length();

            if (size > furthest) {

                error *= furthest / size;

            }

            var wanted = vessel.Mass.Inertia.Multiply(error * (frequency * frequency) - rate * (2 * SasDamping * frequency)) - TrimTorque(vessel);

            if (vessel.Loose && !piloting && rate.Length() < SlackRate) {

                wanted = double3.Zero;

            }

            var hold = new double3(Share(wanted.X, steady.X), Share(wanted.Y, steady.Y), Share(wanted.Z, steady.Z));

            double Pick(double stick, double pilot, double held) => !gliding && Math.Abs(stick) > 0.01 ? pilot : held;

            turn = new double3(Pick(command.X, turn.X, wanted.X), Pick(command.Y, turn.Y, wanted.Y), Pick(command.Z, turn.Z, wanted.Z));
            command = new double3(Pick(command.X, command.X, hold.X), Pick(command.Y, command.Y, hold.Y), Pick(command.Z, command.Z, hold.Z));

        } else {

            vessel.Adrift = false;

        }

        vessel.Heading = vessel.Environment.AirSpeed > 1 ? vessel.Environment.AirVelocity / vessel.Environment.AirSpeed : double3.Zero;

        // Pushed from aside, every engine leans its own way.
        Span<double3> leans = stackalloc double3[vehicle.Lopsided ? vehicle.Engines.Length : 0];

        if (vehicle.Lopsided) {

            Lean(vessel, new double3(command.X * gimbals.X, command.Y * gimbals.Y, command.Z * gimbals.Z), leans);

        }

        for (var e = 0; e < vehicle.Engines.Length; e++) {

            var slot = vehicle.Engines[e];

            if (!slot.Gimbal) {

                continue;

            }

            var limit = slot.Engine.Data.GimbalDeg * Math.PI / 180;
            var outward = double3.NormalizeOrZero(Aside(slot.Position - middle));

            // Turning the thrust line about -a makes torque about +a while the engine is aft of the centre of mass; rolling tilts each engine around the ring.
            var target = vehicle.Lopsided ? leans[e] : (new double3(command.X, 0, command.Z) + outward * command.Y) * -limit;
            var length = target.Length();

            if (length > limit) {

                target *= limit / length;

            }

            var change = target - vessel.Engines[e].Gimbal;
            var step = slot.Engine.Data.GimbalRateDeg * Math.PI / 180 * deltaTime;
            var distance = change.Length();

            vessel.Engines[e].Gimbal += distance > step ? change * (step / distance) : change;
            made += double3.Cross(slot.Position - center, (slot.Push(target) - slot.Axis) * vessel.Engines[e].Thrust);

        }

        // The thrusters make up whatever the gimbals and surfaces fall short of.
        var asked = new double3(command.X * surfaces.X, command.Y * surfaces.Y, command.Z * surfaces.Z);
        var swung = new double3(command.X * gimbals.X, command.Y * gimbals.Y, command.Z * gimbals.Z);
        var missing = turn - swung - SteerSurfaces(vessel, asked, deltaTime);
        var stray = swung - made;

        if (vessel.LowestStage >= 0 && vehicle.Stages[vessel.LowestStage].Data.Gyro > 0) {

            vessel.GyroTorque = swung;
            stray = double3.Zero;

        }

        // Few engines cannot turn one axis without stirring another; many come close enough to what was asked.
        missing += new double3(Beyond(stray.X, GimbalSlack * Math.Abs(turn.X)), Beyond(stray.Y, GimbalSlack * Math.Abs(turn.Y)), Beyond(stray.Z, GimbalSlack * Math.Abs(turn.Z)));

        Thrusters.Update(vessel, missing, rcs, deltaTime);

    }

    // Where the engines that push and swing stand on average. They roll the hull by leaning opposite ways round it; one alone would only throw the tail aside.
    private static double3 GimbalMiddle(Vessel vessel) {

        var middle = double3.Zero;
        var count = 0;

        for (var e = 0; e < vessel.Engines.Length; e++) {

            if (vessel.Vehicle.Engines[e].Gimbal && vessel.Engines[e].Thrust > 0) {

                middle += vessel.Vehicle.Engines[e].Position;
                count++;

            }

        }

        return middle / Math.Max(count, 1);

    }

    private static double3 Aside(double3 vector) => new(vector.X, 0, vector.Z);

    // What is left of a value past a limit either way.
    private static double Beyond(double value, double limit) => Math.CopySign(Math.Max(Math.Abs(value) - limit, 0), value);

    // The least lean of all engines together for a torque about the centre of mass, each as a small rotation within its limit.
    private static void Lean(Vessel vessel, double3 torque, Span<double3> leans) {

        var engines = vessel.Vehicle.Engines;
        var center = vessel.Mass.CenterOfMass;
        var x = double3.Zero;
        var y = double3.Zero;
        var z = double3.Zero;

        double3 Effect(int e, double3 about) => double3.Cross(engines[e].Position - center, double3.Cross(about, engines[e].Axis)) * vessel.Engines[e].Thrust;

        for (var e = 0; e < engines.Length; e++) {

            if (!engines[e].Gimbal || vessel.Engines[e].Thrust <= 0) {

                continue;

            }

            var limit = engines[e].Engine.Data.GimbalDeg * Math.PI / 180;

            foreach (var about in (ReadOnlySpan<double3>)[double3.UnitX, double3.UnitZ]) {

                var effect = Effect(e, about);
                var weighted = effect * (limit * limit);

                x += weighted * effect.X;
                y += weighted * effect.Y;
                z += weighted * effect.Z;

            }

        }

        var ease = 1 + 1e-5 * (x.X + y.Y + z.Z);

        x.X += ease;
        y.Y += ease;
        z.Z += ease;

        var volume = double3.Dot(x, double3.Cross(y, z));
        var share = new double3(double3.Dot(torque, double3.Cross(y, z)), double3.Dot(x, double3.Cross(torque, z)), double3.Dot(x, double3.Cross(y, torque))) / volume;

        for (var e = 0; e < engines.Length; e++) {

            if (!engines[e].Gimbal || vessel.Engines[e].Thrust <= 0) {

                continue;

            }

            var limit = engines[e].Engine.Data.GimbalDeg * Math.PI / 180;

            leans[e] = new double3(double3.Dot(share, Effect(e, double3.UnitX)), 0, double3.Dot(share, Effect(e, double3.UnitZ))) * (limit * limit);

        }

    }

    // The least deflection of all surfaces together for a torque, so no axis leaks into another; returns the torque they make.
    private static double3 SteerSurfaces(Vessel vessel, double3 torque, double deltaTime) {

        var parts = vessel.Vehicle.Parts;
        var x = double3.Zero;
        var y = double3.Zero;
        var z = double3.Zero;

        for (var p = 0; p < parts.Length; p++) {

            var effect = vessel.SteerEffect[p];
            var weighted = effect * (parts[p].SteerRange * parts[p].SteerRange);

            x += weighted * effect.X;
            y += weighted * effect.Y;
            z += weighted * effect.Z;

        }

        // Keeps the solution finite about axes the surfaces cannot turn.
        var ease = 1 + 1e-4 * (x.X + y.Y + z.Z);

        x.X += ease;
        y.Y += ease;
        z.Z += ease;

        var volume = double3.Dot(x, double3.Cross(y, z));
        var share = new double3(double3.Dot(torque, double3.Cross(y, z)), double3.Dot(x, double3.Cross(torque, z)), double3.Dot(x, double3.Cross(y, torque))) / volume;
        var excess = 1.0;
        var made = double3.Zero;

        for (var p = 0; p < parts.Length; p++) {

            excess = Math.Max(excess, Math.Abs(double3.Dot(share, vessel.SteerEffect[p])) * parts[p].SteerRange);

        }

        for (var p = 0; p < parts.Length; p++) {

            var range = parts[p].SteerRange;

            if (range <= 0 || !vessel.Parts[p]) {

                continue;

            }

            var turn = range * range * double3.Dot(share, vessel.SteerEffect[p]) / excess;

            made += vessel.SteerEffect[p] * turn;
            vessel.Steer[p] = Vessel.Approach(vessel.Steer[p], SteerNeutral(vessel, p) + turn, SteerRate * deltaTime);

        }

        return made;

    }

    // What the air and any lopsided thrust do to the vessel with everything at neutral, which attitude hold trims out.
    private static double3 TrimTorque(Vessel vessel) {

        var force = double3.Zero;
        var torque = double3.Zero;

        for (var e = 0; e < vessel.Engines.Length; e++) {

            torque += double3.Cross(vessel.Vehicle.Engines[e].Position - vessel.Mass.CenterOfMass, vessel.Vehicle.Engines[e].Axis * vessel.Engines[e].Thrust);

        }

        if (vessel.Environment.Air.Density < 1e-7) {

            return torque;

        }

        Aerodynamics(vessel, ref force, ref torque);

        for (var p = 0; p < vessel.Parts.Length; p++) {

            torque -= vessel.SteerEffect[p] * (vessel.Steer[p] - SteerNeutral(vessel, p));

        }

        return torque;

    }

    private static double Share(double wanted, double available) => available > 1e-3 ? Math.Clamp(wanted / available, -1, 1) : 0;

    private static double SteerNeutral(Vessel vessel, int part) {

        return vessel.Vehicle.Parts[part].Steer is { } motion && vessel.GroupDeployed(vessel.Vehicle.GroupIndex(motion.Requires)) >= 0.99 ? motion.NeutralDeg * Math.PI / 180 : 0;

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

            var push = SteerForce(vessel, part, toLocal * vessel.Environment.AirVelocity, toLocal * vessel.AngularVelocity, vessel.Environment.Air.Density, out var arm);

            return double3.Cross(arm, push);

        }

        return double3.Zero;

    }

    // Force per radian of a steering surface's deflection in a flow.
    private static double3 SteerForce(Vessel vessel, int part, double3 flow, double3 spin, double density, out double3 arm) {

        const double Probe = 0.05;

        var axis = vessel.SteerAxis[part];
        var forward = Plate(vessel, part, flow, spin, density, doubleQuat.CreateFromAxisAngle(axis, Probe), out arm);
        var back = Plate(vessel, part, flow, spin, density, doubleQuat.CreateFromAxisAngle(axis, -Probe), out _);

        return (forward - back) / (2 * Probe);

    }

    // As AirForce, once the surfaces and the engines have swung to hold the vessel at that angle to the flow. The surfaces take their share of the turning, each by what it can do; the engines push `lever` metres under the centre of mass.
    public static double3 TrimmedForce(Vessel vessel, double3 airVelocity, double density, double mach, double share, double lever) {

        var force = double3.Zero;
        var torque = double3.Zero;

        Aerodynamics(vessel, airVelocity, double3.Zero, density, mach, ref force, ref torque);
        torque.Y = 0;

        var size = torque.Length();

        if (size < 1e-6) {

            return force;

        }

        var way = torque / size;
        var able = 0.0;
        var most = 0.0;

        for (var p = 0; p < vessel.Parts.Length; p++) {

            if (vessel.SteerEffect[p] == double3.Zero) {

                continue;

            }

            var push = SteerForce(vessel, p, airVelocity, double3.Zero, density, out var arm);
            var turn = double3.Dot(double3.Cross(arm, push), way);

            able += turn * turn;
            most += Math.Abs(turn) * vessel.Vehicle.Parts[p].SteerRange;

        }

        var taken = Math.Min(size * share, most);

        for (var p = 0; p < vessel.Parts.Length && able > 0; p++) {

            if (vessel.SteerEffect[p] == double3.Zero) {

                continue;

            }

            var push = SteerForce(vessel, p, airVelocity, double3.Zero, density, out var arm);

            force -= push * (double3.Dot(double3.Cross(arm, push), way) * taken / able);

        }

        if (lever > 0) {

            force += double3.Cross(way, double3.UnitY) * ((size - taken) / lever);

        }

        return force;

    }

    // Force on a part's plate in the vehicle frame, with its normal turned by `tilt`; `arm` runs from the centre of mass to the plate.
    private static double3 Plate(Vessel vessel, int part, double3 airVelocity, double3 spin, double density, doubleQuat tilt, out double3 arm) {

        var surface = vessel.Vehicle.Parts[part].Data.Surface!;
        var pose = vessel.PartPoses[part];
        var normal = tilt * (pose.Rotation * double3.Normalize(VehicleDefinition.Vector(surface.Normal, "normal")));

        arm = pose.Position + pose.Rotation * VehicleDefinition.Vector(surface.Center, "center") - vessel.Mass.CenterOfMass;

        var flow = airVelocity + double3.Cross(spin, arm);
        var speed = flow.Length();

        if (speed < 0.1) {

            return double3.Zero;

        }

        // Lift-curve slope while the flow is attached, a flat plate's drag once broadside.
        var sine = double3.Dot(flow, normal) / speed;
        var attached = Math.Max(1 - sine * sine, 0);
        var coefficient = sine * (surface.Slope * Math.Sqrt(attached) * attached + CrossflowDrag * (1 - attached));

        return normal * (-0.5 * density * speed * speed * surface.Area * coefficient * vessel.GroupDeployed(vessel.Vehicle.GroupIndex(surface.Requires)) * (1 - vessel.PartHeat[part].Burn));

    }

    // Net force and the torque about the centre of mass, both in world axes.
    public static void Accumulate(Vessel vessel, out double3 force, out double3 torque) {

        var vehicle = vessel.Vehicle;
        var center = vessel.Mass.CenterOfMass;
        var local = vessel.RcsForce;
        var turning = vessel.RcsTorque + vessel.GyroTorque;

        vessel.GyroTorque = double3.Zero;

        for (var e = 0; e < vehicle.Engines.Length; e++) {

            var thrust = vessel.Engines[e].Thrust;

            if (thrust <= 0) {

                continue;

            }

            var push = vehicle.Engines[e].Push(vessel.Engines[e].Gimbal) * thrust;

            local += push;
            turning += double3.Cross(vehicle.Engines[e].Position - center, push);

        }

        if (vessel.Motor is { } motor) {

            Drive(vessel, motor, ref local, ref turning);

        }

        if (vessel.Environment.Air.Density > 1e-7) {

            Aerodynamics(vessel, ref local, ref turning);

        }

        force = vessel.Rotation * local + vessel.Environment.Gravity * vessel.Mass.Mass;
        torque = vessel.Rotation * turning;

        Parachutes.Pull(vessel, ref force, ref torque);
        vessel.Load = (force / vessel.Mass.Mass - vessel.Environment.Gravity).Length();

    }

    private static void Aerodynamics(Vessel vessel, ref double3 force, ref double3 torque) {

        var toLocal = doubleQuat.Conjugate(vessel.Rotation);

        Aerodynamics(vessel, toLocal * vessel.Environment.AirVelocity, toLocal * vessel.AngularVelocity, vessel.Environment.Air.Density, vessel.Environment.Mach, ref force, ref torque);

    }

    // Force in the vehicle frame on the vessel as it is now, were the air to pass it with this velocity.
    public static double3 AirForce(Vessel vessel, double3 airVelocity, double density, double mach) {

        var force = double3.Zero;
        var torque = double3.Zero;

        Aerodynamics(vessel, airVelocity, double3.Zero, density, mach, ref force, ref torque);

        return force;

    }

    private static void Aerodynamics(Vessel vessel, double3 flow, double3 spin, double density, double mach, ref double3 force, ref double3 torque) {

        var vehicle = vessel.Vehicle;
        var center = vessel.Mass.CenterOfMass;

        for (var p = 0; p < vehicle.Parts.Length; p++) {

            if (vessel.Parts[p] && vehicle.Parts[p].Data.Surface is not null) {

                var push = Plate(vessel, p, flow, spin, density, doubleQuat.Identity, out var arm);

                if (vehicle.Parts[p].Data.Surface!.Flap) {

                    push -= Plate(vessel, p, flow, spin, density, doubleQuat.CreateFromAxisAngle(vessel.SteerAxis[p], -vessel.Steer[p]), out _);

                }

                push -= flow * (0.5 * density * flow.Length() * vehicle.Parts[p].Data.Surface!.Area * vehicle.Parts[p].Data.Surface!.Drag * vessel.GroupDeployed(vehicle.GroupIndex(vehicle.Parts[p].Data.Surface!.Requires)));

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

        if (vehicle.Stages[top].Data.Wing is not null) {

            Wings.Push(vessel, vehicle.Stages[top], flow, spin, density, mach, ref force, ref torque);
            top--;

            while (top >= 0 && !vessel.Stages[top]) {

                top--;

            }

            if (top < 0) {

                return;

            }

        }

        var radius = 0.0;

        for (var s = 0; s <= top; s++) {

            if (!vessel.Stages[s]) {

                continue;

            }

            var stage = vehicle.Stages[s];

            if (vessel.Aside(s)) {

                Ends(stage, stage.Top, stage.Data.NoseLength, stage.Data.NoseFineness, stage.Radius, ref force, ref torque);

            } else {

                radius = Math.Max(radius, stage.Radius);

            }

            var slice = stage.Data.Length / BodySlices;

            // Broadside drag on each slice of the body, with the air's speed where that slice is, so tumbling is damped.
            for (var i = 0; i < BodySlices; i++) {

                Broadside(stage.Axis + new double3(0, stage.Base + slice * (i + 0.5), 0), stage.WidthAt(stage.Base + slice * (i + 0.5)) * slice, ref force, ref torque);

            }

        }

        var last = vehicle.Stages[top];

        if (vessel.Crown is { } crown) {

            radius = Math.Max(radius, crown.Radius);

            Broadside(last.Axis + new double3(0, crown.Foot + crown.Length * 0.45, 0), crown.Radius * 1.7 * crown.Length, ref force, ref torque);
            Ends(vehicle.Stages[bottom], crown.Top, crown.NoseLength, crown.NoseFineness, radius, ref force, ref torque);

        } else {

            Ends(vehicle.Stages[bottom], last.Top, last.Data.NoseLength, last.Data.NoseFineness, radius, ref force, ref torque);

        }

        void Broadside(double3 middle, double area, ref double3 force, ref double3 torque) {

            var there = flow + double3.Cross(spin, middle - center);
            var across = new double3(there.X, 0, there.Z);
            var push = across * (-0.5 * density * CrossflowDrag * area * across.Length());

            force += push;
            torque += double3.Cross(middle - center, push);

        }

        // What the air does to the two ends of a column of stages.
        void Ends(StageDefinition lowest, double end, double nose, double slender, double wide, ref double3 force, ref double3 torque) {

            var direction = flow / speed;

            // `flow` is the vessel's own velocity through the air, so +Y is nose first.
            var noseFirst = direction.Y > 0;

            wide = noseFirst ? wide : Math.Max(wide, lowest.Data.Skirt / 2);

            var area = Math.PI * wide * wide;
            var pressure = 0.5 * density * speed * speed;
            var fineness = noseFirst ? slender : 0;
            var drag = double3.UnitY * (-pressure * area * AxialDrag(mach, fineness) * direction.Y * Math.Abs(direction.Y));

            force += drag;
            torque += double3.Cross(lowest.Axis - Aside(center), drag);

            // Slender-body lift acts on whichever end leads, and fades as the body turns broadside (Jorgensen).
            var taper = Math.Max(nose * 0.5, wide);
            var shield = noseFirst ? 0 : lowest.Data.ShieldRadius;
            var lead = lowest.Axis + new double3(0, noseFirst ? end - taper : lowest.Base + (shield > 0 ? shield : wide), 0);
            var lift = new double3(direction.X, 0, direction.Z) * (-pressure * area * (shield > 0 ? ShieldLift : 2) * Math.Abs(direction.Y) * Math.Sqrt(0.5 * (1 + Math.Abs(direction.Y))));

            force += lift;
            torque += double3.Cross(lead - center, lift);

        }

    }

    // Loads and heating against what the structure takes; the reason it broke, or null while it holds.
    public static string? Stress(Vessel vessel) => vessel.LowestStage < 0 ? null : Heating.Failure(vessel) ?? (Strain(vessel) > 1 ? "broke up" : null);

    // What the airstream pushes on its side with, as a share of what that takes.
    public static double Strain(Vessel vessel) {

        var bottom = vessel.LowestStage;

        if (bottom < 0) {

            return 0;

        }

        var environment = vessel.Environment;

        if (vessel.Winged) {

            return Math.Max(vessel.Load / (Wings.Breaking * vessel.Vehicle.Stages[bottom].Data.Wing!.MostLoad * EngineDefinition.StandardGravity), environment.DynamicPressure / vessel.Vehicle.Stages[bottom].Data.Limits.SideLoad);

        }

        var limits = vessel.Vehicle.Stages[bottom].Data.Limits;
        var toLocal = doubleQuat.Conjugate(vessel.Rotation);
        var direction = environment.AirSpeed > 1 ? toLocal * environment.AirVelocity / environment.AirSpeed : double3.UnitY;
        var side = Math.Sqrt(direction.X * direction.X + direction.Z * direction.Z);

        return environment.DynamicPressure * side / (bottom == vessel.HighestStage ? limits.SideLoad : limits.StackSideLoad);

    }

    // Ice on the tanks and heat in the stage ends. Works for any length of step, as warp takes long ones.
    public static void UpdateSkin(Vessel vessel, double deltaTime) {

        var environment = vessel.Environment;
        var tanks = vessel.Vehicle.Tanks;

        for (var s = 0; s < vessel.Wash.Length; s++) {

            ref var ends = ref vessel.Wash[s];

            ends.ForeHeat = Warm(ends.ForeHeat, ends.Fore, deltaTime);
            ends.AftHeat = Warm(ends.AftHeat, ends.Aft, deltaTime);

        }

        // The shaking of liftoff throws ice off, the airstream strips it, and what reaches vacuum sublimates.
        var shaking = vessel.Situation == VesselSituation.Flying && vessel.Thrust > 0 && environment.Air.Pressure > FrostPressure ? ShakeRate : 0;
        var stripping = StripRate * environment.DynamicPressure / 10_000;
        var sublimation = SublimationRate * Math.Clamp(1 - environment.Air.Pressure / 2000, 0, 1);
        var loss = shaking + stripping + sublimation;
        var growing = environment.Air.Pressure > FrostPressure && environment.AirSpeed < FrostSpeed && shaking <= 0;

        for (var t = 0; t < tanks.Length; t++) {

            if (tanks[t].Reserve || !tanks[t].Contents.Cold || !vessel.Stages[tanks[t].Stage]) {

                continue;

            }

            ref var frost = ref vessel.Frost[t];
            var liquid = vessel.LiquidTop(t);

            frost.Line = Math.Max(liquid, frost.Line);
            frost.Amount *= Math.Exp(-loss * double.Lerp(1, FullTankLoss, vessel.Tanks[t] / tanks[t].Capacity) * deltaTime);

            if (growing && vessel.Tanks[t] > tanks[t].Capacity * 0.02) {

                frost.Amount = Vessel.Approach(frost.Amount, 1, deltaTime / FrostSeconds);

            }

        }

    }

    private static double Warm(double heat, double flux, double deltaTime) {

        var target = Math.Clamp(flux / GlowFlux, 0, 1);

        return target + (heat - target) * Math.Exp(-deltaTime / (target > heat ? HeatSeconds : CoolSeconds));

    }

    // Drag coefficient on the frontal area: flat below Mach 0.8, a transonic peak, then a slow fall; a flat end's keeps rising instead (Hoerner).
    public static double AxialDrag(double mach, double fineness) {

        var slender = mach < 0.8 ? 0.30
            : mach < 1.2 ? 0.30 + (mach - 0.8) * 0.5
            : mach < 5 ? 0.50 - (mach - 1.2) * 0.066
            : 0.25;

        var flat = mach < 0.8 ? 0.85
            : mach < 1.2 ? 0.85 + (mach - 0.8) * 1.4
            : mach < 2 ? 1.41 + (mach - 1.2) * 0.3
            : 1.65;

        var blunt = 1 - Math.Clamp(fineness, 0, 1);

        return double.Lerp(slender, flat, blunt * blunt);

    }

}
