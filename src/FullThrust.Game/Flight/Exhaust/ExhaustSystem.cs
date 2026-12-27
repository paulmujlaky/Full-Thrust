using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Exhaust;

// Live tuning and environment overrides, set by launch options.
public sealed class ExhaustDebugSettings {

    public bool OverrideAtmosphere;

    // 0 at sea level (~101 kPa) .. 1 in deep vacuum (~0.001 Pa), mapped logarithmically.
    public float AtmosphereThinning;

    // Optional effect id override applied to every active engine (null keeps each engine's own profile).
    public string? EffectOverride;

    public float RadianceScale = 1.0f;

    public float DiamondBoost = 1.0f;

    public float TurbulenceBoost = 1.0f;

    public float MergeDistanceScale = 1.0f;

    public bool ShowEngineLayer = true;

    public bool ShowClusterLayer = true;

    public bool ShowDiamondsLayer = true;

    public bool ShowSheathLayer = true;

    public bool ShowVacuumLayer = true;

    public bool ShowImpingementLayer = true;

    public bool ShowTransients = true;

    public bool ShowDebugBounds;

}

// Collects every burning engine across all vessels, dynamically clusters neighbouring bells, evaluates Waterfall
// controller curves into GPU-ready layers, builds vessel hull SDFs for inter-vessel deflection, traces surface
// strikes for luminous wall-jets and persistent volumetric smoke, and feeds dynamic point lights.
public sealed partial class ExhaustSystem {

    public const int MaxVolumes = 160;
    public const int MaxLayers = 512;
    public const int MaxHulls = 128;
    public const int MaxHullIndices = 512;

    // Past this an exhaust fan is wide and soft enough to be drawn at half size, which Bounds.Z asks for.
    private const float BroadThinning = 0.6f;

    // Mirrors PlumeMaxCurrents in plume_common.glsl.
    public const int MaxCurrents = 8;

    // Pixels down a screen, by which sizes on it are judged whatever the real one has.
    private const double ReferenceHeight = 900;

    // Physical HDR radiance reference calibrated so the plume body shows rich colour, shock cells, and turbulent
    // filaments while Mach-diamond peaks and the throat punch cleanly into HDR bloom.
    private const float BaseRadiance = 3.2e5f;

    // How a plume's length grows with the number of engines feeding it, and how wide their footprint is next to its spread.
    private const float LengthGrowth = 0.42f;
    private const double FootprintFill = 1.75;

    // First shock cells: of the merged column next to its radius, and of one jet next to the linear theory's.
    private const float CollectiveCell = 2.2f;
    private const float SingleCell = 0.55f;

    // Cosine of the angle between swinging and fixed bells up to which they feed one column, and how thin the air is where all feed one fan.
    private const double OneColumn = 0.99996;
    private const double OneFanThinning = 0.7;

    // Length of an ignition or cutoff flash in exit radii, and its light next to a full burn's.
    private const float TransientReach = 16;
    private const float FlareLight = 0.6f;

    // Pascals of exhaust on a stage's end at which its splash is at its brightest.
    private const double SplashFlux = 200_000;

    // The part of an exhaust that shows spreads wider than the part that pushes.
    private const double VisibleSpread = 1.5;

    // Pascals two plumes build up between them where their contact is at its reference brightness, and below which it cannot be seen.
    private const double ContactPressure = 160;
    private const double FaintestContact = 2;

    // Radiance there of its sheets seen face on, in cd/m2, and half their thickness next to the plumes' width.
    private const double ContactRadiance = 900;
    private const double ContactSheet = 0.016;

    private static readonly float4 NoRival = new(-1.0f, -1.0f, 0.0f, 0.0f);

    private struct ActiveEngine {

        public Vessel Vessel;
        public int EngineIndex;
        public int StageIndex;
        public EngineSlot Slot;
        public ExhaustEffectDefinition Effect;
        public double3 WorldExit;
        public double3 WorldAxis;
        public double3 WorldRight;
        public float ExitRadius;
        public float Level;
        public float Throttle;
        public float Thrust;
        public FlameCycle Cycle;
        public int ClusterId;

    }

    // Engines as one jet: Long points where it is widest, Aspect is its narrowest over its widest, Lit counts engines by how hard they burn.
    private readonly record struct Bundle(double3 Exit, double3 Axis, double3 Right, float2 Long, float Radius, float Aspect, float Thrust, float Level, float Throttle, float Lit, float Flare, int Dominant) {

        // Across the axis, two places where an engine is missing from the middle of the rest, and how empty each is.
        public float4 Gaps { get; init; }

        public float2 Empty { get; init; }

    }

    // Where a column meets the ground this frame: how wide it is there, how hard it still blows from 0 to 1, and the thrust behind it.
    public readonly record struct GroundStrike(double3 Point, double3 Normal, int Body, float Radius, float Strength, float Thrust, LaunchPad? Trench);

    private struct HullRecord {

        public int VesselId;
        public int StageIndex;
        public double3 WorldCenter;
        public float BoundRadius;
        public GpuHullSdf Gpu;

    }

    private readonly record struct PartHullBox(float3 LocalCenter, float3 HalfExtents, float CornerRadius, float BoundRadius);

    private sealed class VehicleHullCache {

        public required ModelLibrary.HullSlice[][] StageSlices;
        public required PartHullBox?[] PartBoxes;

    }

    private readonly FlightSimulation _simulation;
    private readonly CelestialSystem _bodies;
    private readonly FloatingOrigin _origin;
    private readonly PointLights _lights;
    private readonly ExhaustEffectCatalog _catalog;
    private readonly FlightController _flight;
    private readonly ModelLibrary _models;
    private readonly Dictionary<EngineData, ExhaustEffectDefinition> _engineEffects = [];

    // Of the vehicle that is flying, worked out when it is first seen.
    private VehicleDefinition? _known;
    private VehicleHullCache? _knownHull;

    private readonly ActiveEngine[] _engines = new ActiveEngine[128];
    private readonly HullRecord[] _hulls = new HullRecord[MaxHulls];
    private readonly GpuPlumeVolume[] _volumes = new GpuPlumeVolume[MaxVolumes];
    private readonly GpuEffectLayer[] _layers = new GpuEffectLayer[MaxLayers];
    private readonly GpuHullSdf[] _gpuHulls = new GpuHullSdf[MaxHulls];
    private readonly int[] _hullIndices = new int[MaxHullIndices];

    private readonly List<GroundStrike> _strikes = [];

    // The strongest fire in a pad's trench this frame.
    private (LaunchPad Pad, GroundStrike Strike, ExhaustEffectDefinition Effect, float Thinning, int Body)? _trenched;

    private readonly GpuPlumeCurrent[] _gpuCurrents = new GpuPlumeCurrent[MaxCurrents];
    private readonly (int Vessel, int Stage, ExhaustColumn Column, float4 Rival)[] _currents = new (int, int, ExhaustColumn, float4)[MaxCurrents];

    private int _volumeCount;
    private int _layerCount;
    private int _hullCount;
    private int _hullIndexCount;
    private int _clusterCount;
    private int _activeEngineCount;
    private int _strikeCount;
    private int _currentCount;

    public ExhaustSystem(
        FlightSimulation simulation,
        CelestialSystem bodies,
        FloatingOrigin origin,
        PointLights lights,
        GasMotions motions,
        ExhaustEffectCatalog catalog,
        FlightController flight,
        ModelLibrary models) {

        _simulation = simulation;
        _bodies = bodies;
        _origin = origin;
        _lights = lights;
        Motions = motions;
        _catalog = catalog;
        _flight = flight;
        _models = models;

    }

    // Picks each engine's exhaust template and takes the hull's profile off the vehicle's meshes.
    private VehicleHullCache Know(VehicleDefinition vehicle) {

        if (vehicle != _known) {

            _known = vehicle;
            _engineEffects.Clear();

            foreach (var slot in vehicle.Engines) {

                _engineEffects[slot.Engine.Data] = _catalog.Find(slot.Engine.Data.Exhaust);

            }

            foreach (var part in vehicle.Parts) {

                if (part.Motor?.Slot.Engine.Data is { } data) {

                    _engineEffects[data] = _catalog.Find(data.Exhaust);

                }

            }

            _knownHull = BuildVehicleHullCache(vehicle, _flight, _models);

        }

        return _knownHull!;

    }

    // Extracts exact tapered frustum slices from each stage's loaded .glb mesh and exact local OBBs from each part mesh,
    // falling back to a smooth parametric cylinder/ogive approximation if no model is bound.
    private static VehicleHullCache BuildVehicleHullCache(VehicleDefinition vehicle, FlightController flight, ModelLibrary models) {

        var stageSlices = new ModelLibrary.HullSlice[vehicle.Stages.Length][];

        for (var s = 0; s < vehicle.Stages.Length; s++) {

            var stage = vehicle.Stages[s];
            var modelIndex = flight.StageModel(vehicle, s);
            var extracted = modelIndex >= 0 ? models.BuildAxisProfile(modelIndex, maxSegments: 7) : [];

            if (extracted.Length > 0) {

                stageSlices[s] = extracted;

            } else {

                stageSlices[s] = BuildParametricStageProfile(stage);

            }

        }

        var partBoxes = new PartHullBox?[vehicle.Parts.Length];

        for (var p = 0; p < vehicle.Parts.Length; p++) {

            var modelIndex = flight.PartModel(vehicle, p);

            if (modelIndex >= 0 && models.TryGetBounds(modelIndex, out var min, out var max)) {

                var half = (max - min) * 0.5f;
                var maxDim = MathF.Max(half.X, MathF.Max(half.Y, half.Z)) * 2.0f;

                // Skip tiny fasteners/greebles; include substantial aero surfaces, flaps, grid fins, legs, and fairings.
                if (maxDim >= 0.45f) {

                    var clampedHalf = new float3(MathF.Max(half.X, 0.08f), MathF.Max(half.Y, 0.08f), MathF.Max(half.Z, 0.08f));
                    var minHalf = MathF.Min(clampedHalf.X, MathF.Min(clampedHalf.Y, clampedHalf.Z));
                    var corner = MathF.Min(minHalf * 0.35f, 0.22f);

                    partBoxes[p] = new PartHullBox((min + max) * 0.5f, clampedHalf, corner, clampedHalf.Length());

                }

            }

        }

        return new VehicleHullCache { StageSlices = stageSlices, PartBoxes = partBoxes };

    }

    private static ModelLibrary.HullSlice[] BuildParametricStageProfile(StageDefinition stage) {

        var len = (float)stage.Data.Length;
        var rad = (float)stage.Radius;

        if (stage.Data.NoseFineness <= 0.35 || len < rad * 2.5f) {

            return [new ModelLibrary.HullSlice(0.0f, rad, len, rad)];

        }

        // Smooth ogive nosecone approximation above the cylindrical tank section.
        var noseLen = MathF.Min(len * 0.34f, rad * 4.2f);
        var bodyTop = len - noseLen;

        return [

            new ModelLibrary.HullSlice(0.0f, rad, bodyTop, rad),
            new ModelLibrary.HullSlice(bodyTop, rad, bodyTop + noseLen * 0.40f, rad * 0.82f),
            new ModelLibrary.HullSlice(bodyTop + noseLen * 0.40f, rad * 0.82f, bodyTop + noseLen * 0.78f, rad * 0.46f),
            new ModelLibrary.HullSlice(bodyTop + noseLen * 0.78f, rad * 0.46f, len, MathF.Max(rad * 0.14f, 0.25f)),

        ];

    }

    public ExhaustEffectCatalog Catalog => _catalog;

    public ExhaustDebugSettings Debug { get; } = new();

    public int EngineStepCount { get; set; } = 12;

    public int ClusterStepCount { get; set; } = 28;

    public int WallJetStepCount { get; set; } = 16;

    public int ContactStepCount { get; set; } = 22;

    public ReadOnlySpan<GpuPlumeVolume> Volumes => _volumes.AsSpan(0, _volumeCount);

    public ReadOnlySpan<GpuEffectLayer> Layers => _layers.AsSpan(0, _layerCount);

    public ReadOnlySpan<GpuHullSdf> Hulls => _gpuHulls.AsSpan(0, _hullCount);

    public ReadOnlySpan<int> HullIndices => _hullIndices.AsSpan(0, _hullIndexCount);

    public ReadOnlySpan<GpuPlumeCurrent> Currents => _gpuCurrents.AsSpan(0, _currentCount);

    public GasMotions Motions { get; }

    public int ActiveEngineCount => _activeEngineCount;

    public int ClusterCount => _clusterCount;

    public int StrikeCount => _strikeCount;

    public IReadOnlyList<GroundStrike> Strikes => _strikes;

    public void Update(double deltaTime, double universalTime, double3 cameraPosition, float cameraFovYRad) {

        _volumeCount = 0;
        _layerCount = 0;
        _hullCount = 0;
        _hullIndexCount = 0;
        _clusterCount = 0;
        _activeEngineCount = 0;
        _strikeCount = 0;
        _currentCount = 0;
        _trenched = null;
        _strikes.Clear();

        var overrideEffect = Debug.EffectOverride is { Length: > 0 } id ? _catalog.TryFind(id) : null;

        CollectVesselHulls();
        CollectActiveEngines(overrideEffect);

        if (_activeEngineCount > 0) {

            CollectCurrents();
            EmitContacts();
            BuildClustersAndVolumes(universalTime, cameraPosition, cameraFovYRad);

            if (_trenched is { } fire) {

                EmitTrenchJets(fire.Pad, fire.Strike, fire.Effect, fire.Thinning, fire.Body, universalTime);

            }

            EmitSplashes();

        }

        EmitHazes(universalTime, cameraPosition);
        EmitBleeds(cameraPosition);
        EmitJets(cameraPosition, cameraFovYRad);

    }

    // A vessel's run of records in Hulls: the slices of its stages from the lowest up, then its parts.
    public (int First, int Count) HullsOf(Vessel vessel) {

        var first = 0;

        while (first < _hullCount && _hulls[first].VesselId != vessel.Id) {

            first++;

        }

        var end = first;

        while (end < _hullCount && _hulls[end].VesselId == vessel.Id) {

            end++;

        }

        return (first, end - first);

    }

    // Builds accurate multi-slice hull frustums and live-transformed part OBBs (flaps, grid fins, legs) for every vessel.
    private void CollectVesselHulls() {

        var vessels = _simulation.Vessels;

        for (var v = 0; v < vessels.Count && _hullCount < MaxHulls; v++) {

            var vessel = vessels[v];
            var vehicle = vessel.Vehicle;

            var cache = Know(vehicle);

            // Stage fuselage / ogive / interstage frustum slices extracted from each stage's visual mesh.
            for (var s = 0; s < vessel.Stages.Length && _hullCount < MaxHulls; s++) {

                if (!vessel.Stages[s]) {

                    continue;

                }

                var stage = vehicle.Stages[s];
                var slices = cache.StageSlices[s];
                var wrapThick = MathF.Max((float)stage.Radius * 0.26f, 0.65f);

                for (var k = 0; k < slices.Length && _hullCount < MaxHulls; k++) {

                    var slice = slices[k];
                    var aftLocal = stage.Origin + new double3(0, slice.Y0, 0);
                    var foreLocal = stage.Origin + new double3(0, slice.Y1, 0);
                    var aftWorld = vessel.Position + vessel.Rotation * aftLocal;
                    var foreWorld = vessel.Position + vessel.Rotation * foreLocal;
                    var maxR = MathF.Max(slice.R0, slice.R1);
                    var halfLen = MathF.Abs(slice.Y1 - slice.Y0) * 0.5f;
                    var center = (aftWorld + foreWorld) * 0.5;
                    var bound = MathF.Sqrt(halfLen * halfLen + maxR * maxR);

                    // Gently round top nose tips and domes for smooth normal wrapping.
                    var roundness = (k == slices.Length - 1 && slice.R1 < slice.R0 * 0.65f) ? MathF.Min(slice.R1 * 0.45f, 0.35f) : 0.0f;

                    var gpu = new GpuHullSdf {

                        Aft = new float4(_origin.ToLocal(aftWorld), MathF.Max(slice.R0 - roundness, 0.05f)),
                        Fore = new float4(_origin.ToLocal(foreWorld), MathF.Max(slice.R1 - roundness, 0.05f)),
                        Extra = new float4(roundness, 0.0f, 0.0f, 0.0f),
                        Meta = new float4(1.0f, wrapThick, 0.0f, 0.0f),

                    };

                    _hulls[_hullCount] = new HullRecord {

                        VesselId = vessel.Id,
                        StageIndex = s,
                        WorldCenter = center,
                        BoundRadius = bound,
                        Gpu = gpu,

                    };

                    _gpuHulls[_hullCount] = gpu;
                    _hullCount++;

                }

            }

            // Live-posed part OBBs (grid fins, flaps, landing legs, fairings) so exhaust wraps accurately around moving surfaces.
            for (var p = 0; p < vessel.Parts.Length && _hullCount < MaxHulls; p++) {

                if (!vessel.Parts[p] || cache.PartBoxes[p] is not { } box) {

                    continue;

                }

                var slot = vehicle.Parts[p];
                var pose = vessel.PartPoses[p];
                var partRot = doubleQuat.Normalize(vessel.Rotation * pose.Rotation);
                var localCenter = new double3(box.LocalCenter.X, box.LocalCenter.Y, box.LocalCenter.Z);
                var worldCenter = vessel.Position + vessel.Rotation * (pose.Position + pose.Rotation * localCenter);
                var axisX = SpaceMath.ToFloat(double3.Normalize(partRot * double3.UnitX));
                var axisY = SpaceMath.ToFloat(double3.Normalize(partRot * double3.UnitY));
                var innerHalf = new float3(
                    MathF.Max(box.HalfExtents.X - box.CornerRadius, 0.03f),
                    MathF.Max(box.HalfExtents.Y - box.CornerRadius, 0.03f),
                    MathF.Max(box.HalfExtents.Z - box.CornerRadius, 0.03f));

                var wrapThick = Math.Clamp(box.BoundRadius * 0.32f, 0.35f, 0.95f);

                var gpu = new GpuHullSdf {

                    Aft = new float4(_origin.ToLocal(worldCenter), innerHalf.X),
                    Fore = new float4(axisX, innerHalf.Y),
                    Extra = new float4(axisY, innerHalf.Z),
                    Meta = new float4(0.85f, wrapThick, 1.0f, box.CornerRadius),

                };

                _hulls[_hullCount] = new HullRecord {

                    VesselId = vessel.Id,
                    StageIndex = slot.Stage,
                    WorldCenter = worldCenter,
                    BoundRadius = box.BoundRadius,
                    Gpu = gpu,

                };

                _gpuHulls[_hullCount] = gpu;
                _hullCount++;

            }

        }

    }

    private void CollectActiveEngines(ExhaustEffectDefinition? overrideEffect) {

        var vessels = _simulation.Vessels;

        for (var v = 0; v < vessels.Count; v++) {

            var vessel = vessels[v];
            var vehicle = vessel.Vehicle;

            CollectMotor(vessel, overrideEffect);

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (!vessel.Stages[s]) {

                    continue;

                }

                var stage = vehicle.Stages[s];

                foreach (var e in stage.Engines) {

                    var state = vessel.Engines[e];
                    var slot = vehicle.Engines[e];
                    var effect = overrideEffect ?? _engineEffects[slot.Engine.Data];
                    var level = (float)(state.Level * state.Throttle);
                    var cycle = CycleOf(state, slot, effect);

                    // A cold engine shows nothing; one lighting or dying does before and after it pushes.
                    if (level <= 0.005f && cycle.Flare <= 0.0f) {

                        continue;

                    }

                    if (_activeEngineCount >= _engines.Length) {

                        return;

                    }

                    var (worldExit, worldAxis) = BellOf(vessel, e);
                    var worldRight = double3.Normalize(double3.Cross(worldAxis, vessel.Rotation * double3.UnitZ));

                    _engines[_activeEngineCount++] = new ActiveEngine {

                        Vessel = vessel,
                        EngineIndex = e,
                        StageIndex = s,
                        Slot = slot,
                        Effect = effect,
                        WorldExit = worldExit,
                        WorldAxis = worldAxis,
                        WorldRight = worldRight,
                        ExitRadius = (float)(slot.Engine.Data.ExitDiameter * 0.5),
                        Level = level,
                        Throttle = (float)state.Throttle,
                        Thrust = (float)state.Thrust,
                        Cycle = cycle,
                        ClusterId = -1,

                    };

                }

            }

        }

    }

    // The nozzles of a part that flies off on its own motor.
    private void CollectMotor(Vessel vessel, ExhaustEffectDefinition? overrideEffect) {

        if (vessel.Motor is not { } motor || motor.Level(vessel.MotorClock) is not (> 0.005 and var level)) {

            return;

        }

        for (var n = 0; n < motor.Nozzles.Length && _activeEngineCount < _engines.Length; n++) {

            var axis = vessel.Rotation * motor.Nozzles[n].Axis;

            _engines[_activeEngineCount++] = new ActiveEngine {

                Vessel = vessel,
                EngineIndex = n,
                StageIndex = motor.Slot.Stage,
                Slot = motor.Slot,
                Effect = overrideEffect ?? _engineEffects[motor.Slot.Engine.Data],
                WorldExit = vessel.Position + vessel.Rotation * motor.Nozzles[n].Exit,
                WorldAxis = axis,
                WorldRight = double3.Normalize(double3.Cross(axis, vessel.Rotation * double3.UnitZ)),
                ExitRadius = (float)(motor.Slot.Engine.Data.ExitDiameter * 0.5),
                Level = (float)level,
                Throttle = 1,
                Thrust = (float)(level * motor.Slot.Engine.Data.ThrustVacuum),
                Cycle = FlameCycle.Steady,
                ClusterId = -1,

            };

        }

    }

    // The exhaust of every burning stage as the momentum it carries, which decides where plumes blowing against each other balance.
    private void CollectCurrents() {

        foreach (var vessel in _simulation.Vessels) {

            for (var s = 0; s < vessel.Stages.Length && _currentCount < MaxCurrents; s++) {

                if (vessel.Thrust <= 0 || !ExhaustColumn.TryFrom(vessel, s, out var column)) {

                    continue;

                }

                column = column with { Spread = column.Spread * VisibleSpread };

                _gpuCurrents[_currentCount] = new GpuPlumeCurrent {

                    ExitRadius = new float4(_origin.ToLocal(column.Exit), (float)column.Radius),
                    AxisSpread = new float4(SpaceMath.ToFloat(column.Axis), (float)column.Spread),
                    Force = new float4((float)Math.Log(column.Thrust / Math.PI), 0.0f, 0.0f, 0.0f),

                };

                _currents[_currentCount++] = (vessel.Id, s, column, NoRival);

            }

        }

    }

    private float4 RivalOf(int vessel, int stage) {

        for (var i = 0; i < _currentCount; i++) {

            if (_currents[i].Vessel == vessel && _currents[i].Stage == stage) {

                return _currents[i].Rival;

            }

        }

        return NoRival;

    }

    // The glowing sheets between plumes of different vessels that blow against each other. Each plume gives way to whichever other presses on it hardest.
    private void EmitContacts() {

        Span<double> hardest = stackalloc double[MaxCurrents];

        hardest.Clear();

        for (var a = 0; a < _currentCount; a++) {

            for (var b = a + 1; b < _currentCount; b++) {

                var first = _currents[a].Column;
                var second = _currents[b].Column;

                if (_currents[a].Vessel == _currents[b].Vessel) {

                    continue;

                }

                var pressure = first.Meet(second, out var point);

                if (pressure < FaintestContact) {

                    continue;

                }

                if (pressure > hardest[a]) {

                    hardest[a] = pressure;
                    _currents[a].Rival = new float4(a, b, ShadeDepth(first, second, point), 0.0f);

                }

                if (pressure > hardest[b]) {

                    hardest[b] = pressure;
                    _currents[b].Rival = new float4(b, a, ShadeDepth(second, first, point), 0.0f);

                }

                if (Debug.ShowImpingementLayer && _volumeCount < MaxVolumes) {

                    EmitContact(a, b, point, pressure);

                }

            }

        }

    }

    // Depth from an exhaust's apex, midway between the contact and the other's bells, by which all of it that will be turned aside has been.
    private static float ShadeDepth(in ExhaustColumn own, in ExhaustColumn rival, double3 point) {

        var contact = double3.Dot(point - own.Apex, own.Axis);
        var bells = double3.Dot(rival.Exit - own.Apex, own.Axis);

        return (float)(bells > contact ? (contact + bells) * 0.5 : contact * 1.3);

    }

    private void EmitContact(int a, int b, double3 point, double pressure) {

        var first = _currents[a].Column;
        var second = _currents[b].Column;

        first.LogFlux(point, out var flow);
        second.LogFlux(point, out var against);

        var width = (float)Math.Min(WidthAt(first, point), WidthAt(second, point));
        var brightness = Math.Min(Math.Pow(pressure / ContactPressure, 0.6), 1.5) * Math.Clamp(pressure / FaintestContact - 1, 0, 1) * first.Facing(second);

        if (brightness <= 1e-3) {

            return;

        }

        var normal = double3.Normalize(flow - against);
        var right = double3.Normalize(double3.Cross(normal, Math.Abs(normal.Y) < 0.9 ? double3.UnitY : double3.UnitX));
        var reach = width * 2.4f;
        var luminance = ContactRadiance * brightness * Debug.RadianceScale;

        _volumes[_volumeCount++] = new GpuPlumeVolume {

            OriginRadius = new float4(_origin.ToLocal(point), reach),
            AxisLength = new float4(SpaceMath.ToFloat(normal), width * 1.6f),
            RightSpread = new float4(SpaceMath.ToFloat(right), 0.0f),
            Shape = new float4(width, (float)Math.Log(pressure), (float)ContactSheet, 0.0f),
            Flow = new float4(1.0f, 1.0f, (a * 13 + b * 7) * 0.31f, 0.0f),
            Surface = new float4(0.0f, 0.0f, 0.0f, (float)(luminance / (2 * ContactSheet * width))),
            LayerRange = new int4(0, 0, (int)PlumeVolumeScope.Contact, ContactStepCount),
            Bounds = new float4(reach, 0.0f, 1.0f, 0.0f),
            Rival = new float4(a, b, 0.0f, 0.0f),

        };

        _lights.Add(_origin.ToLocal(point), width * 0.5f, new float3(1.0f, 0.24f, 0.72f) * (float)(luminance * width * width), shadowless: true);

    }

    private static double WidthAt(in ExhaustColumn column, double3 point) => column.Radius + column.Spread * Math.Max(double3.Dot(point - column.Exit, column.Axis), 0);

    // Connected-component spatial clustering of active engines on each vessel/stage.
    // Works for any layout: single bell, 3-engine landing burn, 6 mixed SL+Vac Ship, 9 octaweb, 33 Super Heavy, side boosters.
    private void BuildClustersAndVolumes(double universalTime, double3 cameraPosition, float cameraFovYRad) {

        Span<int> queue = stackalloc int[128];
        Span<int> members = stackalloc int[128];

        for (var seed = 0; seed < _activeEngineCount; seed++) {

            if (_engines[seed].ClusterId >= 0) {

                continue;

            }

            var clusterId = _clusterCount++;
            var qHead = 0;
            var qTail = 0;
            var memberCount = 0;

            _engines[seed].ClusterId = clusterId;
            queue[qTail++] = seed;

            while (qHead < qTail) {

                var current = queue[qHead++];

                members[memberCount++] = current;

                ref readonly var a = ref _engines[current];

                for (var j = 0; j < _activeEngineCount; j++) {

                    if (_engines[j].ClusterId >= 0) {

                        continue;

                    }

                    ref readonly var b = ref _engines[j];

                    if (a.Vessel != b.Vessel || a.StageIndex != b.StageIndex) {

                        continue;

                    }

                    if (double3.Dot(a.WorldAxis, b.WorldAxis) < 0.80) {

                        continue;

                    }

                    var delta = b.WorldExit - a.WorldExit;
                    var axial = double3.Dot(delta, a.WorldAxis);
                    var transverse = (delta - a.WorldAxis * axial).Length();
                    var mergeThreshold = 4.2 * (a.ExitRadius + b.ExitRadius);

                    if (transverse <= mergeThreshold) {

                        _engines[j].ClusterId = clusterId;
                        queue[qTail++] = j;

                    }

                }

            }

            var column = Measure(members[..memberCount]);

            if (_engines[seed].Slot.Index >= 0) {

                column = FindGaps(_engines[seed].Vessel, _engines[seed].StageIndex, column);

            }

            // Bells that swing well away from those that cannot, or burn differently, make a jet of their own; the rest feed one column.
            var fixedCount = 0;

            for (var i = 0; i < memberCount; i++) {

                if (!_engines[members[i]].Slot.Gimbal) {

                    (members[fixedCount], members[i]) = (members[i], members[fixedCount]);
                    fixedCount++;

                }

            }

            if (fixedCount == 0 || fixedCount == memberCount) {

                EmitCluster(members[..memberCount], column, column, true, universalTime, cameraPosition, cameraFovYRad);

                continue;

            }

            var still = Measure(members[..fixedCount]);
            var swinging = Measure(members[fixedCount..memberCount]);

            // High up all jets open into one wide fan, whatever bells they left by.
            ref readonly var main = ref _engines[column.Dominant];
            var fan = main.Slot.Engine.Thinning(ResolveAmbientPressure(main.Vessel), column.Throttle) > OneFanThinning;
            var alike = _engines[still.Dominant].Effect == _engines[swinging.Dominant].Effect;

            if (fan || alike && double3.Dot(still.Axis, swinging.Axis) > OneColumn) {

                EmitCluster(members[..memberCount], column, column, true, universalTime, cameraPosition, cameraFovYRad);

                continue;

            }

            EmitCluster(members[..fixedCount], still, column, still.Thrust >= swinging.Thrust, universalTime, cameraPosition, cameraFovYRad);
            EmitCluster(members[fixedCount..memberCount], swinging, column, still.Thrust < swinging.Thrust, universalTime, cameraPosition, cameraFovYRad);

        }

    }

    // Thrust-weighted centreline and footprint of a set of engines.
    private Bundle Measure(ReadOnlySpan<int> members) {

        ref readonly var first = ref _engines[members[0]];
        var stage = first.Vessel.Vehicle.Stages[first.StageIndex];

        var exit = double3.Zero;
        var axis = double3.Zero;
        var weight = 0.0;
        var thrust = 0.0;
        var levels = 0.0;
        var squares = 0.0;
        var throttle = 0.0;
        var flare = 0.0;
        var strongest = -1.0;
        var dominant = members[0];

        // Engines dying away weigh ever less, so nothing jumps when they drop out.
        foreach (var member in members) {

            ref readonly var eng = ref _engines[member];
            var w = eng.Thrust + 1.0;

            exit += eng.WorldExit * w;
            axis += eng.WorldAxis * w;
            throttle += eng.Throttle * w;
            weight += w;
            thrust += eng.Thrust;
            levels += eng.Level;
            squares += eng.Level * eng.Level;
            flare += eng.Cycle.Flare;

            if (w > strongest) {

                strongest = w;
                dominant = member;

            }

        }

        exit /= weight;
        axis = double3.Normalize(axis);

        // The jets' spread about the middle, as the ellipse with the same one.
        var right = double3.Normalize(double3.Cross(axis, first.Vessel.Rotation * double3.UnitZ));
        var up = double3.Cross(axis, right);
        var xx = 0.0;
        var xy = 0.0;
        var yy = 0.0;

        foreach (var member in members) {

            ref readonly var eng = ref _engines[member];
            var w = eng.Thrust + 1.0;
            var x = double3.Dot(eng.WorldExit - exit, right);
            var y = double3.Dot(eng.WorldExit - exit, up);
            var own = eng.ExitRadius * eng.ExitRadius * 0.25;

            xx += (x * x + own) * w;
            xy += x * y * w;
            yy += (y * y + own) * w;

        }

        var middle = (xx + yy) * 0.5 / weight;
        var apart = Math.Sqrt((xx - yy) * (xx - yy) * 0.25 + xy * xy) / weight;
        var turn = 0.5 * Math.Atan2(2 * xy, xx - yy);
        var bell = _engines[dominant].ExitRadius;
        var widest = Math.Clamp(FootprintFill * Math.Sqrt(middle + apart), bell, Math.Max(stage.Radius * 0.94, bell));
        var narrowest = Math.Clamp(FootprintFill * Math.Sqrt(Math.Max(middle - apart, 0)), bell, widest);

        return new Bundle(
            exit,
            axis,
            right,
            new float2((float)Math.Cos(turn), (float)Math.Sin(turn)),
            (float)Math.Sqrt(widest * narrowest),
            (float)(narrowest / widest),
            (float)thrust,
            (float)(squares / Math.Max(levels, 1e-6)),
            (float)(throttle / weight),
            (float)Math.Max(levels * levels / Math.Max(squares, 1e-9), 1),
            (float)(flare / members.Length),
            dominant);

    }

    // Marks the dead engines that a column's others stand round.
    private Bundle FindGaps(Vessel vessel, int stage, in Bundle column) {

        var up = double3.Cross(column.Axis, column.Right);
        var gaps = float4.Zero;
        var empty = float2.Zero;
        var count = 0;

        foreach (var e in vessel.Vehicle.Stages[stage].Engines) {

            ref readonly var state = ref vessel.Engines[e];

            if (count == 2 || state.Phase is EnginePhase.Starting or EnginePhase.Running || state.Level > 0.5) {

                continue;

            }

            var offset = BellOf(vessel, e).Exit - column.Exit;
            var place = new float2((float)double3.Dot(offset, column.Right), (float)double3.Dot(offset, up));
            var along = place.X * column.Long.X + place.Y * column.Long.Y;
            var across = place.Y * column.Long.X - place.X * column.Long.Y;

            if (along * along * column.Aspect + across * across / column.Aspect > column.Radius * column.Radius * 1.25f) {

                continue;

            }

            gaps = count == 0 ? new float4(place.X, place.Y, 0, 0) : new float4(gaps.X, gaps.Y, place.X, place.Y);
            empty = count == 0 ? new float2(1 - (float)state.Level, 0) : new float2(empty.X, 1 - (float)state.Level);
            count++;

        }

        return column with { Gaps = gaps, Empty = empty };

    }

    // One bundle of a column. Length and shock spacing belong to the whole column; its lights and pad jet come from the primary bundle alone.
    private void EmitCluster(ReadOnlySpan<int> members, in Bundle bundle, in Bundle column, bool primary, double universalTime, double3 cameraPosition, float cameraFovYRad) {

        ref readonly var first = ref _engines[members[0]];
        var vessel = first.Vessel;
        var clusterExit = column.Exit;
        var clusterAxis = bundle.Axis;
        var clusterRadius = column.Radius;
        var meanLevel = bundle.Level;
        var dominantIndex = bundle.Dominant;
        var clusterRight = bundle.Right;

        // Ambient atmosphere (with optional live debug override for testing vacuum/high-altitude on the pad).
        var ambientPressure = ResolveAmbientPressure(vessel);
        var freestreamMach = (float)vessel.Environment.Mach;
        ref readonly var dominant = ref _engines[dominantIndex];
        var dominantDef = dominant.Slot.Engine;
        var clusterEffect = dominant.Effect;

        var thinning = Debug.OverrideAtmosphere
            ? Debug.AtmosphereThinning
            : (float)dominantDef.Thinning(ambientPressure, bundle.Throttle);

        var expansionRatio = Debug.OverrideAtmosphere
            ? MathF.Pow(10.0f, Debug.AtmosphereThinning * 4.0f)
            : (float)dominantDef.ExpansionRatio(ambientPressure, bundle.Throttle);

        // Sea-level jets stay tightly collimated (~0.02..0.036 slope); as ambient pressure drops through mid-ascent
        // and toward MECO/vacuum, the entire plume expands smoothly and substantially into a curved Prandtl-Meyer bell.
        var baseSpread = expansionRatio < 1.0f
            ? float.Lerp(0.018f, 0.036f, expansionRatio)
            : float.Lerp(0.036f, 0.52f, MathF.Pow(thinning, 0.72f));

        // Base visible plume length; per-layer Mach stretch curves in exhaust.json handle supersonic elongation without double-scaling.
        var baseLength = dominant.ExitRadius * MathF.Pow(column.Lit, LengthGrowth) * float.Lerp(clusterEffect.LengthSeaLevel, clusterEffect.LengthVacuum, thinning) * MathF.Sqrt(MathF.Max(meanLevel, 0.05f));

        var cameraDist = (cameraPosition - clusterExit).Length();
        var pixelScale = Math.Max(cameraDist * Math.Tan(cameraFovYRad * 0.5) * 2.0 / ReferenceHeight, 1e-4);
        var approxNozzlePixels = dominant.ExitRadius * 2.0 / pixelScale;
        var approxPlumePixels = baseLength / pixelScale;
        var bells = Debug.ShowEngineLayer && approxNozzlePixels >= 2.5;

        // A lone engine is its own plume to the end. A few stay apart for longer than a crowd does, and too far off to tell bells apart there is only the column.
        var joined = bells ? Smooth((column.Lit - 1.0f) / 1.5f) : 1.0f;
        var crowd = Smooth((column.Lit - 5.0f) / 8.0f);
        var neighbour = ComputeMeanNearestNeighbor(members, clusterAxis);
        var mergeStart = MathF.Max(neighbour * 0.55f / (baseSpread + 0.16f), dominant.ExitRadius * 1.6f) * float.Lerp(1.7f, 1.0f, crowd) * Debug.MergeDistanceScale;
        var mergeEnd = mergeStart * 2.4f;

        // Gather vessel hull SDFs that this cluster's exhaust can actually strike (other vessels + lower stages on same vessel).
        var (firstHullIdx, hullIdxCount) = CollectRelevantHulls(vessel.Id, first.StageIndex, clusterExit, clusterAxis, baseLength, clusterRadius);

        var rival = RivalOf(vessel.Id, first.StageIndex);
        var (wakeNear, wakeFar) = FindWake(vessel, first.StageIndex, clusterExit, clusterAxis, column.Radius, baseLength);

        // Ray-check terrain/pad/ocean surface strike along the exhaust axis for luminous pad wall-jets.
        var hasStrike = TraceGroundStrike(
            vessel,
            clusterExit,
            clusterAxis,
            baseLength,
            column.Radius,
            baseSpread,
            universalTime,
            out var strikeDistance,
            out var strikeNormal,
            out var wallReach,
            out var wallThickness,
            out var trench);

        // Shocks right across the merged column, about as far apart as it is wide and stretching as the air thins like those of a single jet; it takes a crowd of engines to make them.
        var stretch = (float)(dominantDef.ShockCellSpacing(ambientPressure, bundle.Throttle) / dominantDef.ShockCellSpacing(EngineDefinition.SeaLevelPressure, 1));
        var clusterCellSpacing = column.Radius * CollectiveCell * stretch;
        var clusterMismatch = (float)Math.Clamp(Math.Abs(Math.Log(Math.Max(expansionRatio, 1e-4))) / 0.22, 0.25, 1.0) * crowd;
        var clusterStartLocal = _origin.ToLocal(clusterExit);
        var clusterAxisF = SpaceMath.ToFloat(clusterAxis);
        var clusterRightF = SpaceMath.ToFloat(clusterRight);

        // Tier 2: Merged Cluster Volume (afterburning sheath, coalesced core, soot column, vacuum fan, hull deflection).
        if (Debug.ShowClusterLayer && _volumeCount < MaxVolumes) {

            var firstLayer = _layerCount;
            var maxLayerLength = baseLength;
            var maxLayerSpread = baseSpread;
            var maxLayerRadius = clusterRadius;
            var clusterBounds = float2.Zero;
            var clusterHasExtinction = false;

            PushEffectLayers(
                clusterEffect,
                ExhaustLayerScope.Cluster,
                meanLevel,
                thinning,
                freestreamMach,
                1.0f,
                clusterRadius,
                baseLength,
                baseSpread,
                bundle.Thrust / MathF.Max(column.Thrust, 1.0f),
                ref maxLayerLength,
                ref maxLayerSpread,
                ref maxLayerRadius,
                ref clusterBounds,
                ref clusterHasExtinction,
                coreShare: joined);

            // The cone has to hold the footprint's long side.
            clusterBounds *= 1.0f / MathF.Sqrt(column.Aspect);

            var layerCount = _layerCount - firstLayer;

            if (layerCount > 0) {

                // Trim bounding length tightly past the ground strike so we don't raymarch underground.
                var boundLength = hasStrike ? MathF.Min(maxLayerLength, strikeDistance + clusterRadius * 0.5f) : maxLayerLength;
                var effectiveSpread = maxLayerSpread + 0.03f;

                // Scale cluster raymarch steps smoothly with screen footprint: full quality up close, leaner far away.
                var screenFactor = (float)Math.Clamp(approxPlumePixels / 260.0, 0.58, 1.0);

                // In vacuum only a smooth fan is left, which fewer steps draw as well.
                screenFactor *= float.Lerp(1.0f, 0.7f, Math.Clamp((thinning - 0.8f) / 0.1f, 0.0f, 1.0f));

                var clusterSteps = Math.Max((int)MathF.Round(ClusterStepCount * screenFactor), 18);

                Motions.Track(vessel.Id, first.Slot.Index < 0 ? -1 - first.EngineIndex : first.StageIndex * 2 + (first.Slot.Gimbal ? 1 : 0), clusterStartLocal, clusterAxisF, clusterBounds.X, clusterBounds.Y, boundLength);

                _volumes[_volumeCount++] = new GpuPlumeVolume {

                    OriginRadius = new float4(clusterStartLocal, maxLayerRadius),
                    AxisLength = new float4(clusterAxisF, MathF.Max(boundLength, 0.5f)),
                    RightSpread = new float4(clusterRightF, effectiveSpread),
                    Shape = new float4(mergeStart, mergeEnd, clusterCellSpacing, clusterMismatch * (1.0f - thinning)),
                    Flow = new float4(meanLevel, thinning, (vessel.Id * 17 + first.StageIndex * 7) * 0.37f, 0.0f),
                    Strike = hasStrike ? new float4(SpaceMath.ToFloat(strikeNormal), strikeDistance) : float4.Zero,
                    Surface = column.Gaps,
                    Footprint = new float4(column.Long * (1.0f - column.Aspect), column.Empty.X, column.Empty.Y),
                    LayerRange = new int4(firstLayer, layerCount, (int)PlumeVolumeScope.Cluster, clusterSteps),
                    HullRange = new int4(firstHullIdx, hullIdxCount, bells ? members.Length : 1, clusterHasExtinction ? 1 : 0),
                    Bounds = new float4(clusterBounds.X, clusterBounds.Y, thinning > BroadThinning ? 1.0f : 0.0f, 0.0f),
                    WakeNear = wakeNear,
                    WakeFar = wakeFar,
                    Rival = rival,

                };

            }

        }

        // What is left of an engine that has stopped does not reach the ground.
        hasStrike &= meanLevel > 0.005f;
        trench = hasStrike ? trench : null;

        if (hasStrike && primary) {

            _strikes.Add(new GroundStrike(

                clusterExit + clusterAxis * strikeDistance,
                strikeNormal,
                vessel.Environment.Body,
                column.Radius + strikeDistance * baseSpread,
                MathF.Min(meanLevel, 1.0f) * MathF.Pow(Math.Clamp(1.0f - strikeDistance / MathF.Max(baseLength * 0.82f, 22.0f), 0.0f, 1.0f), 0.8f),
                column.Thrust,
                trench));

        }

        // Columns side by side go down one trench together.
        if (trench is not null && primary && (_trenched is not { } other || _strikes[^1].Strength > other.Strike.Strength)) {

            _trenched = (trench, _strikes[^1], clusterEffect, thinning, vessel.Environment.Body);

        }

        // Tier 3: Luminous radial wall-jet crown hugging the struck pad / terrain / ocean surface (fades cleanly as the booster climbs clear).
        if (hasStrike && trench is null && primary && Debug.ShowImpingementLayer && _volumeCount < MaxVolumes) {

            var wallFade = MathF.Pow(Math.Clamp(1.0f - strikeDistance / MathF.Max(baseLength * 0.48f, 18.0f), 0.0f, 1.0f), 1.6f);

            if (wallFade > 0.03f) {

                var firstLayer = _layerCount;
                var dummyLen = wallReach;
                var dummySpread = 0.0f;
                var dummyRad = wallReach;
                var dummyBounds = float2.Zero;
                var wallHasExtinction = false;

                PushEffectLayers(
                    clusterEffect,
                    ExhaustLayerScope.Impingement,
                    meanLevel,
                    thinning,
                    freestreamMach,
                    1.0f,
                    column.Radius,
                    wallReach,
                    0.0f,
                    1.0f,
                    ref dummyLen,
                    ref dummySpread,
                    ref dummyRad,
                    ref dummyBounds,
                    ref wallHasExtinction);

                var layerCount = _layerCount - firstLayer;

                if (layerCount > 0) {

                    var strikePos = clusterExit + clusterAxis * strikeDistance;
                    var strikeRight = double3.Normalize(clusterRight - strikeNormal * double3.Dot(clusterRight, strikeNormal));

                    _volumes[_volumeCount++] = new GpuPlumeVolume {

                        OriginRadius = new float4(_origin.ToLocal(strikePos), wallReach),
                        AxisLength = new float4(SpaceMath.ToFloat(strikeNormal), wallThickness),
                        RightSpread = new float4(SpaceMath.ToFloat(strikeRight), 0.0f),
                        Shape = new float4(column.Radius + strikeDistance * baseSpread, wallReach, 0.0f, 0.0f),
                        Flow = new float4(meanLevel * wallFade, thinning, (vessel.Id * 31 + 11) * 0.29f, 0.0f),
                        Strike = new float4(SpaceMath.ToFloat(strikeNormal), strikeDistance),
                        Surface = new float4(wallReach, wallThickness, wallFade, 0.0f),
                        LayerRange = new int4(firstLayer, layerCount, (int)PlumeVolumeScope.WallJet, WallJetStepCount),
                        HullRange = new int4(firstHullIdx, hullIdxCount, 0, wallHasExtinction ? 1 : 0),
                        Bounds = new float4(wallReach * 1.08f, 0.0f, 0.0f, 0.0f),
                        Rival = NoRival,

                    };

                }

            }

        }

        // Tier 1: Individual near-nozzle Mach diamonds, ignition transients, and glowing bell interiors per lit engine.
        // Distance LOD skips individual bells once a single nozzle spans fewer than ~2.5 pixels on screen.
        if (bells) {

            // Scale per-engine near-field radiance gently with cluster overlap so 33 overlapping bells preserve
            // crisp individual Mach diamond contrast instead of saturating to solid white.
            var overlapScale = 1.0f / MathF.Pow(column.Lit, 0.36f);
            var engineStepFactor = (float)Math.Clamp(approxNozzlePixels / 24.0, 0.65, 1.0);
            var baseEngineSteps = Math.Max((int)MathF.Round(EngineStepCount * engineStepFactor), 8);

            for (var i = 0; i < members.Length && _volumeCount < MaxVolumes; i++) {

                ref readonly var eng = ref _engines[members[i]];
                var def = eng.Slot.Engine;
                var engThinning = Debug.OverrideAtmosphere
                    ? Debug.AtmosphereThinning
                    : (float)def.Thinning(ambientPressure, eng.Throttle);

                var engRatio = Debug.OverrideAtmosphere
                    ? MathF.Pow(10.0f, Debug.AtmosphereThinning * 4.0f)
                    : (float)def.ExpansionRatio(ambientPressure, eng.Throttle);

                var engSpread = engRatio < 1.0f
                    ? float.Lerp(0.01f, 0.035f, engRatio)
                    : float.Lerp(0.035f, 0.34f, MathF.Pow(engThinning, 0.80f));

                var engCell = (float)def.ShockCellSpacing(ambientPressure, Math.Max(eng.Level, 0.15f)) * SingleCell;
                var engMismatch = (float)Math.Clamp(Math.Abs(Math.Log(Math.Max(engRatio, 1e-4))) / 0.20, 0.35, 1.0);

                var nearLength = float.Lerp(baseLength, MathF.Min(mergeEnd * 1.4f, baseLength), joined);

                if (hasStrike) {

                    nearLength = MathF.Min(nearLength, strikeDistance + eng.ExitRadius * 0.4f);

                }

                var firstLayer = _layerCount;
                var maxLen = nearLength;
                var maxSpread = engSpread;
                var maxRad = eng.ExitRadius;
                var engBounds = new float2(eng.ExitRadius * 1.15f, 0.02f);
                var engHasExtinction = false;

                PushEffectLayers(
                    eng.Effect,
                    ExhaustLayerScope.Engine,
                    eng.Level,
                    engThinning,
                    freestreamMach,
                    eng.Cycle.Ignition,
                    eng.ExitRadius,
                    nearLength,
                    engSpread,
                    overlapScale,
                    ref maxLen,
                    ref maxSpread,
                    ref maxRad,
                    ref engBounds,
                    ref engHasExtinction,
                    eng.Cycle.Shutdown,
                    eng.Cycle.Cut,
                    flash: 0.75f + 0.5f * (eng.EngineIndex * 0.618034f % 1.0f));

                var layerCount = _layerCount - firstLayer;

                // Resolve propellant throat tint for the interior bell glow (kept active even in deep vacuum).
                var bellTint = eng.Effect.LightColor;

                for (var l = 0; l < eng.Effect.Layers.Length; l++) {

                    if (eng.Effect.Layers[l].Scope == ExhaustLayerScope.Engine && eng.Effect.Layers[l].Kind == ExhaustLayerKind.Core) {

                        bellTint = eng.Effect.Layers[l].InnerColor;

                        break;

                    }

                }

                if (layerCount == 0) {

                    // High-altitude / vacuum optimization: external per-nozzle jets have dissolved seamlessly into the
                    // unified cluster fan, so emit only a tiny 6-step bell-cavity volume for interior nozzle glow.
                    _volumes[_volumeCount++] = new GpuPlumeVolume {

                        OriginRadius = new float4(_origin.ToLocal(eng.WorldExit), eng.ExitRadius),
                        AxisLength = new float4(SpaceMath.ToFloat(eng.WorldAxis), MathF.Max(eng.ExitRadius * 0.32f, 0.25f)),
                        RightSpread = new float4(SpaceMath.ToFloat(eng.WorldRight), 0.02f),
                        Shape = float4.Zero,
                        Flow = new float4(eng.Level, engThinning, (eng.EngineIndex * 13.37f + vessel.Id * 5.1f) % 97.0f, 0.0f),
                        Strike = float4.Zero,
                        Surface = new float4(bellTint, 0.0f),
                        LayerRange = new int4(0, 0, (int)PlumeVolumeScope.Engine, 6),
                        HullRange = new int4(0, 0, 0, 0),
                        Bounds = new float4(engBounds.X, engBounds.Y, 0.0f, 0.0f),
                        Rival = NoRival,

                    };

                    continue;

                }

                _volumes[_volumeCount++] = new GpuPlumeVolume {

                    OriginRadius = new float4(_origin.ToLocal(eng.WorldExit), maxRad),
                    AxisLength = new float4(SpaceMath.ToFloat(eng.WorldAxis), MathF.Max(maxLen, 0.4f)),
                    RightSpread = new float4(SpaceMath.ToFloat(eng.WorldRight), maxSpread + 0.025f),
                    Shape = new float4(mergeStart, mergeEnd, MathF.Max(engCell, 0.2f), engMismatch),
                    Flow = new float4(eng.Level, engThinning, (eng.EngineIndex * 13.37f + vessel.Id * 5.1f) % 97.0f, 0.0f),
                    Strike = hasStrike ? new float4(SpaceMath.ToFloat(strikeNormal), strikeDistance) : float4.Zero,
                    Surface = new float4(bellTint, 0.0f),
                    LayerRange = new int4(firstLayer, layerCount, (int)PlumeVolumeScope.Engine, baseEngineSteps),
                    HullRange = new int4(firstHullIdx, hullIdxCount, 0, engHasExtinction ? 1 : 0),
                    Bounds = new float4(engBounds.X, engBounds.Y, 0.0f, joined),
                    WakeNear = wakeNear,
                    WakeFar = wakeFar,
                    Rival = rival,

                };

            }

        }

        if (!primary) {

            return;

        }

        // Lights the rocket, tower and launch steam, trembling with the roar of the air: in vacuum it burns steadily.
        var flicker = 0.94f + 0.06f * (1.0f - thinning) * MathF.Sin((float)(universalTime * 47.0 + vessel.Id * 3.1)) * MathF.Cos((float)(universalTime * 29.0));
        var altitudeFade = float.Lerp(1.0f, Math.Max(clusterEffect.SmokeSoot * 0.7f, 0.10f), thinning);
        var glow = meanLevel + column.Flare * FlareLight;
        var lightAnchor = hasStrike
            ? clusterExit + clusterAxis * Math.Min(strikeDistance * 0.85, baseLength * 0.22)
            : clusterExit + clusterAxis * float.Lerp(baseLength * 0.18f, column.Radius * 0.35f, thinning);

        var power = BaseRadiance * clusterEffect.LightPower * glow * altitudeFade * flicker * column.Radius * column.Radius * baseLength * 0.016f;

        _lights.Add(_origin.ToLocal(lightAnchor), MathF.Max(column.Radius * 2.4f, 1.8f), clusterEffect.LightColor * power);

        // Tight nozzle-bell exit illumination so engine bells themselves glow brightly inside even in clean vacuum burns.
        if (thinning > 0.25f) {

            var bellLightPos = clusterExit - clusterAxis * (dominant.ExitRadius * 0.15);
            var bellPower = BaseRadiance * MathF.Max(clusterEffect.LightPower, 0.55f) * glow * flicker * column.Radius * column.Radius * 0.42f;

            _lights.Add(_origin.ToLocal(bellLightPos), MathF.Max(column.Radius * 0.85f, 0.6f), float3.Lerp(clusterEffect.LightColor, new float3(1.0f, 0.88f, 0.92f), 0.45f) * bellPower);

        }

        // When striking the pad, add a warm ground-bounce light right inside the rolling deluge steam for rich internal illumination.
        if (hasStrike) {

            var groundLightPos = clusterExit + clusterAxis * Math.Max(strikeDistance - 1.2, 0.0) + strikeNormal * Math.Max(wallThickness * 0.65, 2.0);

            _lights.Add(_origin.ToLocal(groundLightPos), MathF.Max(wallReach * 0.35f, 4.0f), clusterEffect.LightColor * (power * 0.85f));

        }

    }

    // Fire turned by the ridge under the mount, leaving along the trench both ways and climbing out of its open ends; what fills the trench is drawn with the pad's smoke.
    private void EmitTrenchJets(LaunchPad pad, in GroundStrike strike, ExhaustEffectDefinition effect, float thinning, int body, double universalTime) {

        const float Rise = 0.24f;

        // Newtons that fill a trench with fire.
        const float FullTrench = 5e7f;

        var trench = pad.Data.Trench!;
        var strength = strike.Strength;
        // A smaller launcher's fire is drowned by the deluge before it gets far.
        var heft = MathF.Min(MathF.Sqrt(strike.Thrust / FullTrench), 1.0f);
        var drowned = 1.0f - 0.6f * (float)pad.Boiling() * (1.0f - heft);

        var radius = (float)trench.HalfWidth * 0.78f * float.Lerp(0.55f, 1.0f, heft);
        var length = (float)trench.HalfLength * float.Lerp(0.6f, 1.3f, strength) * float.Lerp(0.35f, 1.0f, heft) * drowned;
        var rotation = doubleQuat.Normalize(_bodies[body].RotationAt(universalTime) * pad.Frame);
        var center = _bodies.BodyFixedToWorld(body, pad.Center, universalTime).Position;
        var flicker = 0.9f + 0.1f * MathF.Sin((float)(universalTime * 31.0));

        for (var side = -1; side <= 1; side += 2) {

            var from = trench.Cover * 0.45;
            var exit = center + rotation * new double3(0, trench.HeightAt(trench.Cover) + radius * 0.8, side * from);
            var axis = double3.Normalize(rotation * new double3(0, Rise, side));

            _lights.Add(_origin.ToLocal(center + rotation * new double3(0, trench.Rim, side * trench.Cover * 1.9)), 7.0f, new float3(1.0f, 0.58f, 0.28f) * (BaseRadiance * strength * flicker * radius * radius * 2.4f), shadowless: true);

            if (!Debug.ShowImpingementLayer || _volumeCount >= MaxVolumes) {

                continue;

            }

            var firstLayer = _layerCount;
            var maxLength = length;
            var maxSpread = 0.0f;
            var maxRadius = radius;
            var bounds = float2.Zero;
            var extinction = false;

            PushEffectLayers(effect, ExhaustLayerScope.Impingement, strength, thinning, 0, 1.0f, radius, length, 0.10f, 2.4f, ref maxLength, ref maxSpread, ref maxRadius, ref bounds, ref extinction);

            if (_layerCount == firstLayer) {

                continue;

            }

            _volumes[_volumeCount++] = new GpuPlumeVolume {

                OriginRadius = new float4(_origin.ToLocal(exit), maxRadius),
                AxisLength = new float4(SpaceMath.ToFloat(axis), maxLength),
                RightSpread = new float4(SpaceMath.ToFloat(rotation * double3.UnitX), maxSpread + 0.03f),
                Shape = new float4(0.0f, 0.1f, 1.0f, 0.0f),
                Flow = new float4(strength, thinning, side * 11.3f + 23.0f, 0.0f),
                LayerRange = new int4(firstLayer, _layerCount - firstLayer, (int)PlumeVolumeScope.Cluster, ClusterStepCount),
                HullRange = new int4(0, 0, 1, extinction ? 1 : 0),
                Bounds = new float4(bounds.X, bounds.Y, 0.0f, 0.0f),
                Rival = NoRival,

            };

        }

    }

    private void PushEffectLayers(
        ExhaustEffectDefinition effect,
        ExhaustLayerScope scope,
        float throttle,
        float thinning,
        float mach,
        float ignitionProgress,
        float baseRadius,
        float baseLength,
        float baseSpread,
        float overlapScale,
        ref float maxLength,
        ref float maxSpread,
        ref float maxRadius,
        ref float2 bounds,
        ref bool hasExtinction,
        float shutdownProgress = 1.0f,
        float cut = 0.0f,
        float coreShare = 1.0f,
        float flash = 1.0f) {

        var layers = effect.Layers;

        for (var i = 0; i < layers.Length && _layerCount < MaxLayers; i++) {

            var layer = layers[i];

            if (layer.Scope != scope || !IsLayerVisible(layer)) {

                continue;

            }

            var intensity = layer.Intensity
                * layer.ThrottleIntensity.Evaluate(throttle)
                * layer.AtmosphereIntensity.Evaluate(thinning)
                * Debug.RadianceScale
                * overlapScale;

            if (layer.HasIgnitionEnvelope) {

                intensity *= ignitionProgress > 0.0f ? layer.IgnitionEnvelope.Evaluate(ignitionProgress) : 0.0f;

            }

            if (layer.HasShutdownEnvelope) {

                intensity *= cut * layer.ShutdownEnvelope.Evaluate(shutdownProgress);

            }

            if (layer.Kind == ExhaustLayerKind.Core) {

                intensity *= coreShare;

            }

            if (layer.Kind == ExhaustLayerKind.Diamonds) {

                intensity *= Debug.DiamondBoost;

            }

            var extinction = layer.Extinction
                * layer.ThrottleIntensity.Evaluate(throttle)
                * layer.AtmosphereIntensity.Evaluate(thinning);

            if (intensity <= 1e-4f && extinction <= 1e-4f) {

                continue;

            }

            // A flash is as big as its bell makes it, however little pushes behind it.
            var reach = layer.Kind == ExhaustLayerKind.Transient ? baseRadius * TransientReach * flash : baseLength;
            var length = reach * layer.LengthScale * layer.ThrottleLength.Evaluate(throttle) * layer.AtmosphereLength.Evaluate(thinning) * layer.MachStretch.Evaluate(mach);
            var radius = baseRadius * layer.RadiusScale;
            var spread = baseSpread * layer.SpreadScale * layer.AtmosphereSpread.Evaluate(thinning);

            // Scale physical radiance inversely with characteristic path radius so thin single nozzles and thick 33-engine columns balance cleanly in HDR.
            var pathNorm = 1.0f / MathF.Max(MathF.Pow(radius, 0.65f), 0.35f);
            var radiance = BaseRadiance * intensity * pathNorm;
            var scaledExtinction = extinction / MathF.Max(MathF.Pow(radius, 0.45f), 0.4f);

            if (scaledExtinction > 1e-4f) {

                hasExtinction = true;

            }

            maxLength = MathF.Max(maxLength, length);
            maxSpread = MathF.Max(maxSpread, spread);
            maxRadius = MathF.Max(maxRadius, radius);
            bounds = float2.Max(bounds, LayerBounds(layer.Kind, MathF.Max(length, 0.2f), MathF.Max(radius, 0.05f), MathF.Max(spread, 0.0f), thinning));

            _layers[_layerCount++] = new GpuEffectLayer {

                InnerColorIntensity = new float4(layer.InnerColor, radiance),
                OuterColorExtinction = new float4(layer.OuterColor, scaledExtinction),
                TailColorFalloff = new float4(layer.TailColor, layer.AxialFalloff),
                AlbedoHollow = new float4(layer.Albedo, layer.Hollowness),
                Geometry = new float4(MathF.Max(length, 0.2f), MathF.Max(radius, 0.05f), MathF.Max(spread, 0.0f), layer.RadialPower),
                Detail = new float4(layer.DiamondSharpness, layer.DiamondCount, layer.NoiseAmplitude * Debug.TurbulenceBoost, layer.NoiseFrequency),
                Motion = new float4(layer.ScrollSpeed, layer.TurbulenceStart, (float)layer.Kind, layer.Onset),

            };

        }

    }

    // Radius at the exit and slope of a cone around a layer's curved bell: the bell only ever bends inwards, so any tangent to it lies outside. Follows the widths in plume.frag.
    private static float2 LayerBounds(ExhaustLayerKind kind, float length, float radius, float spread, float thinning) {

        var fan = kind == ExhaustLayerKind.VacuumFan;
        var exitSlope = fan ? MathF.Max(spread * float.Lerp(1.10f, 1.65f, thinning), 0.12f) : MathF.Max(spread * float.Lerp(1.05f, 1.70f, thinning), 0.04f);
        var expansion = spread * length * (fan ? float.Lerp(0.60f, 0.82f, thinning) : float.Lerp(0.60f, 0.86f, thinning));
        var rate = exitSlope / MathF.Max(expansion, fan ? 0.30f : 0.25f);
        var touch = length * 0.25f;
        var remaining = MathF.Exp(-touch * rate);
        var reach = fan ? 1.6f : 1.5f;

        return new float2(radius * 1.5f + expansion * (1.0f - remaining * (1.0f + touch * rate)), expansion * rate * remaining) * reach;

    }

    private bool IsLayerVisible(ExhaustLayerDefinition layer) {

        return layer.Kind switch {

            ExhaustLayerKind.Diamonds => Debug.ShowDiamondsLayer,
            ExhaustLayerKind.Sheath => Debug.ShowSheathLayer,
            ExhaustLayerKind.VacuumFan => Debug.ShowVacuumLayer,
            ExhaustLayerKind.Transient => Debug.ShowTransients,
            _ => true,

        };

    }

    // The nearest stage downstream that catches some of the exhaust.
    private (float4 Near, float4 Far) FindWake(Vessel vessel, int stageIndex, double3 exit, double3 axis, float radius, float length) {

        var nearest = (double)length;
        var near = float4.Zero;
        var far = float4.Zero;

        foreach (var other in _simulation.Vessels) {

            var count = other == vessel ? stageIndex : other.Stages.Length;

            for (var s = 0; s < count; s++) {

                if (!other.Stages[s]) {

                    continue;

                }

                var stage = other.Vehicle.Stages[s];
                var fore = other.Position + other.Rotation * (stage.Axis + new double3(0, StruckHeight(other.Vehicle, s), 0));
                var aft = other.Position + other.Rotation * stage.Origin;
                var foreDepth = double3.Dot(fore - exit, axis);
                var aftDepth = double3.Dot(aft - exit, axis);
                var foreLeads = foreDepth < aftDepth;
                var depth = Math.Min(foreDepth, aftDepth);

                if (depth < -radius || depth >= nearest || Transverse((foreLeads ? fore : aft) - exit, axis).Length() > stage.Radius * 2 + radius + Math.Max(depth, 0)) {

                    continue;

                }

                nearest = depth;
                near = new float4(_origin.ToLocal(foreLeads ? fore : aft), (float)stage.Radius);
                far = new float4(_origin.ToLocal(foreLeads ? aft : fore), radius * 2.2f);

            }

        }

        return (near, far);

    }

    // Gas aimed at the top of a stage passes through an open hot-stage ring and stops at the dome beneath.
    private static double StruckHeight(VehicleDefinition vehicle, int stage) {

        var top = vehicle.Stages[stage].Top;

        foreach (var t in vehicle.Stages[stage].Tanks) {

            if (!vehicle.Tanks[t].Reserve && top - vehicle.Tanks[t].Top < vehicle.Stages[stage].Radius * 1.5) {

                top = Math.Min(top, vehicle.Tanks[t].Top);

            }

        }

        return top;

    }

    // Glowing sheets where exhaust is stopped by the end of a stage, brightest at contact and gone once it has thinned out.
    private void EmitSplashes() {

        if (!Debug.ShowImpingementLayer) {

            return;

        }

        foreach (var vessel in _simulation.Vessels) {

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (!vessel.Stages[s]) {

                    continue;

                }

                var stage = vessel.Vehicle.Stages[s];
                var up = vessel.Rotation * double3.UnitY;

                if (stage.Data.NoseLength <= 0) {

                    EmitSplash(vessel, s, vessel.Position + vessel.Rotation * stage.Axis + up * StruckHeight(vessel.Vehicle, s), up, vessel.Wash[s].Fore);

                }

                EmitSplash(vessel, s, vessel.Position + vessel.Rotation * stage.Origin, -up, vessel.Wash[s].Aft);

            }

        }

    }

    private void EmitSplash(Vessel vessel, int stageIndex, double3 center, double3 normal, double flux) {

        var strength = (float)Math.Pow(Math.Clamp(flux / SplashFlux, 0, 1), 0.7);

        if (strength < 0.04f || _volumeCount >= MaxVolumes) {

            return;

        }

        // Whichever engine points at it hardest lends its colours.
        var source = -1;

        for (var i = 0; i < _activeEngineCount; i++) {

            ref readonly var eng = ref _engines[i];

            if ((eng.Vessel != vessel || eng.StageIndex > stageIndex) && double3.Dot(eng.WorldAxis, normal) < 0 && (source < 0 || eng.Thrust > _engines[source].Thrust)) {

                source = i;

            }

        }

        if (source < 0) {

            return;

        }

        ref readonly var engine = ref _engines[source];

        var radius = (float)vessel.Vehicle.Stages[stageIndex].Radius;
        var thinning = Debug.OverrideAtmosphere
            ? Debug.AtmosphereThinning
            : (float)engine.Slot.Engine.Thinning(ResolveAmbientPressure(vessel), Math.Max(engine.Level, 0.15f));

        // The sheet thins out well before the push does.
        var sheet = strength * MathF.Sqrt(strength) * MathF.Min((strength - 0.04f) * 5.0f, 1.0f);
        var reach = radius * (1.6f + 2.4f * strength);
        var thickness = 0.8f + 3.6f * strength;
        var flash = 1.0f + 1.6f * engine.Cycle.Flare;
        var tint = float3.Lerp(engine.Effect.LightColor, new float3(0.90f, 0.82f, 1.0f), thinning);

        // Lit from just off the surface, so the dome shows what strikes it.
        _lights.Add(_origin.ToLocal(center + normal * 2.5), 1.5f, tint * (BaseRadiance * 0.55f * strength * flash * radius * radius));

        var firstLayer = _layerCount;
        var length = reach;
        var spread = 0.0f;
        var layerRadius = reach;
        var bounds = float2.Zero;
        var hasExtinction = false;

        PushEffectLayers(engine.Effect, ExhaustLayerScope.Impingement, engine.Level, thinning, 0.0f, 1.0f, radius, reach, 0.0f, 1.0f, ref length, ref spread, ref layerRadius, ref bounds, ref hasExtinction);

        if (_layerCount == firstLayer) {

            return;

        }

        _volumes[_volumeCount++] = new GpuPlumeVolume {

            OriginRadius = new float4(_origin.ToLocal(center), reach),
            AxisLength = new float4(SpaceMath.ToFloat(normal), thickness),
            RightSpread = new float4(SpaceMath.ToFloat(double3.Normalize(vessel.Rotation * double3.UnitX)), 0.0f),
            Shape = new float4(radius * 0.7f, reach, radius, 0.0f),
            Flow = new float4(sheet, thinning, (vessel.Id * 23 + stageIndex * 5) * 0.31f, 0.0f),
            Surface = new float4(reach, thickness, sheet * flash, 0.0f),
            LayerRange = new int4(firstLayer, _layerCount - firstLayer, (int)PlumeVolumeScope.WallJet, WallJetStepCount * 2),
            HullRange = new int4(0, 0, 0, hasExtinction ? 1 : 0),
            Bounds = new float4(reach * 1.08f, 0.0f, 0.0f, 0.0f),
            Rival = NoRival,

        };

    }

    private (int First, int Count) CollectRelevantHulls(int vesselId, int stageIndex, double3 exit, double3 axis, float length, float radius) {

        var first = _hullIndexCount;
        var maxImpingeRange = Math.Min(length * 0.9, 240.0);

        for (var h = 0; h < _hullCount && _hullIndexCount < MaxHullIndices; h++) {

            ref readonly var hull = ref _hulls[h];

            // Skip the firing stage itself and any stage sitting above it on the same rigid vessel.
            if (hull.VesselId == vesselId && hull.StageIndex >= stageIndex) {

                continue;

            }

            // Only attach hulls that actually lie downstream of the nozzle exit within practical impingement range.
            var rel = hull.WorldCenter - exit;
            var downstream = double3.Dot(rel, axis);

            if (downstream < -hull.BoundRadius || downstream > maxImpingeRange + hull.BoundRadius) {

                continue;

            }

            var lateral = (rel - axis * downstream).Length();
            var maxLateral = radius * 2.5 + Math.Max(downstream, 0.0) * 0.45 + hull.BoundRadius;

            if (lateral > maxLateral) {

                continue;

            }

            _hullIndices[_hullIndexCount++] = h;

        }

        return (first, _hullIndexCount - first);

    }

    private bool TraceGroundStrike(
        Vessel vessel,
        double3 exit,
        double3 axis,
        float plumeLength,
        float clusterRadius,
        float spread,
        double universalTime,
        out float strikeDistance,
        out double3 strikeNormal,
        out float wallReach,
        out float wallThickness,
        out LaunchPad? trench) {

        strikeDistance = 0.0f;
        strikeNormal = double3.UnitY;
        wallReach = 0.0f;
        wallThickness = 0.0f;
        trench = null;

        var body = _bodies[vessel.Environment.Body];
        var bodyState = _bodies.StateAt(body.Index, universalTime);
        var relative = exit - bodyState.Position;
        var altitude = relative.Length() - body.Radius;
        var maxReach = MathF.Max(plumeLength * 0.82f, 22.0f);

        // Quick altitude reject when high in the sky or in orbit.
        if (altitude > maxReach + 12000.0) {

            return false;

        }

        var up = double3.Normalize(relative);
        var towardGround = -double3.Dot(axis, up);

        if (towardGround <= 0.12) {

            return false;

        }

        var bodyRot = body.RotationAt(universalTime);
        var invBodyRot = doubleQuat.Conjugate(bodyRot);
        var groundBelow = body.GroundHeight(invBodyRot * relative, 4.0);
        var heightAboveGround = altitude - groundBelow;

        if (heightAboveGround > maxReach * towardGround) {

            return false;

        }

        var estDist = Math.Clamp(heightAboveGround / towardGround, 0.0, maxReach);
        var estPoint = exit + axis * estDist;
        var estRel = estPoint - bodyState.Position;
        var estBodyDir = double3.Normalize(invBodyRot * estRel);
        var exactGround = body.GroundHeight(estBodyDir, 2.0);
        var exactHeight = estRel.Length() - body.Radius - exactGround;

        estDist = Math.Clamp(estDist + exactHeight / towardGround, 0.05, maxReach);

        // A launch pad stands over the terrain: its deck, its platform, or the ridge down in its trench.
        if (_simulation.PadAt(body.Index, invBodyRot * relative) is { } pad) {

            var start = pad.ToPad(invBodyRot * relative);
            var heading = doubleQuat.Conjugate(pad.Frame) * (invBodyRot * axis);

            for (var pass = 0; pass < 2; pass++) {

                var struck = start + heading * estDist;

                if (pad.SurfaceBelow(new double3(struck.X, start.Y, struck.Z)) is { } top) {

                    estDist = Math.Clamp((start.Y - top) / towardGround, 0.05, maxReach);

                }

            }

            trench = pad.InTrench(start + heading * estDist) && start.Y + heading.Y * estDist < pad.Data.Trench!.Deck - 1 ? pad : null;

        }

        if (estDist > maxReach) {

            return false;

        }

        var strikeWorld = exit + axis * estDist;
        var strikeRel = strikeWorld - bodyState.Position;
        var strikeUp = double3.Normalize(strikeRel);
        var strikeRadius = clusterRadius + (float)estDist * (spread + 0.03f);

        strikeDistance = (float)estDist;
        strikeNormal = strikeUp;
        wallReach = Math.Clamp((maxReach - strikeDistance) * 0.24f + strikeRadius * 1.45f, MathF.Min(strikeRadius * 1.5f, 24.0f), 24.0f);
        wallThickness = Math.Clamp(strikeRadius * 0.42f + wallReach * 0.08f, 1.2f, 4.5f);
        _strikeCount++;

        return true;

    }

    private double ResolveAmbientPressure(Vessel vessel) {

        if (!Debug.OverrideAtmosphere) {

            return Math.Max(vessel.Environment.Air.Pressure, 1e-3);

        }

        // Logarithmic sweep from sea-level (101,325 Pa) down to hard vacuum (1e-3 Pa).
        return 101325.0 * Math.Pow(10.0, -Debug.AtmosphereThinning * 7.5);

    }

    private float ComputeMeanNearestNeighbor(ReadOnlySpan<int> members, double3 axis) {

        if (members.Length <= 1) {

            return _engines[members[0]].ExitRadius * 2.0f;

        }

        var sum = 0.0;

        for (var i = 0; i < members.Length; i++) {

            var best = double.MaxValue;
            var posA = _engines[members[i]].WorldExit;

            for (var j = 0; j < members.Length; j++) {

                if (i == j) {

                    continue;

                }

                var d = Transverse(_engines[members[j]].WorldExit - posA, axis).Length();

                if (d < best) {

                    best = d;

                }

            }

            sum += best;

        }

        return (float)(sum / members.Length);

    }

    private static double3 Transverse(double3 offset, double3 axis) => offset - axis * double3.Dot(offset, axis);

    private static float Smooth(float share) {

        share = Math.Clamp(share, 0.0f, 1.0f);

        return share * share * (3.0f - 2.0f * share);

    }

}
