#version 450

#include "common.glsl"
#include "mesh_push.glsl"
#include "mesh_cloth.glsl"
#include "mesh_shard.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) out vec2 vUv;
layout(location = 10) out vec4 vClip;
layout(location = 11) out vec4 vPreviousClip;

void main() {

    vec3 position = (pc.view.w & CLOTH_MARKER) != 0 ? Cloth(inPosition, pc.view.yzw) : (pc.view.w & SHARD_MARKER) != 0 ? Crumpled(inPosition, inNormal, pc.view.yzw) : inPosition;

    gl_Position = frame.shadowViewProjection[pc.view.x] * (pc.model * vec4(position, 1.0));
    vUv = inUv;

    // The cutout fragment shader is shared with the camera prepass, which reads these.
    vClip = vec4(0.0, 0.0, 0.0, 1.0);
    vPreviousClip = vec4(0.0, 0.0, 0.0, 1.0);

}
