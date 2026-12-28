using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Flight.Entry;

[InlineArray(HeatSkins.MaxHinges * 2)]
public struct HingeVectors {

    private float4 _element;

}

// Mirrors HeatSkin in Shaders/heat.glsl (std430, 272 bytes). Temperatures in kelvins; directions of the air are the way it comes from, in world axes.
[StructLayout(LayoutKind.Sequential)]
public struct GpuHeat {

    // xyz where the air comes from, w what of its heat reaches the hottest bare steel beyond the sheltered side's share.
    public float4 Flow;

    // Shield, bare steel and sheltered steel; w what the skin belongs to: 0 a stage, 1 a part, 2 an engine.
    public float4 Walls;

    // Nose, or a part's edges; engine end; z and w the heights the nose starts at and ends at.
    public float4 Ends;

    // Exhaust striking the fore and aft end, 0 to 1; z how far the engines' heat reaches up the stage.
    public float4 Wash;

    // xyz where the air came from as it left its marks, w how far the shield is scorched, 0 to 1.
    public float4 Scar;

    // The hottest that bare steel, sheltered steel and the engine end or a part's edges have been; w as Flow's, then.
    public float4 Peaks;

    // xyz the way that air ran, in the model's axes.
    public float4 Along;

    // xyz the normal of a part's plate in world axes, w how far its hinge is burned through, 0 to 1.
    public float4 Part;

    // Hinges: xyz middle in the model's axes and w temperature, then xyz axis and w half its length.
    public HingeVectors Hinges;

    // Engines: x kelvins of the nozzle's skirt, y height of its lip and z how far up from there it glows, in the model's axes.
    public float4 Skirt;

}

// What the air's heat has done to each stage, part and engine drawn this frame. A mesh's skin carries the place of its record in here.
public sealed class HeatSkins {

    public const int Capacity = 96;
    public const int MaxHinges = 4;

    // Below these nothing shows: no glow, no tint, no scorching.
    private const double FaintestGlow = 750;
    private const double FaintestTint = 540;
    private const double FaintestScorch = 0.03;

    // Joules per square metre that scorch the shield most of the way.
    private const double ScorchLoad = 9e7;

    // Metres up a stage that the heat at its engines reaches.
    private const float EngineReach = 5;

    private readonly GpuHeat[] _records = new GpuHeat[Capacity];

    public int Count { get; private set; }

    public ReadOnlySpan<GpuHeat> Records => _records.AsSpan(0, Count);

    public void Begin() => Count = 0;

    // Each returns the record's place counted from 1, or 0 where there is nothing to show.
    public int AddStage(Vessel vessel, int stage) {

        ref readonly var heat = ref vessel.StageHeat[stage];

        var definition = vessel.Vehicle.Stages[stage];
        var wash = vessel.Wash[stage];

        if (!Shows(heat) && wash.ForeHeat < 0.004 && wash.AftHeat < 0.004) {

            return 0;

        }

        var record = Common(vessel, stage, doubleQuat.Identity);

        record.Ends = new float4((float)heat.Nose, (float)heat.Engines, (float)(definition.Data.Length - definition.Data.NoseLength), (float)definition.Data.Length);
        record.Wash = new float4((float)wash.ForeHeat, (float)wash.AftHeat, EngineReach, 0);

        var hinge = 0;

        foreach (var p in definition.Parts) {

            if (hinge == MaxHinges || !vessel.Parts[p] || vessel.PartHeat[p].Hinge < FaintestGlow || HingeOf(vessel, p) is not { } line) {

                continue;

            }

            var pose = vessel.PartPoses[p];

            record.Hinges[hinge * 2] = new float4(SpaceMath.ToFloat(pose.Position + pose.Rotation * line.Middle - definition.Origin), (float)vessel.PartHeat[p].Hinge);
            record.Hinges[hinge * 2 + 1] = new float4(SpaceMath.ToFloat(pose.Rotation * line.Axis), (float)line.Half);
            hinge++;

        }

        return Add(record);

    }

    public int AddPart(Vessel vessel, int part) {

        ref readonly var heat = ref vessel.PartHeat[part];

        var stage = vessel.Vehicle.Parts[part].Stage;

        if (!Shows(vessel.StageHeat[stage]) && heat.Edge < FaintestGlow && heat.Peak < FaintestTint) {

            return 0;

        }

        var record = Common(vessel, stage, vessel.PartPoses[part].Rotation);

        // A winged craft's doors and flaps lie in its skin and are as hot as that is there.
        if (vessel.Vehicle.Stages[stage] is { Data.Wing: not null } winged && vessel.Vehicle.Parts[part].Data.Surface is null) {

            var foot = winged.Data.Length - (vessel.PartPoses[part].Position.Y - winged.Origin.Y);

            record.Ends = new float4((float)vessel.StageHeat[stage].Nose, 0, (float)(foot - winged.Data.NoseLength), (float)foot);

            return Add(record);

        }

        record.Walls.W = 1;
        record.Ends = new float4((float)heat.Edge, 0, 0, 0);
        record.Peaks.Z = (float)heat.Peak;

        var plate = vessel.Vehicle.Parts[part].Data.Surface is { } surface ? VehicleDefinition.Vector(surface.Normal, "normal") : double3.UnitZ;

        record.Part = new float4(SpaceMath.ToFloat(vessel.Rotation * (vessel.PartPoses[part].Rotation * double3.Normalize(plate))), (float)heat.Burn);

        if (heat.Hinge > FaintestGlow && HingeOf(vessel, part) is { } line) {

            record.Hinges[0] = new float4(SpaceMath.ToFloat(line.Middle), (float)heat.Hinge);
            record.Hinges[1] = new float4(SpaceMath.ToFloat(line.Axis), (float)line.Half);

        }

        return Add(record);

    }

    // One record serves all of a stage's engines.
    public int AddEngines(Vessel vessel, int stage) {

        var skirt = 0.0;
        var data = default(EngineData);

        foreach (var e in vessel.Vehicle.Stages[stage].Engines) {

            ref readonly var state = ref vessel.Engines[e];
            var engine = vessel.Vehicle.Engines[e].Engine;
            var burning = state.Phase is EnginePhase.Starting or EnginePhase.Running;

            if (engine.Data.Glow <= 0 || !burning && state.Cut <= 0) {

                continue;

            }

            var kelvin = engine.SkirtHeat(state.Clock, burning ? state.Level * state.Throttle : state.Cut * state.Throttle, burning);

            (skirt, data) = kelvin > skirt ? (kelvin, engine.Data) : (skirt, data);

        }

        if (skirt < FaintestGlow && vessel.StageHeat[stage].Engines < FaintestGlow && vessel.StageHeat[stage].EnginesPeak < FaintestTint) {

            return 0;

        }

        var record = Common(vessel, stage, doubleQuat.Identity);

        record.Walls.W = 2;
        record.Ends = new float4(0, (float)vessel.StageHeat[stage].Engines, 0, 0);
        record.Skirt = data is null ? float4.Zero : new float4((float)skirt, (float)(-data.Length * data.Long), (float)(data.ExitDiameter * 0.85), 0);

        return Add(record);

    }

    private static bool Shows(in StageHeat heat) {

        return Math.Max(Math.Max(heat.Tiles, heat.Skin), Math.Max(heat.Nose, heat.Engines)) > FaintestGlow || Math.Max(heat.SkinPeak, heat.EnginesPeak) > FaintestTint || heat.Load > FaintestScorch * ScorchLoad;

    }

    private static GpuHeat Common(Vessel vessel, int stage, doubleQuat pose) {

        ref readonly var heat = ref vessel.StageHeat[stage];

        var environment = vessel.Environment;
        var flow = environment.AirSpeed > 1 ? environment.AirVelocity / environment.AirSpeed : double3.Zero;
        var shielded = vessel.Vehicle.Stages[stage].Data.Thermal.ShieldAzimuthDeg is not null;
        var scar = double3.NormalizeOrZero(heat.Scar);

        return new GpuHeat {

            Flow = new float4(SpaceMath.ToFloat(flow), (float)Math.Max(heat.Exposure - Heating.Sheltered, 0.01)),
            Walls = new float4((float)(shielded ? heat.Tiles : heat.Skin), (float)heat.Skin, (float)heat.Lee, 0),
            Scar = new float4(SpaceMath.ToFloat(vessel.Rotation * scar), shielded ? (float)(1 - Math.Exp(-heat.Load / ScorchLoad)) : 0),
            Peaks = new float4((float)heat.SkinPeak, (float)heat.LeePeak, (float)heat.EnginesPeak, (float)Math.Max(heat.PeakExposure - Heating.Sheltered, 0.01)),
            Along = new float4(SpaceMath.ToFloat(doubleQuat.Conjugate(pose) * -scar), 0),

        };

    }

    // The line a flap turns about, in its own frame.
    public static (double3 Middle, double3 Axis, double Half)? HingeOf(Vessel vessel, int part) {

        var slot = vessel.Vehicle.Parts[part];

        if (slot.Steer is not { } motion || slot.Data.Surface is not { } surface) {

            return null;

        }

        return (VehicleDefinition.Vector(motion.Pivot, "pivot"), double3.Normalize(VehicleDefinition.Vector(motion.Axis, "axis")), Math.Sqrt(surface.Area) * 0.95);

    }

    private int Add(in GpuHeat record) {

        if (Count == Capacity) {

            return 0;

        }

        _records[Count] = record;

        return ++Count;

    }

}
