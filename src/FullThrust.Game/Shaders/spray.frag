#version 450

#include "common.glsl"
#include "swash.glsl"

layout(location = 0) in vec2 vCorner;
layout(location = 1) in vec4 vLight;
layout(location = 2) in float vRange;
layout(location = 3) flat in float vSeed;
layout(location = 4) flat in float vSize;

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(location = 0) out vec4 outColor;

void main() {

    float radius = dot(vCorner, vCorner);

    if (radius > 1.0) {

        discard;

    }

    vec2 p = vCorner + vSeed;
    float ragged = 0.55 * ShoreNoise2(p * 2.3) + 0.3 * ShoreNoise2(p * 6.1 + 3.7) + 0.15 * ShoreNoise2(p * 15.0 + 8.1);
    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float behind = depth > 0.0 ? frame.projection[3][2] / depth - vRange : 1e6;

    float cover = vLight.a * smoothstep(0.25, 0.75, ragged * (1.45 - radius) + 0.1 * (1.0 - radius)) * smoothstep(-0.2 * vSize, 0.8 * vSize, behind);

    outColor = vec4(Expose(vLight.rgb) * cover, 1.0 - cover);

}
