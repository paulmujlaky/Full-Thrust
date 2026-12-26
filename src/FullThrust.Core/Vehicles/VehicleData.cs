using FullThrust.Core.Atmosphere.Weather;

namespace FullThrust.Core.Vehicles;

// What a vehicle is made of and how it flies, as Design.VehicleCompiler puts it together. SI units throughout; angles in degrees.
// The vehicle frame has +Y along the stack towards the nose and y = 0 at the base of the lowest stage. Azimuth runs from +X towards -Z,
// so a ring entry at azimuth a sits at (r cos a, y, -r sin a) with its own +X pointing outwards.

public sealed class PropellantData {

    public string Name { get; set; } = "";

    // kg/m^3 as loaded.
    public double Density { get; set; }

    // Of its vapour: gas constant in J/kg K, ratio of specific heats, and joules to boil a kilogram.
    public double GasConstant { get; set; } = 300;

    public double HeatRatio { get; set; } = 1.4;

    public double BoilingHeat { get; set; } = 300_000;

    // Whether ice grows on a tank of it.
    public bool Cold { get; set; } = true;

}

public sealed class VehicleData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public string Manufacturer { get; set; } = "";

    public string Description { get; set; } = "";

    // Where the figures came from; values the sources do not publish are marked as estimates in the file's comments.
    public List<string> Sources { get; set; } = [];

    public PadData Pad { get; set; } = new();

    public List<PropellantData> Propellants { get; set; } = [];

    public List<EngineData> Engines { get; set; } = [];

    // Bottom of the stack first.
    public List<StageData> Stages { get; set; } = [];

    // The flight plan; the first phase starts on the pad.
    public List<PhaseData> Phases { get; set; } = [];

    public List<RuleData> Rules { get; set; } = [];

    // Name of the site it stands on; empty takes the first.
    public string Site { get; set; } = "";

    // Ships sent out for its stages to land on.
    public List<ShipData> Ships { get; set; } = [];

}

// A drone ship on station.
public sealed class ShipData {

    public string Name { get; set; } = "";

    public double LatitudeDeg { get; set; }

    public double LongitudeDeg { get; set; }

    // Which way its bow points, from north through east.
    public double HeadingDeg { get; set; }

    // Only a place on the sea to come down at, with no ship there.
    public bool Empty { get; set; }

    public DeckData Deck { get; set; } = new();

}

// What such a ship is like: metres from the sea to its deck, and half the width and length of it. SpaceX's are the usual ones.
public sealed record DeckData {

    public string Name { get; init; } = "Drone ship";
    public string Model { get; init; } = "site/drone-ship/drone-ship.glb";

    public double Freeboard { get; init; } = 4.2;
    public double HalfWidth { get; init; } = 25;
    public double HalfLength { get; init; } = 45;

}

public sealed class PadData {

    // The vehicle stands with its base on the pad surface, turned this far about its axis.
    public double YawDeg { get; set; }

}

public sealed class EngineData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    // Newtons at full throttle. Sea-level thrust of 0 derives the loss from the exit area instead.
    public double ThrustVacuum { get; set; }

    public double ThrustSeaLevel { get; set; }

    public double IspVacuum { get; set; }

    public double IspSeaLevel { get; set; }

    // Lowest stable throttle as a share of full thrust; 1 for engines that do not throttle.
    public double MinThrottle { get; set; } = 1;

    public double GimbalDeg { get; set; }

    public double GimbalRateDeg { get; set; } = 20;

    public double Mass { get; set; }

    public double ExitDiameter { get; set; }

    // Gimbal pivot to nozzle exit.
    public double Length { get; set; }

    public string Oxidizer { get; set; } = "";

    public string Fuel { get; set; } = "";

    // Oxidizer to fuel by mass.
    public double MixtureRatio { get; set; } = 1;

    public EngineCycleData Cycle { get; set; } = new();

    // 0 for unlimited.
    public int Ignitions { get; set; }

    // Relative to data/models; origin at the gimbal pivot, nozzle towards -Y.
    public string? Model { get; set; }

    // How many times as wide and as long as the model its nozzle is made.
    public double Wide { get; set; } = 1;

    public double Long { get; set; } = 1;

    // Pascals in the main chamber at full throttle; with the thrust and exit area it fixes the pressure the exhaust leaves the nozzle at.
    public double ChamberPressure { get; set; }

    // An exhaust profile from data/effects/exhaust.json.
    public string Exhaust { get; set; } = "";

    public EngineData Copy() => (EngineData)MemberwiseClone();

}

// How an engine comes up to full thrust and runs down again. Times in seconds, levels as shares of full thrust.
public sealed class EngineCycleData {

    // Propellant bled through to cool the pumps, then the turbines spun up on stored gas.
    public double Chill { get; set; } = 0.3;

    public double Spin { get; set; } = 0.4;

    // The preburners burning alone, and what they push with.
    public double Preburn { get; set; } = 0.3;

    public double PreburnLevel { get; set; } = 0.05;

    // The main chamber coming up past full thrust, then settling back to it.
    public double Rise { get; set; } = 0.7;

    public double Overshoot { get; set; } = 0.04;

    public double Settle { get; set; } = 0.3;

    // Time constant with which the thrust follows the throttle.
    public double ThrottleLag { get; set; } = 0.12;

    // From the valves shutting to an empty chamber.
    public double TailOff { get; set; } = 1;

    // The most one engine starts later than another.
    public double Scatter { get; set; } = 0.05;

    public double LightAt => Chill + Spin;

    public double MainAt => LightAt + Preburn;

    public double FullAt => MainAt + Rise;

    // Seconds of full thrust still to come at the moment of cutoff.
    public double TailPush => TailOff / 4;

    // Share of full thrust some seconds after the start command.
    public double StartLevel(double seconds) {

        if (seconds <= LightAt) {

            return 0;

        }

        var lit = AirPhysics.SmoothStep(0, 1, (seconds - LightAt) / Math.Max(Preburn, 1e-3)) * PreburnLevel;

        if (seconds < FullAt) {

            return lit + (1 + Overshoot - PreburnLevel) * AirPhysics.SmoothStep(0, 1, (seconds - MainAt) / Math.Max(Rise, 1e-3));

        }

        return 1 + Overshoot * Math.Exp((FullAt - seconds) / Math.Max(Settle, 1e-3));

    }

}

public sealed class TankData {

    public string Propellant { get; set; } = "";

    // Usable propellant mass when full.
    public double Mass { get; set; }

    // Heights of the tank's ends above the stage's base; the liquid settles towards the bottom.
    public double Bottom { get; set; }

    public double Top { get; set; }

    // Across the tank; 0 for the full width of the stage.
    public double Diameter { get; set; }

    // Held back for landing: feeds only engines relit after the main tanks ran dry.
    public bool Reserve { get; set; }

    // Compressed gas for the thrusters and nothing else; its mass counts with the stage's dry mass.
    public bool Bottle { get; set; }

}

public sealed class EngineMountData {

    public string Engine { get; set; } = "";

    // Engines are lit and shut down by group, e.g. centre, inner, outer.
    public string Group { get; set; } = "all";

    public int Count { get; set; } = 1;

    // Radius of the circle the gimbal pivots sit on; 0 for the axis.
    public double RingRadius { get; set; }

    // Azimuth of the first engine.
    public double PhaseDeg { get; set; }

    // Height of the gimbal pivot above the stage's base.
    public double Y { get; set; }

    public bool Gimbal { get; set; } = true;

}

// A set of engine groups the pilot can select, e.g. all nine, three, or the centre engine alone.
public sealed class EngineModeData {

    public string Name { get; set; } = "";

    public List<string> Groups { get; set; } = [];

}

// The gas above a stage's propellant and the ports in the hull it is let out through.
public sealed class RcsData {

    // Pascals the engines keep the tanks at.
    public double Pressure { get; set; } = 600_000;

    // How fast the assist lets the thrusters turn it, in degrees per second; slower saves gas.
    public double TurnRateDeg { get; set; } = 3;

    public List<PortData> Ports { get; set; } = [];

}

public sealed class PortData {

    // steer: a thruster. bleed: opens when a tank's pressure has crept up. dump: throws propellant overboard. brake: softens a landing under parachutes.
    public string Kind { get; set; } = "steer";

    // The propellant whose tank it draws on, and whether that is the one held back for landing.
    public string Propellant { get; set; } = "";

    public bool Reserve { get; set; }

    // Across the throat, in metres.
    public double Diameter { get; set; }

    // In the vehicle frame from the stage's base, and the way the gas leaves.
    public double[] Position { get; set; } = [];

    public double[] Direction { get; set; } = [];

    // Whether there is another across the plane through the belly.
    public bool Mirror { get; set; } = true;

}

public sealed class MotionData {

    // deploy: moves between stowed and deployed with its group. steer: follows the pilot's pitch, yaw and roll.
    // aim: turns the part's +Y from its pivot towards a point on another part, as a strut does.
    public string Kind { get; set; } = "deploy";

    // deploy: the action group that drives it, e.g. legs, fins.
    public string Group { get; set; } = "";

    // In the part's own frame.
    public double[] Pivot { get; set; } = [0, 0, 0];

    public double[] Axis { get; set; } = [0, 0, 1];

    // deploy: rotation about the axis, and a slide, reached when fully deployed.
    public double AngleDeg { get; set; }

    public double[] Slide { get; set; } = [0, 0, 0];

    public double Seconds { get; set; } = 3;

    // deploy: the shares of its group's way between which it moves, so that a door can open before what is behind it comes out.
    public double From { get; set; }
    public double Until { get; set; } = 1;

    // steer: degrees at full deflection either way. Which way helps is worked out from the airflow, so one definition serves ascent and descent.
    public double RangeDeg { get; set; }

    // steer: where the surface sits with no demand on it. A flap broadside to the flow only gains authority once part folded.
    public double NeutralDeg { get; set; }

    // steer: only once this group has deployed.
    public string? Requires { get; set; }

    // aim: the part aimed at, a point in that part's frame, and the distance along this part's +Y that rides on that point; 0 only turns.
    public string Target { get; set; } = "";

    public double[] TargetPoint { get; set; } = [0, 0, 0];

    public double Reach { get; set; }

    // aim: how much of the stretch beyond Reach this part slides by; nested sections of a telescope take 0, a share, and 1.
    public double Share { get; set; } = 1;

}

// A flat plate the air acts on: fins, flaps, strakes, grid fins.
public sealed class SurfaceData {

    public double Area { get; set; }

    // In the part's own frame, before its motions.
    public double[] Center { get; set; } = [0, 0, 0];

    public double[] Normal { get; set; } = [0, 0, 1];

    // Both ends of its outer edge, where a vortex leaves it under load; none sheds none.
    public List<double[]> Tips { get; set; } = [];

    // Lift-curve slope per radian; a grid fin's lattice makes more than a plate of its outline.
    public double Slope { get; set; } = 3;

    // Drag coefficient on its area whichever way it is turned; a grid fin's lattice always blocks some of the flow.
    public double Drag { get; set; }

    // Only acts once this group has deployed.
    public string? Requires { get; set; }

}

// Ground contact a part adds once deployed: a leg's foot.
public sealed class FootData {

    public double[] Point { get; set; } = [0, 0, 0];

    public double Radius { get; set; } = 0.5;

    public string Requires { get; set; } = "";

}

// A round body from its part's origin up along +Y.
public sealed class BodyData {

    // Drawing of it for the flight display, a file in data/hud.
    public string? Outline { get; set; }

    public double Length { get; set; }

    public double Diameter { get; set; }

    public double NoseFineness { get; set; }

    public double NoseLength { get; set; }

}

// One piece of a stage's hull: a model fitted to the stage, or a plain shape between two of them.
public sealed class HullPieceData {

    // Relative to data/models; origin on the axis.
    public string? Model { get; set; }

    // Height of its origin above the stage's base, and its turn about the axis.
    public double Y { get; set; }

    public double YawDeg { get; set; }

    // How many times as wide as the model it is made.
    public double Wide { get; set; } = 1;

    // Heights in the model, lowest first, and where each ends up above the piece's origin; straight on between and beyond them. Empty keeps them as they are.
    public double[] From { get; set; } = [];

    public double[] To { get; set; } = [];

    // Without a model: barrel, adapter or nose, with its diameters at foot and head and its length.
    public string? Shape { get; set; }

    // Of a shape: paint, carbon or steel.
    public string Finish { get; set; } = "paint";

    public double Foot { get; set; }

    public double Head { get; set; }

    public double Length { get; set; }

}

public sealed class PartData {

    public string Id { get; set; } = "";

    // Shown to the pilot once it flies alone; its id until then.
    public string Name { get; set; } = "";

    // Relative to data/models.
    public string? Model { get; set; }

    // What it is drawn as if it has no model.
    public HullPieceData? Shape { get; set; }

    public int Count { get; set; } = 1;

    public double RingRadius { get; set; }

    public double PhaseDeg { get; set; }

    // Height above the stage's base.
    public double Y { get; set; }

    // Extra turn about the part's own axes after it is placed on its ring, applied Z, then X, then Y.
    public double[] RotationDeg { get; set; } = [0, 0, 0];

    // Counted only for parts that leave the stage; the rest is in the stage's dry mass.
    public double Mass { get; set; }

    // In the part's own frame, for parts that leave the stage.
    public double[] CenterOfMass { get; set; } = [0, 0, 0];

    // Group released by a jettison action, e.g. fairing.
    public string? Jettison { get; set; }

    // How it is pushed off: metres and degrees per second about its own axes.
    public double[] Push { get; set; } = [3, 0, 0];

    public double[] SpinDeg { get; set; } = [0, 0, 0];

    // What the flight is for: where it is let go is worth keeping.
    public bool Payload { get; set; }

    public List<MotionData> Motions { get; set; } = [];

    // The option of its kit it belongs to; a stage without that option goes without the part.
    public string? Option { get; set; }

    // How many times the model's own size it is; everything else here is in metres as built.
    public double Scale { get; set; } = 1;

    // For parts that stand on top of the stage: the shape the air meets.
    public BodyData? Body { get; set; }

    public SurfaceData? Surface { get; set; }

    public FootData? Foot { get; set; }

    public ParachuteData? Parachute { get; set; }

}

// Odds that one engine gives out in a burn.
public sealed class TroubleData {

    // On its first burn, around this many seconds in, give or take the spread.
    public double Burn { get; set; }

    public double Peak { get; set; }

    public double Spread { get; set; }

    // On any later one, mostly as it starts.
    public double Relight { get; set; }

}

public sealed class StageData {

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    // Drawing of it for the flight display, a file in data/hud.
    public string? Outline { get; set; }

    // Height of this stage's base in the vehicle frame.
    public double Base { get; set; }

    // Where its axis stands off the vehicle's, x and z. A stage off the axis is strapped to the side of the one that follows it in the list.
    public double[] Axis { get; set; } = [0, 0];

    // Of the body the air sees, from the base.
    public double Length { get; set; }

    public double Diameter { get; set; }

    // Everything but propellant and jettisoned parts.
    public double DryMass { get; set; }

    // Height of the dry centre of mass above the base; omitted places it by the engines and the shell.
    public double? DryCenter { get; set; }

    // Whether the stage can fly itself once separated.
    public bool Guidance { get; set; } = true;

    public List<TankData> Tanks { get; set; } = [];

    public List<EngineMountData> Engines { get; set; } = [];

    public List<EngineModeData> EngineModes { get; set; } = [];

    // How likely engines are to fail, by group.
    public Dictionary<string, TroubleData> Trouble { get; set; } = [];

    public RcsData? Rcs { get; set; }

    public List<PartData> Parts { get; set; } = [];

    // Relative to data/models; origin at the stage's base on the axis.
    public string? Model { get; set; }

    // What the hull is put together from instead of one model.
    public List<HullPieceData> Hull { get; set; } = [];

    // Speed the stages part at, shared by mass.
    public double SeparationSpeed { get; set; } = 1;

    // Nose shape for drag: 0 blunt, 1 a fine ogive.
    public double NoseFineness { get; set; } = 0.5;

    // Length over which the top of the stage tapers to its tip.
    public double NoseLength { get; set; }

    // Deploy group switched on by itself while the stage falls through air alone, and off again once it stops.
    public string? GlideGroup { get; set; }

    // Most throttle its engines keep once it is the lower half of a separation; 0 cuts them.
    public double SeparationThrottle { get; set; }

    // Hot-stage vents that favour one side move the push of exhaust on the top this far off the axis, towards this azimuth.
    public double BlastOffset { get; set; }

    public double BlastAzimuthDeg { get; set; }

    public CatchData? Catch { get; set; }

    public LimitData Limits { get; set; } = new();

    public ThermalData Thermal { get; set; } = new();

    public OnboardCameraData? Camera { get; set; }

}

// A camera bolted to a stage, in the vehicle frame from the stage's base.
public sealed class OnboardCameraData {

    public double[] Position { get; set; } = [];

    // The point it looks at, and which way is up in its picture.
    public double[] Target { get; set; } = [];

    public double[] Up { get; set; } = [0, 1, 0];

    public double FovDeg { get; set; } = 80;

}

// Something about a flight that comes true at some point.
public sealed class ConditionData {

    // propellant, altitude, height (over the ground), apogee, speed, time, pressure, load, engines, arrival (seconds until a landing ends).
    public string Of { get; set; } = "";

    // propellant and engines: whose.
    public string? Stage { get; set; }

    public double Value { get; set; }

    // Whether it holds above the value rather than at or below it.
    public bool Above { get; set; }

}

public sealed class SequenceActionData {

    // ignite, shutdown, release, separate, jettison, deploy, stow, mode, engines, throttle, step, next, manual, pad.
    public string Do { get; set; } = "";

    public string? Stage { get; set; }

    // jettison and deploy: the group. mode: the engine mode's name. pad: the channel of the launch mount, if it has it.
    public string? Group { get; set; }

    // pad: where the channel goes, 0 to 1. throttle: the share of the lever's setting that the stage's engines run at. engines: how many of them.
    public double To { get; set; } = 1;

    // Seconds after the step is pressed.
    public double Delay { get; set; }

    // separate and jettison: the phase that what leaves takes up, if not the one the vessel's own names.
    public string? Phase { get; set; }

    // separate: the pilot goes with the lower half.
    public bool FocusLower { get; set; }

}

// Something the pilot wants done whenever it comes true, on top of the flight plan. Each runs once.
public sealed class RuleData {

    public string Name { get; set; } = "";

    // Whichever vessel carries this stage minds it, and only in this phase if it names one.
    public string Stage { get; set; } = "";

    public string? Phase { get; set; }

    public ConditionData When { get; set; } = new();

    public List<SequenceActionData> Then { get; set; } = [];

}

public sealed class SequenceStepData {

    public string Name { get; set; } = "";

    // Seconds the assist waits before pressing it, from the start of the phase or the step before.
    public double After { get; set; }

    // What it waits for instead of the program's own cue.
    public ConditionData? When { get; set; }

    public List<SequenceActionData> Actions { get; set; } = [];

}
