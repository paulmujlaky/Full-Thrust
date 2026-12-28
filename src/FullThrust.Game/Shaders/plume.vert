#version 450

#include "common.glsl"
#include "plume_common.glsl"

layout(location = 0) in vec3 inPosition;

layout(std430, set = 1, binding = 1) readonly buffer PlumeVolumes {

    ivec4 count;
    PlumeCurrent currents[PlumeMaxCurrents];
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
    vec3 axis = v.axisLength.xyz;
    vec3 right = v.rightSpread.xyz;
    vec3 up = normalize(cross(axis, right));

    // A disc over the struck surface, a drum around a contact, or a cone around the jet from inside its bells to the end of its tail.
    vec2 heights = PlumeHeights(v);
    float margin = 0.05 * (heights.y - heights.x);
    float h = mix(heights.x - margin, heights.y + margin, inPosition.z);
    float radius = (v.bounds.x + v.bounds.y * max(h, 0.0)) * 1.02;

    vec3 world = origin + axis * h + PlumeLean(v, h) + (right * inPosition.x + up * inPosition.y) * radius;

    gl_Position = frame.viewProjection * vec4(world, 1.0);

}
