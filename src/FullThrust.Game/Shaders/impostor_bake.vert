#version 450

#define SCATTER_BAKE
#include "scatter_common.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 1) in uint inNormal;
layout(location = 3) in vec2 inUv;
layout(location = 4) in uint inMaterial;

layout(location = 0) out vec3 vPosition;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out uint vMaterial;
layout(location = 4) out float vOcclusion;

// Mirrors ImpostorBakePush in Scatter/ImpostorBaker.cs.
layout(push_constant) uniform Push {

    mat4 viewProjection;

    // xyz the frame's direction towards the viewer, w the bounding radius.
    vec4 axis;

    // xyz the bounding centre, w the model's height.
    vec4 center;

    // x the species kind.
    ivec4 kind;

} pc;

void main() {

    ScatterMaterial material = materials[inMaterial & 0xFFFFu];
    vec3 normal = OctDecode(unpackSnorm2x16(inNormal));

    if ((material.textures.w & 2) != 0) {

        vec3 crown = inPosition - vec3(0.0, pc.center.w * CrownCentre(uint(pc.kind.x)), 0.0);

        normal = normalize(mix(normal, normalize(crown), 0.6));

    }

    vPosition = inPosition;
    vNormal = normal;
    vUv = inUv;
    vMaterial = inMaterial & 0xFFFFu;
    vOcclusion = float((inMaterial >> 16u) & 0xFFu) / 255.0;

    gl_Position = pc.viewProjection * vec4(inPosition, 1.0);

}
