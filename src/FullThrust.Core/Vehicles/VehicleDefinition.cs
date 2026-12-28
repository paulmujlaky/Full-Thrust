using Brutal.Numerics;
using FullThrust.Core.Flight;

namespace FullThrust.Core.Vehicles;

public sealed class EngineDefinition {

    public const double StandardGravity = 9.80665;

    public const double SeaLevelPressure = 101325;

    public const double SeaLevelDensity = 1.225;

    public EngineDefinition(EngineData data) {

        Data = data;
        ExitArea = Math.PI * data.ExitDiameter * data.ExitDiameter / 4;
        MassFlow = data.ThrustVacuum / (data.IspVacuum * StandardGravity);

        // Thrust falls linearly with ambient pressure; a published sea-level figure fixes the slope, else the exit area does.
        PressureLoss = data.ThrustSeaLevel > 0 ? (data.ThrustVacuum - data.ThrustSeaLevel) / SeaLevelPressure : ExitArea;

        if (data.ChamberPressure <= 0 || data.Exhaust.Length == 0) {

            throw new InvalidDataException($"Engine '{data.Id}' needs a chamberPressure and an exhaust profile.");

        }

        // Vacuum thrust is exit pressure times exit area times (1 + gamma M^2), and the nozzle's isentropic expansion ties that pressure
        // to the chamber's; the two together give the exit Mach number. The left side falls steadily with M above 1, so bisect.
        var target = data.ThrustVacuum / (ExitArea * data.ChamberPressure);
        var low = 1.0;
        var high = 12.0;

        for (var i = 0; i < 48; i++) {

            var mach = 0.5 * (low + high);

            if (Expansion(mach) * (1 + ExhaustGamma * mach * mach) > target) {

                low = mach;

            } else {

                high = mach;

            }

        }

        ExitMach = 0.5 * (low + high);
        ExitPressure = data.ChamberPressure * Expansion(ExitMach);

    }

    // Ratio of specific heats of hot combustion products, near enough for every propellant here.
    public const double ExhaustGamma = 1.2;

    // Static over chamber pressure of a flow expanded to a Mach number.
    private static double Expansion(double mach) => Math.Pow(1 + 0.5 * (ExhaustGamma - 1) * mach * mach, -ExhaustGamma / (ExhaustGamma - 1));

    // Pascals and Mach number of the exhaust at the nozzle exit at full throttle.
    public double ExitPressure { get; }

    public double ExitMach { get; }

    // Below about this share of the air's pressure the flow tears off the nozzle's wall, first here and then there.
    public const double Tearing = 0.25;

    // Pascals of air in which the nozzle no longer runs full and its bell is shaken apart.
    public double SeparationPressure => ExitPressure * Data.Lip / Tearing;

    // Mach number the jet reaches once it has settled to an ambient pressure, at a throttle level; shock cells scale with it.
    public double JetMach(double pressure, double level) {

        var ratio = Math.Max(Data.ChamberPressure * level / Math.Max(pressure, 1e-3), 1.0);

        return Math.Sqrt(Math.Max(2 / (ExhaustGamma - 1) * (Math.Pow(ratio, (ExhaustGamma - 1) / ExhaustGamma) - 1), 0));

    }

    // Ratio of nozzle exit pressure (at current throttle) to ambient pressure; < 1 over-expanded, > 1 under-expanded.
    public double ExpansionRatio(double pressure, double throttle) => ExitPressure * Math.Max(throttle, 0.01) / Math.Max(pressure, 1e-3);

    // Normalized atmospheric thinning for plume curves: 0 at sea-level matched/over-expanded flow to 1 in deep vacuum.
    public double Thinning(double pressure, double throttle) => Math.Clamp(Math.Log10(Math.Max(ExpansionRatio(pressure, throttle), 1.0)) / 4.0, 0.0, 1.0);

    // Prandtl-Meyer first shock-cell wavelength in metres, scaling with expanded jet diameter and sqrt(M_j^2 - 1).
    public double ShockCellSpacing(double pressure, double throttle) {

        var ratio = ExpansionRatio(pressure, throttle);
        var mach = JetMach(pressure, throttle);
        var diameter = Data.ExitDiameter * Math.Sqrt(Math.Clamp(ratio, 0.55, 3.2));

        return 1.306 * diameter * Math.Sqrt(Math.Max(mach * mach - 1.0, 0.08));

    }

    // Kelvins of a glowing skirt, so many seconds into a burn at a level or after one that ended at it.
    public double SkirtHeat(double clock, double level, bool burning) {

        const double Warming = 9;
        const double Cold = 290;

        // Seconds in which a thin sheet at 1000 K would lose its heat if it kept glowing as hard.
        const double Cooling = 14;

        var settled = Data.Glow * Math.Pow(Math.Clamp(level, 0, 1), 0.25);

        if (settled <= Cold) {

            return Cold;

        }

        if (burning) {

            return Cold + (settled - Cold) * (1 - Math.Exp(-Math.Max(clock, 0) / Warming));

        }

        return Math.Max(1000 * Math.Pow(Math.Pow(settled / 1000, -3) + 3 * Math.Max(clock, 0) / Cooling, -1.0 / 3), Cold);

    }

    public EngineData Data { get; }

    public double ExitArea { get; }

    // kg/s at full throttle.
    public double MassFlow { get; }

    // Newtons lost per pascal of ambient pressure.
    public double PressureLoss { get; }

    public double OxidizerShare => Data.MixtureRatio / (1 + Data.MixtureRatio);

    // A solid motor: lit once, it burns to its end however the lever stands.
    public bool Solid => Data.Grain.Length > 0;

    // Of its full thrust, what it makes on average until it is empty.
    public double Share => Solid ? (Data.Grain.Length - 1) / Data.Grain.Zip(Data.Grain.Skip(1), (a, b) => 2 / Math.Max(a + b, 0.05)).Sum() : 1;

    // Share of full thrust a solid motor's grain makes with this much of it burnt.
    public double GrainAt(double burnt) {

        var at = Math.Clamp(burnt, 0, 1) * (Data.Grain.Length - 1);
        var i = Math.Min((int)at, Data.Grain.Length - 2);

        return double.Lerp(Data.Grain[i], Data.Grain[i + 1], at - i);

    }

    // Full-throttle thrust against an ambient pressure; never negative, as a vacuum nozzle at sea level would otherwise be.
    public double ThrustAt(double pressure) => Math.Max(0, Data.ThrustVacuum - PressureLoss * pressure);

}

// One engine on the vehicle.
public sealed class EngineSlot {

    public required int Index { get; init; }

    public required int Stage { get; init; }

    public required EngineDefinition Engine { get; init; }

    public required string Group { get; init; }

    public TroubleData? Trouble { get; init; }

    // Gimbal pivot in the vehicle frame, and the mount's turn about the axis.
    public required double3 Position { get; init; }

    public required double Azimuth { get; init; }

    public required bool Gimbal { get; init; }

    // Unit vector it pushes along with its gimbal at rest.
    public double3 Axis { get; init; } = double3.UnitY;

    // The same once it has swung by a small rotation.
    public double3 Push(double3 gimbal) => double3.Normalize(Axis + double3.Cross(gimbal, Axis));

}

// The motor of a part, its nozzles as the middle of each exit and the way it blows, in the vehicle frame.
public sealed class MotorSlot {

    private const double Rise = 0.06;
    private const double Fall = 0.3;

    public required EngineSlot Slot { get; init; }

    public required double Seconds { get; init; }

    public required (double3 Exit, double3 Axis)[] Nozzles { get; init; }

    public double Ends => Seconds + 0.5 * (Rise + Fall);

    // Share of full thrust some seconds after it lights; adds up to its seconds.
    public double Level(double time) => Math.Clamp(Math.Min(time / Rise, (Ends - time) / Fall), 0, 1);

}

// One placed part: a leg, a fin, a fairing half.
public sealed class PartSlot {

    public required int Index { get; init; }

    public required int Stage { get; init; }

    public required PartData Data { get; init; }

    // The part's id with its ordinal on the ring, e.g. leg.2.
    public required string Name { get; init; }

    public required double3 Position { get; init; }

    public required doubleQuat Rotation { get; init; }

    public required double Azimuth { get; init; }

    public MotorSlot? Motor { get; init; }

    // Per motion, the slot an aim motion points at; -1 otherwise.
    public required int[] Targets { get; init; }

    // The slot that carries it along, or -1.
    public int On { get; set; } = -1;

    public MotionData? Steer => Data.Motions.Find(m => m.Kind == "steer");

    // Radians either side of neutral; 0 when it does not steer.
    public required double SteerRange { get; init; }

}

public sealed class TankDefinition {

    public required int Stage { get; init; }

    public required string Propellant { get; init; }

    public required double Capacity { get; init; }

    // Vehicle frame.
    public required double Bottom { get; init; }

    public required double Top { get; init; }

    public required double Radius { get; init; }

    public required bool Reserve { get; init; }

    // Holds gas for the thrusters and no liquid.
    public required bool Bottle { get; init; }

    public required PropellantData Contents { get; init; }

}

public enum PortKind {

    Steer,
    Bleed,
    Dump,
    Brake,

}

// One hole in the hull that gas or propellant leaves by.
public sealed class PortSlot {

    public required int Stage { get; init; }

    public required int Tank { get; init; }

    public required PortKind Kind { get; init; }

    // Vehicle frame; the direction is the gas's.
    public required double3 Position { get; init; }

    public required double3 Direction { get; init; }

    // Of the throat.
    public required double Radius { get; init; }

    public double Area => Math.PI * Radius * Radius;

}

public sealed class StageDefinition {

    public required int Index { get; init; }

    public required StageData Data { get; init; }

    public required int[] Engines { get; init; }

    public required int[] Parts { get; init; }

    public required int[] Tanks { get; init; }

    // Those its engines draw on, its own first.
    public required int[] Sources { get; init; }

    // Where its axis meets the plane through the vehicle's origin.
    public required double3 Axis { get; init; }

    // Strapped to the side of the stage after it rather than standing under it.
    public bool Side => Axis != double3.Zero && !Data.Rides;

    // Of its collar in the vehicle frame, with +Y out of its face.
    public (double3 Position, doubleQuat Rotation) Collar => Data.Dock is { } dock ? (Origin + new double3(dock.Off[0], dock.Height, dock.Off[1]), Space.SpaceMath.FromTo(double3.UnitY, double3.Normalize(new double3(dock.Faces[0], dock.Faces[1], dock.Faces[2])))) : (Origin, doubleQuat.Identity);

    // Lowest point of its deployed legs above its base, usually below it, and how far out they stand; zero without any.
    public double Foot { get; set; }

    public double Stance { get; set; }

    public double Base => Data.Base;

    // The middle of its foot in the vehicle frame.
    public double3 Origin => new(Axis.X, Data.Base, Axis.Z);

    public double Top => Data.Base + Data.Length;

    public double Radius => Data.Diameter / 2;

    // Width of the body at a height in the vehicle frame, narrowing along the nose.
    public double WidthAt(double y) {

        var along = Data.NoseLength > 0 ? Math.Clamp((y - Top) / Data.NoseLength + 1, 0, 1) : 0;

        return Data.Diameter * (1 - along * along);

    }

}

// A vehicle resolved from its file: rings expanded into placed engines and parts, references checked.
public sealed class VehicleDefinition {

    private VehicleDefinition(VehicleData data, StageDefinition[] stages, EngineSlot[] engines, PartSlot[] parts, TankDefinition[] tanks, PortSlot[] ports) {

        Crowns = [.. parts.Where(p => p.Data.Body is not null).Select(p => p.Index)];
        Groups = [.. parts.SelectMany(p => p.Data.Motions.SelectMany(m => new[] { m.Group, m.Requires }).Append(p.Data.Surface?.Requires).Append(p.Data.Foot?.Requires).Append(p.Data.Parachute?.Group)).Where(g => !string.IsNullOrEmpty(g)).Select(g => g!).Distinct()];
        Data = data;
        Stages = stages;
        Engines = engines;
        Parts = parts;
        Tanks = tanks;
        Ports = ports;

        Lopsided = Array.Exists(engines, e => e.Axis != double3.UnitY) || Array.Exists(stages, s => s.Data.Rides);

        MeasureLegs();

    }

    // Pushed from beside its middle, so that its engines have to lean to hold it.
    public bool Lopsided { get; }

    // Where the legs reach once they are out, which takes placing every part as it will be then.
    private void MeasureLegs() {

        if (!Array.Exists(Parts, p => p.Data.Foot is not null)) {

            return;

        }

        var standing = new Vessel(this, 0, 0, "");

        Array.Fill(standing.Parts, true);
        Array.Fill(standing.GroupTarget, 1);
        Array.Fill(standing.GroupFraction, 1);
        standing.UpdatePoses(0);

        foreach (var part in Parts) {

            if (part.Data.Foot is not { } foot) {

                continue;

            }

            var stage = Stages[part.Stage];
            var point = standing.PartPoses[part.Index].Position + standing.PartPoses[part.Index].Rotation * Vector(foot.Point, "foot point") - stage.Axis;

            stage.Foot = Math.Min(stage.Foot, point.Y - stage.Base);
            stage.Stance = Math.Max(stage.Stance, Math.Sqrt(point.X * point.X + point.Z * point.Z));

        }

    }

    public VehicleData Data { get; }

    public string Id => Data.Id;

    public string Name => Data.Name;

    public StageDefinition[] Stages { get; }

    public EngineSlot[] Engines { get; }

    public PartSlot[] Parts { get; }

    // Those of them that stand on top of a stage.
    public int[] Crowns { get; }

    public TankDefinition[] Tanks { get; }

    public PortSlot[] Ports { get; }

    // Everything that deploys together: legs, fins, flaps.
    public string[] Groups { get; }

    public int GroupIndex(string? name) => string.IsNullOrEmpty(name) ? -1 : Array.IndexOf(Groups, name);

    public int PhaseIndex(string? id) => string.IsNullOrEmpty(id) ? -1 : Data.Phases.FindIndex(p => p.Id == id);

    public double Height => Stages.Max(s => s.Data.Abroad is null ? s.Top : 0);

    // What stands on a stage and meets the air in its place; `there` says which parts still are, and leaving it out means all.
    public Crown? CrownOn(int stage, bool[]? there = null) {

        var found = (Crown?)null;

        foreach (var p in Crowns) {

            var slot = Parts[p];

            if (there?[p] != false && slot.Stage == stage && slot.Data.Body is { } body && (found is not { } other || body.Diameter / 2 > other.Radius)) {

                found = new Crown(slot.Position.Y, body.Length, body.Diameter / 2, body.NoseLength, body.NoseFineness, body.Outline);

            }

        }

        return found;

    }

    public int StageIndex(string id) => Array.FindIndex(Stages, s => s.Data.Id == id);

    public double LiftoffMass => Stages.Where(s => s.Data.Abroad is null).Sum(s => s.Data.DryMass) + Tanks.Sum(t => t.Bottle ? 0 : t.Capacity) + Parts.Sum(p => p.Data.Mass);

    private static MotorSlot Place(MotorData motor, int stage, double3 foot, double turn) {

        var nozzles = new (double3 Exit, double3 Axis)[motor.Count];
        var cant = motor.CantDeg * Math.PI / 180;

        for (var i = 0; i < nozzles.Length; i++) {

            var azimuth = turn + (motor.PhaseDeg + 360.0 * i / motor.Count) * Math.PI / 180;

            nozzles[i] = (foot + OnRing(motor.RingRadius, azimuth, motor.Y), OnRing(Math.Sin(cant), azimuth, -Math.Cos(cant)));

        }

        return new MotorSlot {

            Seconds = motor.Seconds,
            Nozzles = nozzles,

            Slot = new EngineSlot {

                Index = -1,
                Stage = stage,
                Engine = new EngineDefinition(motor.Engine),
                Group = "",
                Position = foot,
                Azimuth = turn,
                Gimbal = false,

            },

        };

    }

    public static double3 OnRing(double radius, double azimuth, double y) => new(radius * Math.Cos(azimuth), y, -radius * Math.Sin(azimuth));

    public static doubleQuat AboutAxis(double azimuth) => doubleQuat.CreateFromAxisAngle(double3.UnitY, azimuth);

    public static double3 Vector(double[] values, string what) {

        return values is [var x, var y, var z] ? new double3(x, y, z) : throw new InvalidDataException($"{what} needs three numbers.");

    }

    public static VehicleDefinition Build(VehicleData data) {

        if (string.IsNullOrWhiteSpace(data.Id) || data.Stages.Count == 0) {

            throw new InvalidDataException("A vehicle needs an id and at least one stage.");

        }

        var engineTypes = new Dictionary<string, EngineDefinition>();

        foreach (var engine in data.Engines) {

            if (engine.ThrustVacuum <= 0 || engine.IspVacuum <= 0) {

                throw new InvalidDataException($"{data.Id}: engine '{engine.Id}' needs a vacuum thrust and specific impulse.");

            }

            engineTypes[engine.Id] = new EngineDefinition(engine);

        }

        var stages = new StageDefinition[data.Stages.Count];
        var engines = new List<EngineSlot>();
        var parts = new List<PartSlot>();
        var tanks = new List<TankDefinition>();
        var ports = new List<PortSlot>();

        for (var s = 0; s < stages.Length; s++) {

            var stage = data.Stages[s];
            var where = $"{data.Id}: stage '{stage.Id}'";
            var firstEngine = engines.Count;
            var firstPart = parts.Count;
            var firstTank = tanks.Count;
            var axis = stage.Axis is [var x, var z] ? new double3(x, 0, z) : throw new InvalidDataException($"{where} axis needs two numbers.");

            foreach (var mount in stage.Engines) {

                if (!engineTypes.TryGetValue(mount.Engine, out var type)) {

                    throw new InvalidDataException($"{where} mounts an unknown engine '{mount.Engine}'.");

                }

                for (var i = 0; i < mount.Count; i++) {

                    var azimuth = (mount.PhaseDeg + 360.0 * i / mount.Count) * Math.PI / 180;

                    engines.Add(new EngineSlot {

                        Index = engines.Count,
                        Stage = s,
                        Engine = type,
                        Group = mount.Group,
                        Trouble = stage.Trouble.GetValueOrDefault(mount.Group),
                        Position = axis + OnRing(mount.RingRadius, azimuth, stage.Base + mount.Y),
                        Azimuth = azimuth,
                        Gimbal = mount.Gimbal && type.Data.GimbalDeg > 0,
                        Axis = double3.Normalize(Vector(mount.Push, $"{where}: engine push")),

                    });

                }

            }

            foreach (var mode in stage.EngineModes) {

                foreach (var group in mode.Groups) {

                    if (!stage.Engines.Any(m => m.Group == group)) {

                        throw new InvalidDataException($"{where}: engine mode '{mode.Name}' names an unknown group '{group}'.");

                    }

                }

            }

            foreach (var part in stage.Parts) {

                var extra = Vector(part.RotationDeg, $"{where}: part '{part.Id}' rotationDeg") * (Math.PI / 180);
                var turn = doubleQuat.CreateFromAxisAngle(double3.UnitY, extra.Y) * doubleQuat.CreateFromAxisAngle(double3.UnitX, extra.X) * doubleQuat.CreateFromAxisAngle(double3.UnitZ, extra.Z);

                for (var i = 0; i < part.Count; i++) {

                    var azimuth = (part.PhaseDeg + 360.0 * i / part.Count) * Math.PI / 180;

                    parts.Add(new PartSlot {

                        Index = parts.Count,
                        Stage = s,
                        Data = part,
                        Name = part.Count > 1 ? $"{part.Id}.{i}" : part.Id,
                        Position = part.At is [var atX, var atY, var atZ] ? axis + new double3(atX, stage.Base + atY, atZ) : axis + OnRing(part.RingRadius, azimuth, stage.Base + part.Y),
                        Rotation = doubleQuat.Normalize(AboutAxis(azimuth) * turn),
                        Azimuth = azimuth,
                        Motor = part.Motor is { } motor ? Place(motor, s, axis + OnRing(part.RingRadius, azimuth, stage.Base + part.Y), azimuth) : null,
                        Targets = new int[part.Motions.Count],
                        SteerRange = (part.Motions.Find(m => m.Kind == "steer")?.RangeDeg ?? 0) * Math.PI / 180,

                    });

                }

            }

            // An aimed part points at the target with the same ordinal on its ring.
            for (var p = firstPart; p < parts.Count; p++) {

                var slot = parts[p];

                if (slot.Data.On is { } carrier) {

                    slot.On = parts.FindIndex(firstPart, other => other.Data.Id == carrier);

                    if (slot.On < 0 || slot.On >= p) {

                        throw new InvalidDataException($"{where}: part '{slot.Data.Id}' has to come after '{carrier}', which carries it.");

                    }

                }

                var ordinal = p - parts.FindIndex(firstPart, other => other.Data == slot.Data);

                for (var m = 0; m < slot.Data.Motions.Count; m++) {

                    var motion = slot.Data.Motions[m];

                    slot.Targets[m] = -1;

                    if (motion.Kind != "aim") {

                        continue;

                    }

                    var first = parts.FindIndex(firstPart, other => other.Data.Id == motion.Target);

                    if (first < 0) {

                        throw new InvalidDataException($"{where}: part '{slot.Data.Id}' aims at an unknown part '{motion.Target}'.");

                    }

                    slot.Targets[m] = first + Math.Min(ordinal, parts[first].Data.Count - 1);

                }

            }

            foreach (var tank in stage.Tanks) {

                if (data.Propellants.Find(p => p.Name == tank.Propellant) is not { } contents) {

                    throw new InvalidDataException($"{where} holds an unknown propellant '{tank.Propellant}'.");

                }

                if (tank.Top <= tank.Bottom || tank.Mass <= 0) {

                    throw new InvalidDataException($"{where}: the {tank.Propellant} tank needs a mass and a top above its bottom.");

                }

                tanks.Add(new TankDefinition { Stage = s, Propellant = tank.Propellant, Capacity = tank.Mass, Bottom = stage.Base + tank.Bottom, Top = stage.Base + tank.Top, Radius = (tank.Diameter > 0 ? tank.Diameter : stage.Diameter) / 2, Reserve = tank.Reserve || tank.Bottle, Bottle = tank.Bottle, Contents = tank.Foamed ? contents with { Cold = false } : contents });

            }

            foreach (var port in stage.Rcs?.Ports ?? []) {

                ports.AddRange(Place(port, s, axis + new double3(0, stage.Base, 0), tanks, firstTank, where));

            }

            stages[s] = new StageDefinition {

                Index = s,
                Data = stage,
                Axis = axis,
                Engines = [.. Enumerable.Range(firstEngine, engines.Count - firstEngine)],
                Parts = [.. Enumerable.Range(firstPart, parts.Count - firstPart)],
                Tanks = [.. Enumerable.Range(firstTank, tanks.Count - firstTank)],
                Sources = [.. Enumerable.Range(firstTank, tanks.Count - firstTank).Concat(tanks.Select((_, t) => t).Where(t => stage.Feed is { } feed && data.Stages[tanks[t].Stage].Id == feed))],
            };

            foreach (var engine in stages[s].Engines) {

                var type = engines[engine].Engine.Data;

                if (!stages[s].Sources.Any(t => tanks[t].Propellant == type.Oxidizer) || !stages[s].Sources.Any(t => tanks[t].Propellant == type.Fuel)) {

                    throw new InvalidDataException($"{where} has no tank of {type.Oxidizer} or {type.Fuel} for its {type.Id} engines.");

                }

            }

        }

        foreach (var phase in data.Phases) {

            foreach (var id in new[] { phase.Next, phase.Lower }) {

                if (id is not null && !data.Phases.Any(p => p.Id == id)) {

                    throw new InvalidDataException($"{data.Id}: phase '{phase.Id}' leads to an unknown phase '{id}'.");

                }

            }

            foreach (var action in phase.Steps.SelectMany(s => s.Actions)) {

                if (action.Stage is { } id && !data.Stages.Any(s => s.Id == id)) {

                    throw new InvalidDataException($"{data.Id}: phase '{phase.Id}' names an unknown stage '{id}'.");

                }

            }

        }

        foreach (var id in data.Rules.SelectMany(r => r.Then.Select(a => a.Stage).Append(r.Stage).Append(r.When.Stage))) {

            if (id is not null && !data.Stages.Any(s => s.Id == id)) {

                throw new InvalidDataException($"{data.Id}: a rule names an unknown stage '{id}'.");

            }

        }

        return new VehicleDefinition(data, stages, [.. engines], [.. parts], [.. tanks], [.. ports]);

    }

    private static IEnumerable<PortSlot> Place(PortData port, int stage, double3 origin, List<TankDefinition> tanks, int firstTank, string where) {

        var tank = tanks.FindIndex(firstTank, t => t.Propellant == port.Propellant && t.Reserve == port.Reserve);

        if (tank < 0 || port.Diameter <= 0 || !Enum.TryParse<PortKind>(port.Kind, true, out var kind)) {

            throw new InvalidDataException($"{where}: a port needs a kind, a diameter and a tank of the stage to draw on.");

        }

        var position = Vector(port.Position, $"{where}: port position");
        var direction = double3.Normalize(Vector(port.Direction, $"{where}: port direction"));

        for (var side = 1; side >= (port.Mirror ? -1 : 1); side -= 2) {

            yield return new PortSlot {

                Stage = stage,
                Tank = tank,
                Kind = kind,
                Position = origin + new double3(position.X, position.Y, position.Z * side),
                Direction = new double3(direction.X, direction.Y, direction.Z * side),
                Radius = port.Diameter * 0.5,

            };

        }

    }

}
