using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Exhaust;

// Live tuning and environment overrides controlled from PlumePanel for rapid visual iteration.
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

    // Triggers a synthetic ignition transient replay across all currently lit engines.
    public bool ReplayIgnitionRequested;

}

// Collects every burning engine across all vessels, dynamically clusters neighbouring bells, evaluates Waterfall
// controller curves into GPU-ready layers, builds vessel hull SDFs for inter-vessel deflection, traces surface
// strikes for luminous wall-jets and persistent volumetric smoke, and feeds dynamic point lights.
public sealed class ExhaustSystem {

    public const int MaxVolumes = 160;
    public const int MaxLayers = 512;
    public const int MaxHulls = 128;
    public const int MaxHullIndices = 512;

    // Physical HDR radiance reference calibrated so the plume body shows rich colour, shock cells, and turbulent
    // filaments while Mach-diamond peaks and the throat punch cleanly into HDR bloom.
    private const float BaseRadiance = 3.2e5f;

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
        public float IgnitionProgress;
        public int ClusterId;

    }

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
    private readonly Dictionary<EngineData, ExhaustEffectDefinition> _engineEffects = [];
    private readonly Dictionary<VehicleDefinition, VehicleHullCache> _vehicleHulls = [];

    // Tracks startup elapsed time per (VesselId, EngineIndex) so ignition transients fire cleanly on spool-up.
    private readonly Dictionary<long, float> _ignitionTimers = [];
    private readonly List<long> _staleTimers = [];

    private readonly ActiveEngine[] _engines = new ActiveEngine[128];
    private readonly HullRecord[] _hulls = new HullRecord[MaxHulls];
    private readonly GpuPlumeVolume[] _volumes = new GpuPlumeVolume[MaxVolumes];
    private readonly GpuEffectLayer[] _layers = new GpuEffectLayer[MaxLayers];
    private readonly GpuHullSdf[] _gpuHulls = new GpuHullSdf[MaxHulls];
    private readonly int[] _hullIndices = new int[MaxHullIndices];

    private int _volumeCount;
    private int _layerCount;
    private int _hullCount;
    private int _hullIndexCount;
    private int _clusterCount;
    private int _activeEngineCount;
    private int _strikeCount;

    public ExhaustSystem(
        FlightSimulation simulation,
        CelestialSystem bodies,
        FloatingOrigin origin,
        PointLights lights,
        VehicleCatalog vehicles,
        ExhaustEffectCatalog catalog,
        FlightController? flight = null,
        ModelLibrary? models = null) {

        _simulation = simulation;
        _bodies = bodies;
        _origin = origin;
        _lights = lights;
        _catalog = catalog;

        // Validate every vehicle engine's exhaust template and pre-bake accurate mesh-derived hull SDF profiles at startup.
        foreach (var vehicle in vehicles.Vehicles) {

            foreach (var slot in vehicle.Engines) {

                _engineEffects[slot.Engine.Data] = catalog.Find(slot.Engine.Data.Exhaust);

            }

            _vehicleHulls[vehicle] = BuildVehicleHullCache(vehicle, flight, models);

        }

    }

    // Extracts exact tapered frustum slices from each stage's loaded .glb mesh and exact local OBBs from each part mesh,
    // falling back to a smooth parametric cylinder/ogive approximation if no model is bound.
    private static VehicleHullCache BuildVehicleHullCache(VehicleDefinition vehicle, FlightController? flight, ModelLibrary? models) {

        var stageSlices = new ModelLibrary.HullSlice[vehicle.Stages.Length][];

        for (var s = 0; s < vehicle.Stages.Length; s++) {

            var stage = vehicle.Stages[s];
            var modelIndex = flight?.StageModel(vehicle, s) ?? -1;
            var extracted = models is not null && modelIndex >= 0 ? models.BuildAxisProfile(modelIndex, maxSegments: 7) : [];

            if (extracted.Length > 0) {

                stageSlices[s] = extracted;

            } else {

                stageSlices[s] = BuildParametricStageProfile(stage);

            }

        }

        var partBoxes = new PartHullBox?[vehicle.Parts.Length];

        for (var p = 0; p < vehicle.Parts.Length; p++) {

            var modelIndex = flight?.PartModel(vehicle, p) ?? -1;

            if (models is not null && modelIndex >= 0 && models.TryGetBounds(modelIndex, out var min, out var max)) {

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

    public ReadOnlySpan<GpuPlumeVolume> Volumes => _volumes.AsSpan(0, _volumeCount);

    public ReadOnlySpan<GpuEffectLayer> Layers => _layers.AsSpan(0, _layerCount);

    public ReadOnlySpan<GpuHullSdf> Hulls => _gpuHulls.AsSpan(0, _hullCount);

    public ReadOnlySpan<int> HullIndices => _hullIndices.AsSpan(0, _hullIndexCount);

    public int ActiveEngineCount => _activeEngineCount;

    public int ClusterCount => _clusterCount;

    public int StrikeCount => _strikeCount;

    public void Update(double deltaTime, double universalTime, double3 cameraPosition, float cameraFovYRad) {

        _volumeCount = 0;
        _layerCount = 0;
        _hullCount = 0;
        _hullIndexCount = 0;
        _clusterCount = 0;
        _activeEngineCount = 0;
        _strikeCount = 0;

        var dt = (float)Math.Clamp(deltaTime, 0.0, 0.1);
        var overrideEffect = Debug.EffectOverride is { Length: > 0 } id ? _catalog.TryFind(id) : null;

        if (Debug.ReplayIgnitionRequested) {

            _ignitionTimers.Clear();
            Debug.ReplayIgnitionRequested = false;

        }

        CollectVesselHulls();
        CollectActiveEngines(dt, overrideEffect);

        if (_activeEngineCount > 0) {

            BuildClustersAndVolumes(universalTime, cameraPosition, cameraFovYRad);

        }

    }

    // Builds accurate multi-slice hull frustums and live-transformed part OBBs (flaps, grid fins, legs) for every vessel.
    private void CollectVesselHulls() {

        var vessels = _simulation.Vessels;

        for (var v = 0; v < vessels.Count && _hullCount < MaxHulls; v++) {

            var vessel = vessels[v];
            var vehicle = vessel.Vehicle;

            if (!_vehicleHulls.TryGetValue(vehicle, out var cache)) {

                continue;

            }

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
                    var aftLocal = new double3(0, stage.Base + slice.Y0, 0);
                    var foreLocal = new double3(0, stage.Base + slice.Y1, 0);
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

    private void CollectActiveEngines(float dt, ExhaustEffectDefinition? overrideEffect) {

        var vessels = _simulation.Vessels;

        for (var v = 0; v < vessels.Count; v++) {

            var vessel = vessels[v];
            var vehicle = vessel.Vehicle;

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (!vessel.Stages[s]) {

                    continue;

                }

                var stage = vehicle.Stages[s];

                foreach (var e in stage.Engines) {

                    var state = vessel.Engines[e];
                    var slot = vehicle.Engines[e];
                    var key = ((long)vessel.Id << 16) | (uint)e;

                    // Decouple staging/arming from visual combustion: zero throttle never renders active plumes or lights.
                    var throttle = (float)(vessel.Controls.Throttle < 0.005 ? 0.0 : Math.Max(vessel.Controls.Throttle, slot.Engine.Data.MinThrottle));
                    var effectiveLevel = (float)Math.Clamp(state.Level * throttle, 0.0, 1.0);

                    if (effectiveLevel <= 0.005f || state.Thrust <= 1.0) {

                        _ignitionTimers.Remove(key);

                        continue;

                    }

                    if (_activeEngineCount >= _engines.Length) {

                        return;

                    }

                    var effect = overrideEffect ?? _engineEffects[slot.Engine.Data];

                    var elapsed = _ignitionTimers.TryGetValue(key, out var prev) ? prev + dt : 0.0f;

                    _ignitionTimers[key] = elapsed;

                    var pose = vessel.EnginePoses[e];
                    var downLocal = double3.Normalize(double3.Cross(state.Gimbal, double3.UnitY) + double3.UnitY) * -1.0;
                    var exitLocal = pose.Position + downLocal * slot.Engine.Data.Length;
                    var worldExit = vessel.Position + vessel.Rotation * exitLocal;
                    var worldAxis = double3.Normalize(vessel.Rotation * downLocal);
                    var rightLocal = double3.Cross(downLocal, double3.UnitZ);

                    if (rightLocal.LengthSquared() < 1e-4) {

                        rightLocal = double3.Cross(downLocal, double3.UnitX);

                    }

                    var worldRight = double3.Normalize(vessel.Rotation * double3.Normalize(rightLocal));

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
                        Level = effectiveLevel,
                        Throttle = effectiveLevel,
                        Thrust = (float)state.Thrust,
                        IgnitionProgress = Math.Clamp(elapsed / effect.IgnitionDuration, 0.0f, 1.0f),
                        ClusterId = -1,

                    };

                }

            }

        }

        // Prune timers for removed vessels so the dictionary stays bounded across stage separations.
        if (_ignitionTimers.Count > _activeEngineCount + 16) {

            _staleTimers.Clear();

            foreach (var key in _ignitionTimers.Keys) {

                var vesselId = (int)(key >> 16);
                var alive = false;

                for (var v = 0; v < vessels.Count; v++) {

                    if (vessels[v].Id == vesselId) {

                        alive = true;

                        break;

                    }

                }

                if (!alive) {

                    _staleTimers.Add(key);

                }

            }

            foreach (var key in _staleTimers) {

                _ignitionTimers.Remove(key);

            }

        }

    }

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

            EmitCluster(members[..memberCount], universalTime, cameraPosition, cameraFovYRad);

        }

    }

    private void EmitCluster(ReadOnlySpan<int> members, double universalTime, double3 cameraPosition, float cameraFovYRad) {

        ref readonly var first = ref _engines[members[0]];
        var vessel = first.Vessel;
        var stage = vessel.Vehicle.Stages[first.StageIndex];

        var exitWeighted = double3.Zero;
        var axisWeighted = double3.Zero;
        var totalWeight = 0.0;
        var totalThrust = 0.0;
        var totalArea = 0.0;
        var avgThrottle = 0.0;
        var avgLevel = 0.0;
        var avgIgnition = 0.0;
        var dominantThrust = -1.0;
        var dominantIndex = members[0];

        for (var i = 0; i < members.Length; i++) {

            ref readonly var eng = ref _engines[members[i]];
            var w = Math.Max(eng.Thrust, 100.0 * eng.Level);

            exitWeighted += eng.WorldExit * w;
            axisWeighted += eng.WorldAxis * w;
            totalWeight += w;
            totalThrust += eng.Thrust;
            totalArea += Math.PI * eng.ExitRadius * eng.ExitRadius;
            avgThrottle += eng.Throttle;
            avgLevel += eng.Level;
            avgIgnition += eng.IgnitionProgress;

            if (w > dominantThrust) {

                dominantThrust = w;
                dominantIndex = members[i];

            }

        }

        if (totalWeight <= 1e-3) {

            return;

        }

        var clusterExit = exitWeighted / totalWeight;
        var clusterAxis = double3.Normalize(axisWeighted);
        var clusterRight = _engines[dominantIndex].WorldRight;

        // Re-orthogonalize right vector against the merged cluster axis.
        clusterRight = double3.Normalize(clusterRight - clusterAxis * double3.Dot(clusterRight, clusterAxis));

        var equivalentRadius = (float)Math.Sqrt(totalArea / Math.PI);
        var meanThrottle = (float)(avgThrottle / members.Length);
        var meanLevel = (float)(avgLevel / members.Length);
        var meanIgnition = (float)(avgIgnition / members.Length);

        // Compute tight geometric footprint of the lit bells so the merged column stays flush inside the stage skirt.
        var maxRingCenter = 0.0;
        var outerBellRadius = 0.0f;

        for (var i = 0; i < members.Length; i++) {

            ref readonly var eng = ref _engines[members[i]];
            var radial = Transverse(eng.WorldExit - clusterExit, clusterAxis).Length();

            if (radial > maxRingCenter) {

                maxRingCenter = radial;
                outerBellRadius = eng.ExitRadius;

            }

        }

        var rawEnvelope = members.Length > 1 ? (float)maxRingCenter + outerBellRadius * 0.65f : first.ExitRadius;
        var stageCap = (float)(stage.Radius * 0.94);
        var clusterRadius = members.Length > 1 ? MathF.Min(MathF.Max(equivalentRadius, rawEnvelope), stageCap) : first.ExitRadius;

        // Ambient atmosphere (with optional live debug override for testing vacuum/high-altitude on the pad).
        var ambientPressure = ResolveAmbientPressure(vessel);
        var freestreamMach = (float)vessel.Environment.Mach;
        ref readonly var dominant = ref _engines[dominantIndex];
        var dominantDef = dominant.Slot.Engine;
        var clusterEffect = dominant.Effect;

        var thinning = Debug.OverrideAtmosphere
            ? Debug.AtmosphereThinning
            : (float)dominantDef.Thinning(ambientPressure, Math.Max(meanLevel, 0.15f));

        var expansionRatio = Debug.OverrideAtmosphere
            ? MathF.Pow(10.0f, Debug.AtmosphereThinning * 4.0f)
            : (float)dominantDef.ExpansionRatio(ambientPressure, Math.Max(meanLevel, 0.15f));

        // Sea-level jets stay tightly collimated (~0.02..0.036 slope); as ambient pressure drops through mid-ascent
        // and toward MECO/vacuum, the entire plume expands smoothly and substantially into a curved Prandtl-Meyer bell.
        var baseSpread = expansionRatio < 1.0f
            ? float.Lerp(0.018f, 0.036f, expansionRatio)
            : float.Lerp(0.036f, 0.52f, MathF.Pow(thinning, 0.72f));

        // Base visible plume length; per-layer Mach stretch curves in exhaust.json handle supersonic elongation without double-scaling.
        var baseLength = clusterRadius * float.Lerp(clusterEffect.LengthSeaLevel, clusterEffect.LengthVacuum, thinning) * MathF.Sqrt(MathF.Max(meanLevel, 0.05f));

        // Compute nearest-neighbour spacing to find where individual bells dynamically merge into one super-column.
        var avgNeighborDist = ComputeMeanNearestNeighbor(members, clusterAxis);
        var mergeStart = members.Length > 1
            ? MathF.Max(avgNeighborDist * 0.55f / MathF.Max(baseSpread + 0.16f, 0.16f), dominant.ExitRadius * 1.6f) * Debug.MergeDistanceScale
            : dominant.ExitRadius * 5.0f;

        var mergeEnd = mergeStart * (members.Length > 1 ? 2.4f : 2.0f);

        // Gather vessel hull SDFs that this cluster's exhaust can actually strike (other vessels + lower stages on same vessel).
        var (firstHullIdx, hullIdxCount) = CollectRelevantHulls(vessel.Id, first.StageIndex, clusterExit, clusterAxis, baseLength, clusterRadius);

        // Ray-check terrain/pad/ocean surface strike along the exhaust axis for luminous pad wall-jets.
        var hasStrike = TraceGroundStrike(
            vessel,
            clusterExit,
            clusterAxis,
            baseLength,
            clusterRadius,
            baseSpread,
            universalTime,
            out var strikeDistance,
            out var strikeNormal,
            out var wallReach,
            out var wallThickness);

        // Keep cluster shock cell spacing proportional to visible plume length so 5-6 collective diamonds sit cleanly down the core.
        var clusterCellSpacing = (float)dominantDef.ShockCellSpacing(ambientPressure, Math.Max(meanLevel, 0.15f)) * MathF.Max(clusterRadius / MathF.Max(dominant.ExitRadius, 0.1f), 1.0f) * 0.55f;
        var clusterMismatch = (float)Math.Clamp(Math.Abs(Math.Log(Math.Max(expansionRatio, 1e-4))) / 0.22, 0.25, 1.0);
        var clusterStartLocal = _origin.ToLocal(clusterExit);
        var clusterAxisF = SpaceMath.ToFloat(clusterAxis);
        var clusterRightF = SpaceMath.ToFloat(clusterRight);

        var cameraDist = (cameraPosition - clusterExit).Length();
        var pixelScale = Math.Max(cameraDist * Math.Tan(cameraFovYRad * 0.5) * 2.0 / 900.0, 1e-4);
        var approxNozzlePixels = dominant.ExitRadius * 2.0 / pixelScale;
        var approxPlumePixels = baseLength / pixelScale;

        // Tier 2: Merged Cluster Volume (afterburning sheath, coalesced core, soot column, vacuum fan, hull deflection).
        if (Debug.ShowClusterLayer && _volumeCount < MaxVolumes) {

            var firstLayer = _layerCount;
            var maxLayerLength = baseLength;
            var maxLayerSpread = baseSpread;
            var maxLayerRadius = clusterRadius;
            var clusterHasExtinction = false;

            PushEffectLayers(
                clusterEffect,
                ExhaustLayerScope.Cluster,
                meanLevel,
                thinning,
                freestreamMach,
                meanIgnition,
                clusterRadius,
                baseLength,
                baseSpread,
                1.0f,
                ref maxLayerLength,
                ref maxLayerSpread,
                ref maxLayerRadius,
                ref clusterHasExtinction);

            var layerCount = _layerCount - firstLayer;

            if (layerCount > 0) {

                // Trim bounding length tightly past the ground strike so we don't raymarch underground.
                var boundLength = hasStrike ? MathF.Min(maxLayerLength, strikeDistance + clusterRadius * 0.5f) : maxLayerLength;
                var effectiveSpread = maxLayerSpread + 0.03f;

                // Scale cluster raymarch steps smoothly with screen footprint: full quality up close, leaner far away.
                var screenFactor = (float)Math.Clamp(approxPlumePixels / 260.0, 0.58, 1.0);
                var clusterSteps = Math.Max((int)MathF.Round(ClusterStepCount * screenFactor), 18);

                _volumes[_volumeCount++] = new GpuPlumeVolume {

                    OriginRadius = new float4(clusterStartLocal, maxLayerRadius),
                    AxisLength = new float4(clusterAxisF, MathF.Max(boundLength, 0.5f)),
                    RightSpread = new float4(clusterRightF, effectiveSpread),
                    Shape = new float4(members.Length > 1 ? mergeStart * 0.50f : dominant.ExitRadius * 1.5f, mergeEnd, clusterCellSpacing, clusterMismatch * (1.0f - thinning)),
                    Flow = new float4(meanLevel, thinning, (vessel.Id * 17 + first.StageIndex * 7) * 0.37f, meanIgnition),
                    Strike = hasStrike ? new float4(SpaceMath.ToFloat(strikeNormal), strikeDistance) : float4.Zero,
                    Surface = new float4(wallReach, wallThickness, 1.0f, 1.25f),
                    LayerRange = new int4(firstLayer, layerCount, (int)PlumeVolumeScope.Cluster, clusterSteps),
                    HullRange = new int4(firstHullIdx, hullIdxCount, members.Length, clusterHasExtinction ? 1 : 0),

                };

            }

        }

        // Tier 3: Luminous radial wall-jet crown hugging the struck pad / terrain / ocean surface (fades cleanly as the booster climbs clear).
        if (hasStrike && Debug.ShowImpingementLayer && _volumeCount < MaxVolumes) {

            var wallFade = MathF.Pow(Math.Clamp(1.0f - strikeDistance / MathF.Max(baseLength * 0.48f, 18.0f), 0.0f, 1.0f), 1.6f);

            if (wallFade > 0.03f) {

                var firstLayer = _layerCount;
                var dummyLen = wallReach;
                var dummySpread = 0.0f;
                var dummyRad = wallReach;
                var wallHasExtinction = false;

                PushEffectLayers(
                    clusterEffect,
                    ExhaustLayerScope.Impingement,
                    meanLevel,
                    thinning,
                    freestreamMach,
                    meanIgnition,
                    clusterRadius,
                    wallReach,
                    0.0f,
                    1.0f,
                    ref dummyLen,
                    ref dummySpread,
                    ref dummyRad,
                    ref wallHasExtinction);

                var layerCount = _layerCount - firstLayer;

                if (layerCount > 0) {

                    var strikePos = clusterExit + clusterAxis * strikeDistance;
                    var strikeRight = double3.Normalize(clusterRight - strikeNormal * double3.Dot(clusterRight, strikeNormal));

                    _volumes[_volumeCount++] = new GpuPlumeVolume {

                        OriginRadius = new float4(_origin.ToLocal(strikePos), wallReach),
                        AxisLength = new float4(SpaceMath.ToFloat(strikeNormal), wallThickness),
                        RightSpread = new float4(SpaceMath.ToFloat(strikeRight), 0.0f),
                        Shape = new float4(clusterRadius + strikeDistance * baseSpread, wallReach, 0.0f, 0.0f),
                        Flow = new float4(meanLevel * wallFade, thinning, (vessel.Id * 31 + 11) * 0.29f, meanIgnition),
                        Strike = new float4(SpaceMath.ToFloat(strikeNormal), strikeDistance),
                        Surface = new float4(wallReach, wallThickness, wallFade, 1.0f),
                        LayerRange = new int4(firstLayer, layerCount, (int)PlumeVolumeScope.WallJet, WallJetStepCount),
                        HullRange = new int4(firstHullIdx, hullIdxCount, 0, wallHasExtinction ? 1 : 0),

                    };

                }

            }

        }

        // Tier 1: Individual near-nozzle Mach diamonds, ignition transients, and glowing bell interiors per lit engine.
        // Distance LOD skips individual bells once a single nozzle spans fewer than ~2.5 pixels on screen.
        if (Debug.ShowEngineLayer && approxNozzlePixels >= 2.5) {

            // Scale per-engine near-field radiance gently with cluster overlap so 33 overlapping bells preserve
            // crisp individual Mach diamond contrast instead of saturating to solid white.
            var overlapScale = 1.0f / MathF.Pow(MathF.Max(members.Length, 1.0f), 0.36f);
            var engineStepFactor = (float)Math.Clamp(approxNozzlePixels / 24.0, 0.65, 1.0);
            var baseEngineSteps = Math.Max((int)MathF.Round(EngineStepCount * engineStepFactor), 8);

            for (var i = 0; i < members.Length && _volumeCount < MaxVolumes; i++) {

                ref readonly var eng = ref _engines[members[i]];
                var def = eng.Slot.Engine;
                var engThinning = Debug.OverrideAtmosphere
                    ? Debug.AtmosphereThinning
                    : (float)def.Thinning(ambientPressure, Math.Max(eng.Level, 0.15f));

                var engRatio = Debug.OverrideAtmosphere
                    ? MathF.Pow(10.0f, Debug.AtmosphereThinning * 4.0f)
                    : (float)def.ExpansionRatio(ambientPressure, Math.Max(eng.Level, 0.15f));

                var engSpread = engRatio < 1.0f
                    ? float.Lerp(0.01f, 0.035f, engRatio)
                    : float.Lerp(0.035f, 0.34f, MathF.Pow(engThinning, 0.80f));

                var engCell = (float)def.ShockCellSpacing(ambientPressure, Math.Max(eng.Level, 0.15f));
                var engMismatch = (float)Math.Clamp(Math.Abs(Math.Log(Math.Max(engRatio, 1e-4))) / 0.20, 0.35, 1.0);

                // Near-nozzle cone extends smoothly through the merge zone (longer when alone so 1-3 engines show full diamond trains).
                var nearLength = members.Length > 6
                    ? MathF.Min(MathF.Max(mergeEnd * 1.35f, engCell * 3.8f), 22.0f)
                    : MathF.Max(engCell * 6.5f, eng.ExitRadius * 16.0f);

                if (hasStrike) {

                    nearLength = MathF.Min(nearLength, strikeDistance + eng.ExitRadius * 0.4f);

                }

                var firstLayer = _layerCount;
                var maxLen = nearLength;
                var maxSpread = engSpread;
                var maxRad = eng.ExitRadius;
                var engHasExtinction = false;

                PushEffectLayers(
                    eng.Effect,
                    ExhaustLayerScope.Engine,
                    eng.Level,
                    engThinning,
                    freestreamMach,
                    eng.IgnitionProgress,
                    eng.ExitRadius,
                    nearLength,
                    engSpread,
                    overlapScale,
                    ref maxLen,
                    ref maxSpread,
                    ref maxRad,
                    ref engHasExtinction);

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
                        Flow = new float4(eng.Level, engThinning, (eng.EngineIndex * 13.37f + vessel.Id * 5.1f) % 97.0f, eng.IgnitionProgress),
                        Strike = float4.Zero,
                        Surface = new float4(bellTint, 1.05f),
                        LayerRange = new int4(0, 0, (int)PlumeVolumeScope.Engine, 6),
                        HullRange = new int4(0, 0, 0, 0),

                    };

                    continue;

                }

                // Multi-engine clusters fade each individual bell cleanly into the merged super-column.
                var engMergeStart = members.Length > 1 ? mergeStart : nearLength * 0.72f;
                var engMergeEnd = members.Length > 1 ? mergeEnd : nearLength;

                _volumes[_volumeCount++] = new GpuPlumeVolume {

                    OriginRadius = new float4(_origin.ToLocal(eng.WorldExit), maxRad),
                    AxisLength = new float4(SpaceMath.ToFloat(eng.WorldAxis), MathF.Max(maxLen, 0.4f)),
                    RightSpread = new float4(SpaceMath.ToFloat(eng.WorldRight), maxSpread + 0.025f),
                    Shape = new float4(engMergeStart, engMergeEnd, MathF.Max(engCell, 0.2f), engMismatch),
                    Flow = new float4(eng.Level, engThinning, (eng.EngineIndex * 13.37f + vessel.Id * 5.1f) % 97.0f, eng.IgnitionProgress),
                    Strike = hasStrike ? new float4(SpaceMath.ToFloat(strikeNormal), strikeDistance) : float4.Zero,
                    Surface = new float4(bellTint, 1.05f),
                    LayerRange = new int4(firstLayer, layerCount, (int)PlumeVolumeScope.Engine, baseEngineSteps),
                    HullRange = new int4(firstHullIdx, hullIdxCount, 0, engHasExtinction ? 1 : 0),

                };

            }

        }

        // Dynamic plume illumination: flickers subtly with high-frequency acoustic rumble and lights the rocket, tower, and launch steam.
        var flicker = 0.94f + 0.06f * MathF.Sin((float)(universalTime * 47.0 + vessel.Id * 3.1)) * MathF.Cos((float)(universalTime * 29.0));
        var altitudeFade = float.Lerp(1.0f, Math.Max(clusterEffect.SmokeSoot * 0.7f, 0.10f), thinning);
        var lightAnchor = hasStrike
            ? clusterExit + clusterAxis * Math.Min(strikeDistance * 0.85, baseLength * 0.22)
            : clusterExit + clusterAxis * float.Lerp(baseLength * 0.18f, clusterRadius * 0.35f, thinning);

        var power = BaseRadiance * clusterEffect.LightPower * meanLevel * altitudeFade * flicker * clusterRadius * clusterRadius * baseLength * 0.016f;

        _lights.Add(_origin.ToLocal(lightAnchor), MathF.Max(clusterRadius * 2.4f, 1.8f), clusterEffect.LightColor * power);

        // Tight nozzle-bell exit illumination so engine bells themselves glow brightly inside even in clean vacuum burns.
        if (thinning > 0.25f) {

            var bellLightPos = clusterExit - clusterAxis * (dominant.ExitRadius * 0.15);
            var bellPower = BaseRadiance * MathF.Max(clusterEffect.LightPower, 0.55f) * meanLevel * flicker * clusterRadius * clusterRadius * 0.42f;

            _lights.Add(_origin.ToLocal(bellLightPos), MathF.Max(clusterRadius * 0.85f, 0.6f), float3.Lerp(clusterEffect.LightColor, new float3(1.0f, 0.88f, 0.92f), 0.45f) * bellPower);

        }

        // When striking the pad, add a warm ground-bounce light right inside the rolling deluge steam for rich internal illumination.
        if (hasStrike) {

            var groundLightPos = clusterExit + clusterAxis * Math.Max(strikeDistance - 1.2, 0.0) + strikeNormal * Math.Max(wallThickness * 0.65, 2.0);

            _lights.Add(_origin.ToLocal(groundLightPos), MathF.Max(wallReach * 0.35f, 4.0f), clusterEffect.LightColor * (power * 0.85f));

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
        ref bool hasExtinction) {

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

                intensity *= layer.IgnitionEnvelope.Evaluate(ignitionProgress);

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

            var length = baseLength * layer.LengthScale * layer.ThrottleLength.Evaluate(throttle) * layer.AtmosphereLength.Evaluate(thinning) * layer.MachStretch.Evaluate(mach);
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

            _layers[_layerCount++] = new GpuEffectLayer {

                InnerColorIntensity = new float4(layer.InnerColor, radiance),
                OuterColorExtinction = new float4(layer.OuterColor, scaledExtinction),
                TailColorFalloff = new float4(layer.TailColor, layer.AxialFalloff),
                AlbedoHollow = new float4(layer.Albedo, layer.Hollowness),
                Geometry = new float4(MathF.Max(length, 0.2f), MathF.Max(radius, 0.05f), MathF.Max(spread, 0.0f), layer.RadialPower),
                Detail = new float4(layer.DiamondSharpness, layer.DiamondCount, layer.NoiseAmplitude * Debug.TurbulenceBoost, layer.NoiseFrequency),
                Motion = new float4(layer.ScrollSpeed, layer.TurbulenceStart, (float)layer.Kind, 0.0f),

            };

        }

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

    private (int First, int Count) CollectRelevantHulls(int vesselId, int stageIndex, double3 exit, double3 axis, float length, float radius) {

        var first = _hullIndexCount;
        var maxImpingeRange = Math.Min(length * 0.65, 80.0);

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
        out float wallThickness) {

        strikeDistance = 0.0f;
        strikeNormal = double3.UnitY;
        wallReach = 0.0f;
        wallThickness = 0.0f;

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

}
