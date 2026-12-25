using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace FullThrust.Game.Flight.Exhaust;

public enum PlumeVolumeScope {

    Engine = 0,
    Cluster = 1,
    WallJet = 2,
    Contact = 3,
    Jet = 4,
    Haze = 5,

}

// Mirrors PlumeVolume in Shaders/plume_common.glsl (std430, 224 bytes).
[StructLayout(LayoutKind.Sequential)]
public struct GpuPlumeVolume {

    // xyz render-local nozzle or cluster exit centre, w exit radius in metres.
    public float4 OriginRadius;

    // xyz unit exhaust axis (direction gas travels), w bounding frustum length in metres.
    public float4 AxisLength;

    // xyz orthogonal right vector locked to the nozzle/vessel frame, w radial slope of the widest layer (dr/dx).
    public float4 RightSpread;

    // x merge start distance (m), y merge end distance (m), z Prandtl-Meyer shock cell spacing (m), w shock mismatch strength (0..1).
    // WallJet: x strike radius, y reach, z rim of the struck stage end (0 on the ground).
    // Contact: x width of the plumes where they meet, y natural log of the pressure there, z half the thickness of the sheets in widths.
    // Jet: x distance along the axis of the gas's tail, y of where it has faded out.
    // Haze: x how wide the gas spreads before the air holds it (m).
    public float4 Shape;

    // x effective throttle/level (0..1), y atmospheric thinning (0 sea level .. 1 vacuum), z unique noise seed, w unused.
    public float4 Flow;

    // xyz surface strike normal in render-local space, w distance along axis to strike plane (0 if no ground strike).
    public float4 Strike;

    // Engine: xyz throat glow colour. Cluster: xy and zw where across the axis two dead engines leave gaps. WallJet: x reach, y thickness, z strength. Contact: w radiance per metre. Jet and Haze: rgb albedo, w extinction per metre at the port.
    public float4 Surface;

    // x first layer index, y layer count, z scope (PlumeVolumeScope), w march step count.
    public int4 LayerRange;

    // x first hull index in hullIndices, y hull count, z engines feeding the column (0 if none), w 1 if any layer scatters/absorbs light.
    public int4 HullRange;

    // Cone that holds every layer out to where it has faded: x radius at the exit, y slope (dr/dx); z 1 to be drawn at half size, w how far the jets have joined into one (0..1).
    public float4 Bounds;

    // Axis of the body standing in the exhaust, nearest end first: xyz render-local ends; w its radius (0 if none), then how far behind the exit the gas seems to spread from.
    public float4 WakeNear;
    public float4 WakeFar;

    // Exhausts that clash, by index into the currents: x this one's, y the other's (-1 if none), z depth from this one's apex at which it has been turned aside.
    public float4 Rival;

    // Cluster: xy the way across the axis its footprint is longest, as long as one less its shortest over its longest width; zw how empty the two gaps in Surface are, 0 to 1.
    public float4 Footprint;

}

// Mirrors PlumeCurrent in Shaders/plume_common.glsl (std430, 48 bytes).
[StructLayout(LayoutKind.Sequential)]
public struct GpuPlumeCurrent {

    // xyz render-local exit, w its radius in metres.
    public float4 ExitRadius;

    // xyz unit direction of the exhaust, w how much it widens per metre.
    public float4 AxisSpread;

    // x natural log of the thrust over pi.
    public float4 Force;

}

// Mirrors PlumeLayer in Shaders/plume_common.glsl (std430, 112 bytes).
// Curves are evaluated on the CPU per frame so the fragment raymarch stays fast and branch-light.
[StructLayout(LayoutKind.Sequential)]
public struct GpuEffectLayer {

    // rgb inner hot core colour (linear), w effective HDR radiance intensity.
    public float4 InnerColorIntensity;

    // rgb outer sheath colour (linear), w effective extinction per metre.
    public float4 OuterColorExtinction;

    // rgb cooler tail colour (linear), w axial falloff exponent.
    public float4 TailColorFalloff;

    // rgb soot/particle scattering albedo, w shell hollowness (0 filled core .. 1 outer shell).
    public float4 AlbedoHollow;

    // x length (m), y exit radius (m), z radial spread slope (dr/dx), w radial power.
    public float4 Geometry;

    // x shock diamond sharpness, y max visible diamond count, z turbulence noise amplitude, w noise frequency.
    public float4 Detail;

    // x flow scroll speed (m/s scaled), y turbulence start fraction (0..1), z layer kind (ExhaustLayerKind), w reserved.
    public float4 Motion;

}

// Mirrors PlumeHull in Shaders/plume_common.glsl (std430, 64 bytes):
// either a tapered revolution frustum slice (kind 0) or an oriented bounding box for flaps/fins/parts (kind 1).
[StructLayout(LayoutKind.Sequential)]
public struct GpuHullSdf {

    // Cone: xyz render-local aft centre, w aft radius. Box: xyz render-local centre, w half-extent X.
    public float4 Aft;

    // Cone: xyz render-local fore centre, w fore radius. Box: xyz unit local X axis, w half-extent Y.
    public float4 Fore;

    // Cone: x dome/tip roundness (m). Box: xyz unit local Y axis, w half-extent Z.
    public float4 Extra;

    // x impingement glow multiplier, y deflection wrap thickness (m), z primitive kind (0 Cone, 1 Box), w box corner radius (m).
    public float4 Meta;

}

// Push constants for plume.vert / plume.frag (std430, 32 bytes).
[StructLayout(LayoutKind.Sequential)]
public struct PlumePush {

    // x base volume index for this draw, y time in seconds, z global radiance scale, w debug flags.
    public float4 Params;

    // x merge softness, y diamond boost, z turbulence boost, w reserved.
    public float4 Tuning;

}
