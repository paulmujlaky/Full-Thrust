#version 450

#include "common.glsl"
#include "plume_common.glsl"

layout(location = 0) in vec3 inPosition;

layout(std430, set = 1, binding = 1) readonly buffer PlumeVolumes {

    ivec4 count;
    PlumeVolume items[];

} plumeVolumes;

layout(push_constant) uniform Push {

    vec4 params;
    vec4 tuning;

} pc;

layout(location = 0) flat out uint vVolumeIndex;

// Transforms a unit capped frustum (xy on unit circle, z in [0, 1]) to tightly wrap each active plume or wall-jet volume.
void main() {

    uint index = uint(pc.params.x) + uint(gl_InstanceIndex);

    vVolumeIndex = index;

    PlumeVolume v = plumeVolumes.items[index];

    vec3 origin = v.originRadius.xyz;
    float r0 = v.originRadius.w;
    vec3 axis = v.axisLength.xyz;
    float len = v.axisLength.w;
    vec3 right = v.rightSpread.xyz;
    vec3 up = normalize(cross(axis, right));

    // A flat disc over the struck surface, or a cone around the jet from inside its bells to the end of its tail.
    float z = inPosition.z;
    float h = v.layerRange.z == PlumeScopeWallJet ? mix(-0.18 * len, 1.35 * len, z) : mix(PlumeStart(v) - r0 * 0.05, len * 1.05, z);
    float radius = (v.bounds.x + v.bounds.y * max(h, 0.0)) * 1.02;

    vec3 world = origin + axis * h + (right * inPosition.x + up * inPosition.y) * radius;

    gl_Position = frame.viewProjection * vec4(world, 1.0);

}
