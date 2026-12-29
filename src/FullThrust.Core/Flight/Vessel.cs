using Brutal.Numerics;
using FullThrust.Core.Atmosphere;
using FullThrust.Core.Simulation;
using FullThrust.Core.Physics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

public struct EngineState {

    // Share of the throttle's thrust it makes: 0 to 1, and a little over for a moment as it comes up.
    public double Level;

    // Newtons this step.
    public double Thrust;

    // Of the engine itself, which follows the lever a moment late and keeps its last value once cut.
    public double Throttle;

    public EnginePhase Phase;

    // Seconds since the start command while it starts or runs, and since cutoff after that.
    public double Clock;

    // Level at the last cutoff, and why it came.
    public double Cut;
    public CutCause Cause;

    // Small rotation of the thrust line, in the vehicle frame.
    public double3 Gimbal;

    public bool Starved;

    public bool Failed;

    // Seconds of burning left before it gives out; 0 while it is not going to.
    public double Fuse;

    // Whether this burn has had its chance to go wrong.
    public bool Rolled;

    public int Burns;

    // How much more fuel than it should it runs on in this burn, 0 for nearly all and up to 1. Only seen.
    public double Rich;

    // Copper that burns off its chamber wall and turns the flame green, 0 to 1, and how fast that grows.
    public double Copper;
    public double Eating;

    // Whether it comes apart rather than just stops.
    public bool Bursts;

}

public struct Pose {

    public double3 Position;
    public doubleQuat Rotation;

}

// How a wheel stands on the ground.
public struct WheelContact {

    // Metres its strut is pressed in, and newtons it carries.
    public double Give;
    public double Load;

    // Metres a second that its tread runs, and how far round it has gone in radians.
    public double Speed;
    public double Turn;

    // Radians it steers.
    public double Steer;

}

// What exhaust does to the two ends of a stage.
public struct EndState {

    // Momentum flux of the gas striking each end this step, in pascals.
    public double Fore;
    public double Aft;

    // 0 cold to 1 glowing.
    public double ForeHeat;
    public double AftHeat;

}

// Ice on the skin of one tank.
// A round body on top of a vessel, from its foot up; heights in the vehicle frame.
public readonly record struct Crown(double Foot, double Length, double Radius, double NoseLength, double NoseFineness, string? Outline = null) {

    public double Top => Foot + Length;

}

public struct FrostState {

    // 0 bare to 1 fully crusted.
    public double Amount;

    // Height in the vehicle frame that the liquid reached, and the ice formed up to.
    public double Line;

}

public struct VesselControls {

    public double Throttle;

    // The pilot's demand about the vehicle's axes, each -1 to 1: X and Z tip the nose, Y rolls.
    public double3 Input;

    // Which way the pilot has the thrusters push it along those axes, each -1 to 1.
    public double3 Translate;

    public bool Sas;

    public bool Rcs;

}

// What surrounds the vessel this step.
public struct VesselEnvironment {

    public int Body;

    // Of the centre of mass above the reference radius, and above the ground beneath.
    public double Altitude;
    public double GroundAltitude;

    public AtmosphereSample Air;

    // Velocity through the air, which turns with the body, and that of the air over the ground.
    public double3 AirVelocity;
    public double3 Wind;

    public double AirSpeed;
    public double Mach;
    public double DynamicPressure;

    public double3 Gravity;

}

public enum VesselSituation {

    // Clamped to the pad, hanging in the tower's arms, or down for good.
    Held,

    Flying,

    // Coasting on a conic or resting on the ground while time is warped.
    Rails,

    // Fast to another craft's collar, and carried by it.
    Docked,

}

// How a flight ended, for a vessel whose flight has.
public enum VesselFate {

    Flying,

    Caught,
    Splashed,
    Landed,
    Lost,

}

// One rigid assembly in flight: some stages and parts of a spawned vehicle. Separation moves stages and parts between vessels;
// all of them keep the vehicle's frame, so a placed engine or part never changes coordinates.
public sealed class Vessel {

    // Metres over which ice thins from whole to none below its edge.
    public const double FrostFade = 14;

    public Vessel(VehicleDefinition vehicle, int spawn, int id, string name) {

        Vehicle = vehicle;
        Spawn = spawn;
        Id = id;
        Name = name;

        Stages = new bool[vehicle.Stages.Length];
        Parts = new bool[vehicle.Parts.Length];
        Tanks = new double[vehicle.Tanks.Length];
        Gas = new GasState[vehicle.Tanks.Length];
        Valves = new ValveState[vehicle.Ports.Length];
        Engines = new EngineState[vehicle.Engines.Length];
        StageLit = new bool[vehicle.Stages.Length];
        EngineCount = [.. vehicle.Stages.Select(s => s.Engines.Length)];
        EngineOn = new bool[vehicle.Engines.Length];
        StageMode = new EngineModeData?[vehicle.Stages.Length];
        Array.Fill(EngineOn, true);
        StageThrottle = new double[vehicle.Stages.Length];
        Array.Fill(StageThrottle, 1);
        Guide.Phase = -1;
        ReserveOpen = new bool[vehicle.Stages.Length];
        Wash = new EndState[vehicle.Stages.Length];
        Frost = new FrostState[vehicle.Tanks.Length];
        StageHeat = [.. vehicle.Stages.Select(_ => Heating.Cold)];
        PartHeat = [.. vehicle.Parts.Select(_ => new PartHeat { Edge = Heating.Ambient, Hinge = Heating.Ambient })];
        Canopies = new CanopyState[vehicle.Parts.Length];
        Fires = new FireState[vehicle.Stages.Length];
        Troubles = new StageTrouble[vehicle.Stages.Length];
        Torn = new ulong[vehicle.Stages.Length];
        GroupTarget = new double[vehicle.Groups.Length];
        GroupFraction = new double[vehicle.Groups.Length];
        Steer = new double[vehicle.Parts.Length];
        SteerEffect = new double3[vehicle.Parts.Length];
        SteerAxis = new double3[vehicle.Parts.Length];
        PartPoses = new Pose[vehicle.Parts.Length];
        Wheels = new WheelContact[vehicle.Parts.Length];
        EnginePoses = new Pose[vehicle.Engines.Length];

        RulesRun = new bool[vehicle.Data.Rules.Count];

        _groupSeconds = new double[vehicle.Groups.Length];

        for (var g = 0; g < _groupSeconds.Length; g++) {

            // A group moves at the pace of its slowest motion.
            _groupSeconds[g] = Math.Max(0.1, vehicle.Parts.SelectMany(p => p.Data.Motions).Where(m => m.Kind == "deploy" && m.Group == vehicle.Groups[g]).Select(m => m.Seconds).DefaultIfEmpty(1).Max());

        }

        Rotation = doubleQuat.Identity;
        SasTarget = doubleQuat.Identity;
        Controls = new VesselControls { Sas = true, Rcs = true };

    }

    private readonly double[] _groupSeconds;

    public VehicleDefinition Vehicle { get; }

    // Shared by every vessel that came from one vehicle on the pad.
    public int Spawn { get; }

    public int Id { get; }

    public string Name { get; set; }

    public bool[] Stages { get; private set; }

    public bool[] Parts { get; private set; }

    // Propellant mass left, by the vehicle's tank index.
    public double[] Tanks { get; private set; }

    // By the vehicle's tank index, and by its port index.
    public GasState[] Gas { get; private set; }

    public ValveState[] Valves { get; private set; }

    public EngineState[] Engines { get; private set; }

    public bool[] StageLit { get; private set; }

    // How many of each stage's engines should run, and which those are.
    public int[] EngineCount { get; private set; }

    public bool[] EngineOn { get; private set; }

    // The set each stage's engines are chosen from, null for all of them.
    public EngineModeData?[] StageMode { get; private set; }

    // Share of the lever's setting that each stage's engines run at.
    public double[] StageThrottle { get; private set; }

    // Whether the engines may draw on the stage's reserve tanks.
    public bool[] ReserveOpen { get; private set; }

    public EndState[] Wash { get; private set; }

    // By the vehicle's tank index.
    public FrostState[] Frost { get; private set; }

    // By the vehicle's stage and part indices.
    public StageHeat[] StageHeat { get; private set; }

    public PartHeat[] PartHeat { get; private set; }

    // By the vehicle's part index; only parts with a parachute have one.
    public CanopyState[] Canopies { get; private set; }

    // By the vehicle's stage index: what burns on each, and what is about to go wrong with it.
    public FireState[] Fires { get; private set; }

    public StageTrouble[] Troubles { get; private set; }

    // Bits of the shell cells each stage has lost.
    public ulong[] Torn { get; private set; }

    // Seconds it has been out of anyone's control.
    public double Astray;

    // Broken loose from what flew it, and past all control.
    public bool Wild;

    // Per deploy group: where it is heading and how far it has got, 0 stowed to 1 deployed.
    public double[] GroupTarget { get; private set; }

    public double[] GroupFraction { get; private set; }

    // Per part: steering deflection in radians, and the torque a radian of it makes in the present airflow.
    public double[] Steer { get; private set; }

    public double3[] SteerEffect { get; private set; }

    // What it turns about, in the vehicle frame: folding out does not carry it along.
    public double3[] SteerAxis { get; private set; }

    // In the vehicle frame.
    public Pose[] PartPoses { get; private set; }

    public Pose[] EnginePoses { get; private set; }

    public VesselSituation Situation = VesselSituation.Held;

    // World space. Position is the vehicle frame's origin; velocity is the centre of mass's.
    public double3 Position;
    public doubleQuat Rotation;
    public double3 Velocity;

    // Metres over the body's reference radius that it has been at most.
    public double Peak;
    public double3 AngularVelocity;

    // The last place on the way it came, if it has gone anywhere.
    public FlownPoint? Trail;

    public MassDistribution Mass;

    public VesselControls Controls;

    public VesselEnvironment Environment;

    public doubleQuat SasTarget;

    // Falling through air as a lone stage with its flaps out.
    public bool Gliding;

    // Direction through the air last step.
    public double3 Heading;

    // Left to turn freely after a separation until the pilot takes the stick.
    public bool Adrift;

    // Acceleration asked of its thrusters, in m/s^2 along its own axes.
    public double3 Shove;

    // Its thrusters only keep it from tumbling, to save gas.
    public bool Loose;

    // Dumping the active stage's main tanks overboard.
    public bool Venting;

    // What the cold-gas thrusters do this step, in the vehicle frame, and which axes they are at work on, a bit each.
    public double3 RcsForce;
    public double3 RcsTorque;
    public int RcsAxes;

    // What its flywheels turn it with this step, in the vehicle frame.
    public double3 GyroTorque;

    // Seconds left of pushing the propellant to the bottom of its tanks.
    public double Settle;

    // Its braking thrusters are firing, just over the ground.
    public bool Braking;

    public GuideState Guide;

    // Index of the pad it left from, or -1.
    public int HomePad = -1;

    // Index of the spot it is to land on, or -1 for the pad it left from.
    public int Spot = -1;

    // Has been well clear of the ground, so that touching it again means something.
    public bool Flown;

    // When the clamps let go, or NaN before.
    public double LiftoffTime = double.NaN;

    // How fast attitude hold may turn it, in radians per second, and how stiffly it holds; 0 leaves both at their defaults.
    public double TurnLimit;
    public double Stiffness;

    // Radians a second, along the world's axes, that the attitude it holds is itself turning at.
    public double3 Swing;

    public VesselFate Fate;
    public double FateTime;

    // Index of the pad whose arms hold it, or -1, and where it hangs in that pad's axes from the arms' rails.
    public int Catcher = -1;
    public double3 HangOffset;

    // Id of the craft it is docked to, or -1, and how it sits in that one's frame: now, and once it has been drawn in.
    public int Host = -1;
    public double3 HostPosition;
    public doubleQuat HostRotation;
    public double3 SeatPosition;
    public doubleQuat SeatRotation;

    // What is docked to it, in its own frame; without mass while nothing is.
    public MassDistribution Burden;

    // Set down on the mount and let go of by the arms.
    public bool SetDown;

    // Heat flux of the air on a cold edge as round as the hull, in W/m^2, and the acceleration its crew would feel, in m/s^2.
    public double HeatFlux;
    public double Load;

    // Which of the pilot's rules have come true and been carried out.
    public bool[] RulesRun { get; private set; }

    // Step actions waiting for their moment.
    public List<(double Time, SequenceActionData Action)> Pending { get; private set; } = [];

    // Where it is clamped, in the body's rotating frame.
    public int AnchorBody;
    public double3 AnchorPosition;
    public doubleQuat AnchorRotation;

    // While on rails: the conic, or the anchor above when resting.
    public bool RailsOrbit;
    public int RailsBody;
    public StateVector RailsState;
    public double RailsTime;

    // On its centre of mass this step, along the world's axes.
    public double3 Force;
    public double3 Torque;

    // Handle in the rigid-body world; -1 while held or far from the focus.
    public int Body = -1;

    public bool ShapeDirty = true;

    // Set when the vessel's motion was changed outside the rigid-body world, which must then be told.
    public bool StateDirty;

    // Legs that are out and locked.
    public int FeetDown { get; private set; }

    // Wheels with weight on them, and how hard its brakes are on, 0 to 1.
    public int WheelsDown;
    public double Braked;

    // Radians its nose wheel steers, as asked.
    public double Steering;

    // Metres a second it came down at when its wheels first met the ground, when that was, and how fast it flew.
    public double SinkAtTouch;
    public double TouchTime;
    public double SpeedAtTouch;

    // Height in the vehicle frame of what it would stand on now: its feet once they are out, its engines until then.
    public double Sole => Vehicle.Stages[Math.Max(LowestStage, 0)] is var stage && FeetDown > 0 ? stage.Base + stage.Foot : stage.Base;

    // Where a landed vessel comes to rest, fixed to the body as its anchor is.
    public double3 RestPosition;
    public doubleQuat RestRotation;
    public bool Settling;

    public double Thrust;

    // From the start command until the last chamber has emptied.
    public bool UnderPower => Thrust > 0 || Array.Exists(Engines, e => e.Phase != EnginePhase.Off);

    public double3 CenterOfMass => Position + Rotation * Mass.CenterOfMass;

    public bool IsDebris => LowestStage < 0;

    // Of the stack itself: what is strapped to its side only counts once it flies alone.
    public int LowestStage {

        get {

            for (var s = 0; s < Stages.Length; s++) {

                if (Stages[s] && !Vehicle.Stages[s].Side) {

                    return s;

                }

            }

            return Array.IndexOf(Stages, true);

        }

    }

    public int HighestStage => Array.LastIndexOf(Stages, true);

    // Alone on its own wings.
    public bool Winged => LowestStage is >= 0 and var stage && stage == HighestStage && Vehicle.Stages[stage].Data.Wing is not null;

    public WheelContact[] Wheels { get; private set; }

    public bool HasGuidance {

        get {

            for (var s = 0; s < Stages.Length; s++) {

                if (Stages[s] && Vehicle.Stages[s].Data.Guidance) {

                    return true;

                }

            }

            return false;

        }

    }

    // What stands on the top stage and meets the air in its place: the fairing, or the bare payload once that has gone.
    public Crown? Crown => Vehicle.CrownOn(HighestStage, Parts);

    // Metres from its foot to its top, fairing and all.
    public double Reach => LowestStage < 0 ? 0 : (Crown?.Top ?? Vehicle.Stages[HighestStage].Top) - Vehicle.Stages[LowestStage].Base;

    // Strapped to the side of the stack rather than part of it.
    public bool Aside(int stage) => Stages[stage] && Vehicle.Stages[stage].Side && stage != LowestStage;

    // The stage whose engines the pilot's ignition and mode keys act on: the lowest of the stack that has any.
    public int ActiveStage {

        get {

            for (var s = Math.Max(LowestStage, 0); s < Stages.Length; s++) {

                if (Stages[s] && Vehicle.Stages[s].Engines.Length > 0) {

                    return s;

                }

            }

            return -1;

        }

    }

    public double Propellant(int stage) {

        var total = 0.0;

        foreach (var tank in Vehicle.Stages[stage].Tanks) {

            total += Tanks[tank];

        }

        return total;

    }

    public double PropellantCapacity(int stage) {

        var total = 0.0;

        foreach (var tank in Vehicle.Stages[stage].Tanks) {

            total += Vehicle.Tanks[tank].Bottle ? 0 : Vehicle.Tanks[tank].Capacity;

        }

        return total;

    }

    public PhaseData? Phase => Guide.Phase >= 0 ? Vehicle.Data.Phases[Guide.Phase] : null;

    // Nothing more is asked of it: its plan is flown, or never had anything for it.
    public bool Spent => Guide.Phase < 0 || Guide.Done;

    // Goes over to one of a stage's sets of engines, by name, with all of it to burn.
    public void AskMode(int stage, string name) {

        if (stage < 0 || StageMode[stage]?.Name == name || Vehicle.Stages[stage].Data.EngineModes.Find(m => m.Name == name) is not { } mode) {

            return;

        }

        StageMode[stage] = mode;
        EngineCount[stage] = EngineSelector.Count(Vehicle, stage, mode);
        EngineSelector.Select(this, stage);

    }

    // Asks for a number of engines; 0 or fewer leaves the choice as it is.
    public void AskEngines(int stage, int count) {

        if (stage < 0 || count <= 0 || EngineCount[stage] == count) {

            return;

        }

        EngineCount[stage] = Math.Min(count, Vehicle.Stages[stage].Engines.Length);
        EngineSelector.Select(this, stage);

    }

    public int EnginesRunning(int stage) {

        var count = 0;

        foreach (var e in Vehicle.Stages[stage].Engines) {

            count += Engines[e].Thrust > 0 ? 1 : 0;

        }

        return count;

    }

    // A copy that shares only the vehicle, with no body in the physics world yet.
    // The part whose own motor carries it, -1 for none, and seconds since that lit.
    public int MotorPart { get; set; } = -1;

    public double MotorClock { get; set; }

    // When it came off the rest of the stack, NaN if it never did.
    public double PartedAt { get; set; } = double.NaN;

    public MotorSlot? Motor => MotorPart < 0 ? null : Vehicle.Parts[MotorPart].Motor;

    public Vessel Copy() {

        var copy = (Vessel)MemberwiseClone();

        copy.Stages = [.. Stages];
        copy.Parts = [.. Parts];
        copy.Tanks = [.. Tanks];
        copy.Gas = [.. Gas];
        copy.Valves = [.. Valves];
        copy.Engines = [.. Engines];
        copy.StageLit = [.. StageLit];
        copy.EngineCount = [.. EngineCount];
        copy.EngineOn = [.. EngineOn];
        copy.StageMode = [.. StageMode];
        copy.StageThrottle = [.. StageThrottle];
        copy.ReserveOpen = [.. ReserveOpen];
        copy.Wash = [.. Wash];
        copy.Frost = [.. Frost];
        copy.StageHeat = [.. StageHeat];
        copy.PartHeat = [.. PartHeat];
        copy.Canopies = [.. Canopies];
        copy.Fires = [.. Fires];
        copy.Troubles = [.. Troubles];
        copy.Torn = [.. Torn];
        copy.GroupTarget = [.. GroupTarget];
        copy.GroupFraction = [.. GroupFraction];
        copy.Steer = [.. Steer];
        copy.SteerEffect = [.. SteerEffect];
        copy.SteerAxis = [.. SteerAxis];
        copy.PartPoses = [.. PartPoses];
        copy.Wheels = [.. Wheels];
        copy.EnginePoses = [.. EnginePoses];
        copy.RulesRun = [.. RulesRun];
        copy.Pending = [.. Pending];
        copy.Body = -1;
        copy.ShapeDirty = true;

        return copy;

    }

    public double GroupDeployed(int group) => group < 0 ? 1 : GroupFraction[group];

    // Moves the deploy groups on and places every part and engine in the vehicle frame.
    public void UpdatePoses(double deltaTime) {

        var vehicle = Vehicle;

        for (var g = 0; g < GroupFraction.Length; g++) {

            GroupFraction[g] = Approach(GroupFraction[g], GroupTarget[g], deltaTime / _groupSeconds[g]);

        }

        for (var p = 0; p < vehicle.Parts.Length; p++) {

            if (Parts[p]) {

                PartPoses[p] = PartPose(p);

            }

        }

        CountFeet();

        for (var e = 0; e < vehicle.Engines.Length; e++) {

            var slot = vehicle.Engines[e];
            var gimbal = Engines[e].Gimbal;
            var angle = gimbal.Length();
            var mount = slot.Axis == double3.UnitY ? VehicleDefinition.AboutAxis(slot.Azimuth) : doubleQuat.Normalize(Space.SpaceMath.FromTo(double3.UnitY, slot.Axis) * VehicleDefinition.AboutAxis(slot.Azimuth));

            EnginePoses[e] = new Pose {

                Position = slot.Position,
                Rotation = angle > 1e-9 ? doubleQuat.Normalize(doubleQuat.CreateFromAxisAngle(gimbal / angle, angle) * mount) : mount,

            };

        }

    }

    private void CountFeet() {

        var feet = 0;

        for (var p = 0; p < Parts.Length; p++) {

            if (Parts[p] && Vehicle.Parts[p].Data.Foot is { } foot && Vehicle.Parts[p].Stage == LowestStage && GroupDeployed(Vehicle.GroupIndex(foot.Requires)) >= 0.99) {

                feet++;

            }

        }

        ShapeDirty |= feet != FeetDown;
        FeetDown = feet;

    }

    private Pose PartPose(int index) {

        var slot = Vehicle.Parts[index];
        var position = slot.Position;
        var rotation = slot.Rotation;
        var motions = slot.Data.Motions;

        if (slot.On >= 0 && Parts[slot.On] && Carries(slot)) {

            var carrier = Vehicle.Parts[slot.On];
            var (rest, turn) = slot.Data.Take is { } take ? Reached(slot.On, take) : (carrier.Position, carrier.Rotation);
            var moved = doubleQuat.Normalize(PartPoses[slot.On].Rotation * doubleQuat.Conjugate(turn));

            position = PartPoses[slot.On].Position + moved * (position - rest);
            rotation = doubleQuat.Normalize(moved * rotation);

        }

        // The first motion listed is the outermost: later ones act in the part's own coordinates first.
        for (var m = 0; m < motions.Count; m++) {

            var motion = motions[m];

            if (motion.Kind == "grow") {

                continue;

            }

            var pivot = VehicleDefinition.Vector(motion.Pivot, "pivot");

            if (motion.Kind == "aim") {

                var target = slot.Targets[m];
                var point = PartPoses[target].Position + PartPoses[target].Rotation * VehicleDefinition.Vector(motion.TargetPoint, "targetPoint");
                var from = position + rotation * pivot;
                var line = point - from;
                var distance = line.Length();

                if (distance < 1e-6) {

                    continue;

                }

                line /= distance;
                rotation = doubleQuat.Normalize(Space.SpaceMath.FromTo(rotation * double3.UnitY, line) * rotation);
                position = from - rotation * pivot + line * (motion.Reach > 0 ? (distance - motion.Reach) * motion.Share : 0);

                continue;

            }

            double angle;
            var slide = double3.Zero;

            if (motion.Kind == "steer") {

                angle = Steer[index];
                SteerAxis[index] = rotation * double3.Normalize(VehicleDefinition.Vector(motion.Axis, "axis"));

            } else {

                var far = GroupDeployed(Vehicle.GroupIndex(motion.Group));
                var eased = Eased(motion, far);

                angle = (motion.Keys.Count > 0 ? Key(motion.Keys, far) : eased * motion.AngleDeg) * Math.PI / 180;
                slide = VehicleDefinition.Vector(motion.Slide, "slide") * eased;

            }

            var turn = doubleQuat.CreateFromAxisAngle(double3.Normalize(VehicleDefinition.Vector(motion.Axis, "axis")), angle);

            position += rotation * (pivot + slide - turn * pivot);
            rotation = doubleQuat.Normalize(rotation * turn);

        }

        return new Pose { Position = position, Rotation = rotation };

    }

    // The way in the vehicle frame that a part is still flat along, and how much of its size that way is missing.
    public (double3 Axis, double Missing) Flat(int part) {

        foreach (var motion in Vehicle.Parts[part].Data.Motions) {

            if (motion.Kind == "grow") {

                return (PartPoses[part].Rotation * double3.Normalize(VehicleDefinition.Vector(motion.Axis, "axis")), 1 - Eased(motion, GroupDeployed(Vehicle.GroupIndex(motion.Group))));

            }

        }

        return default;

    }

    private static double Eased(MotionData motion, double far) {

        var fraction = Math.Clamp((far - motion.From) / (motion.Until - motion.From), 0, 1);

        return fraction * fraction * (3 - 2 * fraction);

    }

    // The angle a joint has come to on a smooth way through its keys, which never swings past any of them.
    public static double Key(List<double[]> keys, double far) {

        var k = 1;

        while (k < keys.Count - 1 && far >= keys[k][0]) {

            k++;

        }

        if (keys.Count < 2) {

            return keys[0][1];

        }

        double Slope(int i) => i < 0 || i >= keys.Count - 1 ? 0 : (keys[i + 1][1] - keys[i][1]) / Math.Max(keys[i + 1][0] - keys[i][0], 1e-9);
        double Through(int i) => Slope(i - 1) * Slope(i) <= 0 ? 0 : 2 * Slope(i - 1) * Slope(i) / (Slope(i - 1) + Slope(i));

        var width = Math.Max(keys[k][0] - keys[k - 1][0], 1e-9);
        var t = Math.Clamp((far - keys[k - 1][0]) / width, 0, 1);
        var (square, cube) = (t * t, t * t * t);

        return keys[k - 1][1] * (2 * cube - 3 * square + 1) + keys[k][1] * (3 * square - 2 * cube) + Through(k - 1) * width * (cube - 2 * square + t) + Through(k) * width * (cube - square);

    }

    private bool Carries(PartSlot slot) => slot.Data.Take is not { } take || GroupDeployed(Vehicle.GroupIndex(take.Group)) >= take.At;

    // Where a part that moves by keys stands once its group has come so far, however far it is now.
    private (double3 Position, doubleQuat Rotation) Reached(int index, TakeData take) {

        var group = Vehicle.GroupIndex(take.Group);
        var slot = Vehicle.Parts[index];
        var position = slot.Position;
        var rotation = slot.Rotation;

        if (slot.On >= 0) {

            var (rest, turn) = (Vehicle.Parts[slot.On].Position, Vehicle.Parts[slot.On].Rotation);
            var (at, way) = Reached(slot.On, take);
            var moved = doubleQuat.Normalize(way * doubleQuat.Conjugate(turn));

            position = at + moved * (position - rest);
            rotation = doubleQuat.Normalize(moved * rotation);

        }

        foreach (var motion in slot.Data.Motions) {

            if (motion.Kind != "deploy") {

                continue;

            }

            var far = Vehicle.GroupIndex(motion.Group) == group ? take.At : GroupDeployed(Vehicle.GroupIndex(motion.Group));
            var pivot = VehicleDefinition.Vector(motion.Pivot, "pivot");
            var angle = (motion.Keys.Count > 0 ? Key(motion.Keys, far) : Eased(motion, far) * motion.AngleDeg) * Math.PI / 180;
            var turn = doubleQuat.CreateFromAxisAngle(double3.Normalize(VehicleDefinition.Vector(motion.Axis, "axis")), angle);

            position += rotation * (pivot + VehicleDefinition.Vector(motion.Slide, "slide") * Eased(motion, far) - turn * pivot);
            rotation = doubleQuat.Normalize(rotation * turn);

        }

        return (position, rotation);

    }

    public static double Approach(double value, double target, double step) {

        return value < target ? Math.Min(value + step, target) : Math.Max(value - step, target);

    }

    // Mass, centre of mass and inertia in the vehicle frame, from what is aboard now.
    public void UpdateMass() {

        var vehicle = Vehicle;
        var mass = 0.0;
        var moment = double3.Zero;

        for (var s = 0; s < Stages.Length; s++) {

            if (!Stages[s]) {

                continue;

            }

            var stage = vehicle.Stages[s];

            mass += stage.Data.DryMass;
            moment += DryCenter(stage) * stage.Data.DryMass;

            foreach (var t in stage.Tanks) {

                mass += Tanks[t];
                moment += LiquidCenter(t) * Tanks[t];

            }

        }

        for (var p = 0; p < Parts.Length; p++) {

            if (Parts[p] && vehicle.Parts[p].Data.Mass > 0) {

                mass += vehicle.Parts[p].Data.Mass;
                moment += PartCenter(p) * vehicle.Parts[p].Data.Mass;

            }

        }

        mass += Burden.Mass;
        moment += Burden.CenterOfMass * Burden.Mass;

        var center = mass > 0 ? moment / mass : double3.Zero;
        var inertia = default(InertiaTensor);

        if (Burden.Mass > 0) {

            inertia.Add(Burden.Inertia);
            inertia.AddOffset(Burden.Mass, Burden.CenterOfMass - center);

        }

        for (var s = 0; s < Stages.Length; s++) {

            if (!Stages[s]) {

                continue;

            }

            var stage = vehicle.Stages[s];

            inertia.Add(InertiaTensor.SolidCylinder(stage.Data.DryMass, stage.Radius, stage.Data.Length));
            inertia.AddOffset(stage.Data.DryMass, DryCenter(stage) - center);

            foreach (var t in stage.Tanks) {

                var tank = vehicle.Tanks[t];
                var column = (tank.Top - tank.Bottom) * Tanks[t] / tank.Capacity;

                inertia.Add(InertiaTensor.SolidCylinder(Tanks[t], tank.Radius * 0.95, column));
                inertia.AddOffset(Tanks[t], LiquidCenter(t) - center);

            }

        }

        for (var p = 0; p < Parts.Length; p++) {

            var partMass = vehicle.Parts[p].Data.Mass;

            if (Parts[p] && partMass > 0) {

                // A shell a couple of metres across; only matters once the part flies alone.
                inertia.Add(InertiaTensor.SolidCylinder(partMass, 1.5, 6));
                inertia.AddOffset(partMass, PartCenter(p) - center);

            }

        }

        Mass = new MassDistribution { Mass = mass, CenterOfMass = center, Inertia = inertia };

    }

    private static double3 DryCenter(StageDefinition stage) => stage.Axis + new double3(stage.Data.DryOff[0], stage.Base + (stage.Data.DryCenter ?? stage.Data.Length * 0.45), stage.Data.DryOff[1]);

    // Height of the liquid's surface in the vehicle frame.
    public double LiquidTop(int tank) {

        var definition = Vehicle.Tanks[tank];

        return definition.Bottom + (definition.Top - definition.Bottom) * Tanks[tank] / definition.Capacity;

    }

    // Height in the vehicle frame above which a tank's ice is gone. It sinks down the whole stage, so the upper tank clears first.
    public double FrostEdge(int tank) {

        var (bottom, top) = Iced(Vehicle.Tanks[tank].Stage);

        return bottom + (top + FadeOf(Vehicle.Tanks[tank].Stage) - bottom) * Frost[tank].Amount;

    }

    // Metres over which a stage's ice breaks up below its edge.
    public double FadeOf(int stage) {

        var (bottom, top) = Iced(stage);

        return Math.Min(FrostFade, (top - bottom) * 0.5);

    }

    private (double Bottom, double Top) Iced(int stage) {

        var bottom = double.MaxValue;
        var top = double.MinValue;

        foreach (var t in Vehicle.Stages[stage].Tanks) {

            if (Vehicle.Tanks[t].Reserve) {

                continue;

            }

            bottom = Math.Min(bottom, Vehicle.Tanks[t].Bottom);
            top = Math.Max(top, Vehicle.Tanks[t].Top);

        }

        return top > bottom ? (bottom, top) : (0, 0);

    }

    // The liquid settles on the tank's floor.
    private double3 LiquidCenter(int tank) => Vehicle.Stages[Vehicle.Tanks[tank].Stage].Axis + new double3(0, (Vehicle.Tanks[tank].Bottom + LiquidTop(tank)) * 0.5, 0);

    public double3 PartCenter(int part) => PartPoses[part].Position + PartPoses[part].Rotation * VehicleDefinition.Vector(Vehicle.Parts[part].Data.CenterOfMass, "centerOfMass");

}
