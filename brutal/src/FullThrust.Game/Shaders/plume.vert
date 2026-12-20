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
    float spread = v.rightSpread.w;
    vec3 up = normalize(cross(axis, right));

    int scope = v.layerRange.z;
    float z = inPosition.z;
    float h;
    float radius;

    if (scope == PlumeScopeWallJet) {

        // Tight flat disc sitting over the struck pad / terrain / water surface.
        h = mix(-0.18 * len, 1.35 * len, z);
        radius = r0 * 1.12;

    } else {

        // Strictly enclose the smooth finite-angle expansion bell without wasting excess empty space at the base.
        float thinning = v.flow.y;
        float pad = max(v.surface.w, 1.15);
        float startBack = scope == PlumeScopeEngine ? -r0 * 1.15 : -min(r0 * 0.10, 0.20);
        float maxCanopyWidth = spread * len;
        float bulgeMargin = scope == PlumeScopeCluster ? maxCanopyWidth * (0.06 + 0.34 * thinning) : 0.0;
        float boundR0 = r0 * pad + bulgeMargin;
        float boundSpread = scope == PlumeScopeCluster ? spread * mix(0.88, 0.96, thinning) * pad : spread * pad;

        h = mix(startBack, len * 1.05, z);
        radius = boundR0 + boundSpread * max(h, 0.0);

    }

    vec3 world = origin + axis * h + (right * inPosition.x + up * inPosition.y) * radius;

    gl_Position = frame.viewProjection * vec4(world, 1.0);

}
