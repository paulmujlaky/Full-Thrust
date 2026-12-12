#version 450

#include "common.glsl"
#include "terrain_push.glsl"
#include "ocean.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 5) in float inHeight;
layout(location = 6) in vec3 inMorphPosition;
layout(location = 8) in float inMorphHeight;

void main() {

    float morph = TerrainMorph(inPosition);

    // Heaved as the scene's water is, so the swell never shadows itself against a flat sea.
    vec3 position = HeaveSea(inPosition + inMorphPosition * morph, -(inHeight + inMorphHeight * morph));

    gl_Position = frame.shadowViewProjection[int(pc.center.w)] * (pc.model * vec4(position, 1.0));

}
