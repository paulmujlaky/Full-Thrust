using Brutal.Numerics;
using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Exhaust;

// Exhaust let go high up opens into a fan kilometres across. It glows by the bell, and further out the sun picks out the soot and ice in it.
public sealed partial class ExhaustSystem {

    // Pascals of air below which soot and ice show in the sun, and at which they do in full.
    private const double IceOnset = 6000;
    private const double IceFull = 50;

    private const double WidestFan = 2500;
    private const double LongestFan = 12_000;

    // Metres a second the gas runs at, as far as its first and last can be seen to move.
    private const double GasSpeed = 2800;

    // Square metres of ice and soot a metre out from the bell of a meganewton, and how that grows with thrust.
    private const double FanIce = 0.9;
    private const double IceGrowth = 0.65;

    // Share of the light on it that comes off towards the eye, by and large.
    private const double IcePhase = 0.06;

    // Exposed brightness a fan is lifted to this many exit radii out where daylight would drown it, and the most it is lifted.
    private const double FanSeen = 0.11;
    private const double SeenAt = 24;
    private const double MostLift = 7;

    // Share of its ice that shows from within, where it is only a veil over everything.
    private const double Within = 0.08;

    // How much wider the thinnest of the gas that shows gets than the gas that pushes.
    private const double FanFlare = 2.4;

    // How fast air it runs into sweeps a fan back, next to how a jet drifts.
    private const double FanLean = 0.8;

    private sealed class Fan {

        public required Vessel Vessel;
        public required int Stage;
        public double3 Exit;
        public double3 Axis;
        public double3 Right;
        public GpuPlumeVolume Volume;
        public GpuEffectLayer Layer;
        public double Ended;
        public bool Live;

    }

    private readonly List<Fan> _fans = [];

    // Where the sun and the exposure are read from; without it no fan is sunlit.
    public SceneLighting? Lighting { get; set; }

    public int FanStepCount { get; set; } = 20;

    // How far the pressure lets soot and ice show, 0 to 1, and how much wider the gas that shows gets with that.
    private static double IceOpen(double pressure) => Math.Clamp(Math.Log(IceOnset / Math.Max(pressure, 1e-3)) / Math.Log(IceOnset / IceFull), 0, 1);

    private static double FlareOf(double pressure) => double.Lerp(1, FanFlare, IceOpen(pressure));

    private void EmitFan(Vessel vessel, int stage, in ActiveEngine engine, in Bundle column, float thinning, double pressure, (int First, int Count) hulls, float4 rival, (float4 Near, float4 Far) wake, bool struck, double3 cameraPosition) {

        var effect = engine.Effect;
        ExhaustLayerDefinition? layer = null;

        foreach (var candidate in effect.Layers) {

            layer = candidate.Kind == ExhaustLayerKind.VacuumFan ? candidate : layer;

        }

        if (layer is null || !IsLayerVisible(layer) || struck || _volumeCount >= MaxVolumes || _layerCount >= MaxLayers) {

            return;

        }

        var open = IceOpen(pressure);
        var glow = layer.Intensity * layer.ThrottleIntensity.Evaluate(column.Level) * layer.AtmosphereIntensity.Evaluate(thinning) * Debug.RadianceScale;

        if (glow <= 1e-4f && open <= 0 || column.Level < 0.01f) {

            return;

        }

        var definition = engine.Slot.Engine;
        var flow = FlowOf(vessel, definition, column.Throttle, pressure, column.Axis, column.Radius, column.Thrust);

        flow = flow with { Settled = Math.Min(Math.Max(flow.Settled, column.Radius * 1.05) * FlareOf(pressure), WidestFan), Turn = Math.Max(flow.Turn, 0.05) };

        var length = Math.Min(Math.Min(flow.Settled * 4 + column.Radius * 24, LongestFan), flow.Halt * 1.1);
        var bounds = ConeRound(flow, length, 1, 0, true);
        var bend = BendOver(flow with { Bend = flow.Bend * FanLean }, length, ref bounds);
        var veiled = double.Lerp(1, Within, Inside(flow, length, cameraPosition - column.Exit, column.Axis));
        var ice = Ice(vessel, column, open) * veiled * effect.FanIce;

        glow *= (float)Math.Sqrt(veiled);

        // What stands close in the way breaks the fan up, and glows brighter than it.
        if (wake.Near.W > 0) {

            var gap = float3.Dot(wake.Near.XYZ - _origin.ToLocal(column.Exit), SpaceMath.ToFloat(column.Axis)) / column.Radius;

            ice *= double.Lerp(0.3, 1, Smooth(gap / 30.0f));
            glow *= float.Lerp(0.3f, 1.0f, Smooth(gap / 8.0f));

        }

        // An engine's own clock says how long it has burnt; one that never stops has filled its fan.
        var burnt = engine.Slot.Index >= 0 ? vessel.Engines[engine.EngineIndex].Clock - definition.Data.Cycle.LightAt : vessel.MotorPart >= 0 ? vessel.MotorClock : _simulation.Time - vessel.PartedAt;
        var reached = (float)Math.Max(Math.Max(burnt, 0) * GasSpeed + column.Radius * 4, column.Radius * 4);

        var gpu = new GpuEffectLayer {

            InnerColorIntensity = new float4(layer.InnerColor, BaseRadiance * glow / MathF.Max(MathF.Pow(column.Radius, 0.65f), 0.35f)),
            OuterColorExtinction = new float4(layer.OuterColor, 0.0f),
            TailColorFalloff = new float4(layer.TailColor, 1.0f),
            Geometry = new float4((float)length, column.Radius, 0.0f, 1.0f),
            Motion = new float4(0.0f, 0.0f, (float)ExhaustLayerKind.VacuumFan, 0.0f),

        };

        var volume = new GpuPlumeVolume {

            OriginRadius = new float4(_origin.ToLocal(column.Exit), column.Radius),
            AxisLength = new float4(SpaceMath.ToFloat(column.Axis), (float)length),
            RightSpread = new float4(SpaceMath.ToFloat(column.Right), 0.0f),
            Shape = new float4(reached, 0.0f, 0.0f, 0.0f),
            Flow = new float4(column.Level, thinning, vessel.Id * 0.31f + stage * 0.17f, 0.0f),
            Surface = new float4(0.84f, 0.92f, 1.0f, (float)ice),
            LayerRange = new int4(_layerCount, 1, (int)PlumeVolumeScope.Fan, FanStepCount),
            HullRange = new int4(hulls.First, hulls.Count, 0, 1),
            Bounds = new float4(bounds.X, bounds.Y, 1.0f, 0.0f),
            WakeNear = wake.Near,
            WakeFar = wake.Far,
            Rival = rival,
            Edge = EdgeOf(flow),
            Shocks = ShocksOf(flow),
            Bend = bend,

        };

        _layers[_layerCount++] = gpu;
        _volumes[_volumeCount++] = volume;
        Motions.Track(vessel.Id, GasMotions.FanSource + stage, volume.OriginRadius.XYZ, volume.AxisLength.XYZ, bounds.X, bounds.Y, (float)length);

        Remember(vessel, stage, column, volume, gpu);

    }

    // Extinction a metre out that shows the way the sun lights it, lifted where the exposure would lose it.
    private double Ice(Vessel vessel, in Bundle column, double open) {

        if (Lighting is not { } light || open <= 0 || !Sunlit(vessel, light)) {

            return 0;

        }

        var ice = FanIce * Math.Pow(Math.Max(column.Thrust, 0) / 1e6, IceGrowth);
        var seen = Math.PI * ice / (SeenAt * column.Radius) * light.SunIlluminance.Y * IcePhase * light.Exposure;

        return ice * open * Math.Clamp(FanSeen / Math.Max(seen, 1e-9), 1, MostLift);

    }

    // How deep in the fan a place is, 0 to 1.
    private static double Inside(in PlumeFlow flow, double length, double3 offset, double3 axis) {

        var x = double3.Dot(offset, axis);

        if (x <= 0 || x >= length) {

            return 0;

        }

        var across = (offset - axis * x).Length() / RadiusAt(flow, x, 1, 0, true);

        return Smooth((float)((1.35 - across) / 0.5)) * Smooth((float)(x / (flow.Exit * 12)));

    }

    private void Remember(Vessel vessel, int stage, in Bundle column, in GpuPlumeVolume volume, in GpuEffectLayer layer) {

        var fan = _fans.Find(f => f.Vessel == vessel && f.Stage == stage);

        if (fan is null) {

            _fans.Add(fan = new Fan { Vessel = vessel, Stage = stage });

        }

        var home = doubleQuat.Conjugate(vessel.Rotation);

        fan.Exit = home * (column.Exit - vessel.Position);
        fan.Axis = home * column.Axis;
        fan.Right = home * column.Right;
        fan.Volume = volume;
        fan.Layer = layer;
        fan.Ended = 0;
        fan.Live = true;

    }

    // The last gas out of an engine that has stopped runs on after the rest.
    private void EmitEndedFans(double deltaTime) {

        for (var i = _fans.Count - 1; i >= 0; i--) {

            var fan = _fans[i];

            if (fan.Live) {

                fan.Live = false;

                continue;

            }

            fan.Ended += deltaTime;

            var gone = (float)(fan.Ended * GasSpeed);

            if (gone >= fan.Volume.AxisLength.W || !_simulation.Vessels.Contains(fan.Vessel) || !fan.Vessel.Stages[Math.Min(fan.Stage, fan.Vessel.Stages.Length - 1)]) {

                _fans.RemoveAt(i);

                continue;

            }

            if (_volumeCount >= MaxVolumes || _layerCount >= MaxLayers) {

                continue;

            }

            var turn = fan.Vessel.Rotation;
            var volume = fan.Volume;

            volume.OriginRadius = new float4(_origin.ToLocal(fan.Vessel.Position + turn * fan.Exit), volume.OriginRadius.W);
            volume.AxisLength = new float4(SpaceMath.ToFloat(turn * fan.Axis), volume.AxisLength.W);
            volume.RightSpread = new float4(SpaceMath.ToFloat(turn * fan.Right), 0.0f);
            volume.Shape = new float4(volume.Shape.X + gone, gone, 0.0f, 0.0f);
            volume.LayerRange = new int4(_layerCount, 1, (int)PlumeVolumeScope.Fan, FanStepCount);
            volume.HullRange = new int4(0, 0, 0, 1);
            volume.WakeNear = float4.Zero;
            volume.WakeFar = float4.Zero;
            volume.Rival = NoRival;

            _layers[_layerCount++] = fan.Layer;
            _volumes[_volumeCount++] = volume;
            Motions.Track(fan.Vessel.Id, GasMotions.FanSource + fan.Stage, volume.OriginRadius.XYZ, volume.AxisLength.XYZ, volume.Bounds.X, volume.Bounds.Y, volume.AxisLength.W);

        }

    }

    // Whether the sun clears the curve of the world from up there.
    private bool Sunlit(Vessel vessel, SceneLighting light) {

        var body = _bodies[vessel.Environment.Body];
        var offset = double3.NormalizeOrZero(-vessel.Environment.Gravity);
        var dip = Math.Acos(Math.Min(body.Radius / (body.Radius + Math.Max(vessel.Environment.Altitude, 0)), 1));

        return Math.Asin(Math.Clamp(double3.Dot(offset, SpaceMath.ToDouble(light.SunDirection)), -1, 1)) > -dip;

    }

}
