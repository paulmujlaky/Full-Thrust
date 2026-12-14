using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace FullThrust.Game.Rendering.Lighting;

// Mirrors the Lighting block in Shaders/lighting.glsl (std140, so everything is a vec4).
[StructLayout(LayoutKind.Sequential)]
public struct LightingUniforms {

    // xyz toward the brightest moon or planet in the sky, w the cosine of its angular radius.
    public float4 MoonDirection;

    // rgb its light above the atmosphere in lux, for its phase; w 1 when it is the key light, which the shadow maps follow, instead of the sun.
    public float4 MoonIlluminance;

    // Starlight, airglow and skyglow in lux, the same the whole night side over: rgb on a surface facing up, then on one facing down.
    public float4 NightSkyUp;
    public float4 NightSkyDown;

    // x the exposure last frame's images were captured with, y its reciprocal, z 1 when they hold a frame.
    public float4 History;

    // x 1 traces screen-space reflections, y their most steps, z thickness as a share of distance, w roughness past which they are skipped.
    public float4 Reflection;

    // x 1 when the local probe holds a capture, y its finest size, z its mip count, w distance it stores for open sky.
    public float4 Probe;

    // x 1 when the irradiance harmonics are valid, y their strength, z and w the distances over which they give way to the sky model.
    public float4 Irradiance;

    // x 1 for contact-hardening shadows, y tangent of the key light's angular radius, z contact shadow reach in metres at 1 m, w its steps (0 off).
    public float4 ShadowFilter;

    // x 1 when the green channel of the occlusion image holds this frame's key light visibility.
    public float4 ShadowMask;

    // Per point light: x 1 when its shadow is a single map along its beam.
    public LightVectors LightShadowModes;

}

// Passes that publish settings or results through the lighting uniforms; called even when disabled.
public interface ILightingUniformsWriter {

    void Fill(ref LightingUniforms uniforms, bool enabled);

}
