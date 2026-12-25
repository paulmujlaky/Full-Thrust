using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Exhaust;

// Exhaust let go high up spreads until the thin air holds it, and hangs there as a wide haze of ice. Sunlight picks it out, but only a dark sky lets it be seen.
public sealed partial class ExhaustSystem {

    // Pascals of air below which it opens up, and at which it has.
    private const double HazeOnset = 1200;
    private const double HazeFull = 250;

    private const double WidestHaze = 1200;
    private const double LongestHaze = 6000;

    // Square metres of ice in each metre of the plume, per newton of thrust.
    private const double HazeIce = 9e-7;

    // Exposed levels at which it starts to show, and shows in full.
    private const double HazeSeen = 0.02;
    private const double HazeClear = 0.06;

    // Share of the light on it that comes off towards the eye, by and large.
    private const double HazePhase = 0.06;

    // Where the sun and the exposure are read from; without it there is no haze.
    public SceneLighting? Lighting { get; set; }

    public int HazeStepCount { get; set; } = 20;

    private void EmitHazes(double universalTime, double3 cameraPosition) {

        if (Lighting is not { } light || Debug.OverrideAtmosphere) {

            return;

        }

        foreach (var vessel in _simulation.Vessels) {

            var environment = vessel.Environment;
            var open = Math.Clamp(Math.Log(HazeOnset / Math.Max(environment.Air.Pressure, 1e-3)) / Math.Log(HazeOnset / HazeFull), 0, 1);

            if (vessel.Thrust <= 0 || open <= 0 || !Sunlit(vessel, light, universalTime)) {

                continue;

            }

            for (var s = 0; s < vessel.Stages.Length && _volumeCount < MaxVolumes; s++) {

                if (ExhaustColumn.TryFrom(vessel, s, out var column)) {

                    EmitHaze(vessel, s, column, open, light, cameraPosition);

                }

            }

        }

    }

    private void EmitHaze(Vessel vessel, int stage, in ExhaustColumn column, double open, SceneLighting light, double3 cameraPosition) {

        var environment = vessel.Environment;
        var width = Math.Min(Math.Sqrt(column.Thrust / (Math.PI * (environment.Air.Pressure + 0.3 * environment.DynamicPressure + 1))), WidestHaze);
        var ice = HazeIce * column.Thrust;

        // Seen from the side, how much of the sun's light it sends on against what the exposure shows.
        var level = ice / (2 * width) * light.SunIlluminance.Y * HazePhase * light.Exposure;
        // From within it is only a veil over everything, and a dear one.
        var apart = Math.Clamp(((column.Exit - cameraPosition).Length() / width - 0.7) / 0.9, 0, 1);
        var shown = Math.Clamp((level - HazeSeen) / (HazeClear - HazeSeen), 0, 1) * open * apart;

        if (shown <= 0) {

            return;

        }

        var length = (float)Math.Min(width * 7, LongestHaze);
        var radius = (float)column.Radius;
        var spread = (float)width;
        var origin = _origin.ToLocal(column.Exit);
        var axis = SpaceMath.ToFloat(column.Axis);

        // A cone that touches the bell-shaped haze from outside.
        var bounds = new float2(1.4f * (radius + 0.24f * spread), 0.51f);

        Motions.Track(vessel.Id, GasMotions.HazeSource + stage, origin, axis, bounds.X, bounds.Y, length);

        _volumes[_volumeCount++] = new GpuPlumeVolume {

            OriginRadius = new float4(origin, radius),
            AxisLength = new float4(axis, length),
            RightSpread = new float4(SpaceMath.ToFloat(double3.Normalize(double3.Cross(column.Axis, vessel.Rotation * double3.UnitZ))), 0.0f),
            Shape = new float4(spread, 0.0f, 0.0f, 0.0f),
            Flow = new float4((float)shown, 1.0f, vessel.Id * 0.31f + stage * 0.17f, 0.0f),
            Surface = new float4(0.80f, 0.90f, 1.0f, (float)(ice / (Math.PI * 0.5))),
            LayerRange = new int4(0, 0, (int)PlumeVolumeScope.Haze, HazeStepCount),
            HullRange = new int4(0, 0, 0, 1),
            Bounds = new float4(bounds.X, bounds.Y, 1.0f, 0.0f),
            Rival = NoRival,

        };

    }

    // Whether the sun clears the curve of the world from up there.
    private bool Sunlit(Vessel vessel, SceneLighting light, double universalTime) {

        var body = _bodies[vessel.Environment.Body];
        var offset = vessel.CenterOfMass - _bodies.StateAt(body.Index, universalTime).Position;
        var distance = offset.Length();
        var dip = Math.Acos(Math.Min(body.Radius / distance, 1));

        return Math.Asin(Math.Clamp(double3.Dot(offset / distance, SpaceMath.ToDouble(light.SunDirection)), -1, 1)) > -dip;

    }

}
