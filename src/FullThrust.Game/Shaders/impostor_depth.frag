#version 450

#include "common.glsl"
#include "scatter_common.glsl"
#include "scatter_push.glsl"
#include "impostor_common.glsl"

layout(location = 1) in vec2 vFrameUv0;
layout(location = 2) in vec2 vFrameUv1;
layout(location = 3) in vec2 vFrameUv2;
layout(location = 4) flat in ivec4 vFrames;
layout(location = 5) flat in vec3 vWeights;
layout(location = 8) flat in vec2 vFade;
layout(location = 10) in vec4 vClip;
layout(location = 11) in vec4 vPreviousClip;

layout(location = 0) out vec2 outVelocity;
layout(location = 1) out uint outGround;

#include "impostor_surface.glsl"

void main() {

    vec4 albedo;
    vec2 dx;
    vec2 dy;

    if (!ImpostorCoverage(albedo, dx, dy)) {

        discard;

    }

    outVelocity = ScreenVelocity(vClip, vPreviousClip);
    outGround = 0u;

}
