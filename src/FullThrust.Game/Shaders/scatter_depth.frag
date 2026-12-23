#version 450

#extension GL_EXT_nonuniform_qualifier : require

#include "common.glsl"
#include "scatter_common.glsl"
#include "scatter_push.glsl"

layout(location = 3) in vec2 vUv;
layout(location = 4) flat in uint vMaterial;
layout(location = 6) flat in vec4 vTint;
layout(location = 7) flat in vec4 vShading;
layout(location = 8) flat in vec2 vFade;
layout(location = 10) in vec4 vClip;
layout(location = 11) in vec4 vPreviousClip;

// Ignored by the shadow pass, which has no colour attachment.
layout(location = 0) out vec2 outVelocity;
layout(location = 1) out uint outGround;

#include "scatter_surface.glsl"

void main() {

    vec4 base;

    if (!ScatterCoverage(materials[vMaterial], base)) {

        discard;

    }

    outVelocity = ScreenVelocity(vClip, vPreviousClip);
    outGround = 0u;

}
