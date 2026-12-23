#version 450

#include "common.glsl"
#include "terrain_push.glsl"

layout(location = 10) in vec4 vClip;
layout(location = 11) in vec4 vPreviousClip;

layout(location = 0) out vec2 outVelocity;
layout(location = 1) out uint outGround;

void main() {

    outVelocity = ScreenVelocity(vClip, vPreviousClip);

    // Zero is left for all that is not terrain. Mirrored by terrain_surface.glsl.
    outGround = (uint(pc.body.y) << 12 | uint(gl_PrimitiveID)) + 1u;

}
