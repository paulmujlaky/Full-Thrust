#version 450

#include "common.glsl"
#include "terrain_push.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 6) in vec3 inMorphPosition;

layout(location = 10) out vec4 vClip;
layout(location = 11) out vec4 vPreviousClip;

// Lays down depth and which triangle each pixel shows; terrain_surface.glsl fetches the rest from there.
void main() {

    vec4 world = pc.model * vec4(inPosition + inMorphPosition * TerrainMorph(inPosition), 1.0);

    gl_Position = frame.viewProjection * world;

    vClip = frame.unjitteredViewProjection * world;
    vPreviousClip = frame.previousViewProjection * vec4(PreviousTerrainPosition(TerrainSlot(), world.xyz), 1.0);

}
