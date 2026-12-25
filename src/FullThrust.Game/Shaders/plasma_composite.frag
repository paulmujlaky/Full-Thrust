#version 450

#include "common.glsl"

layout(set = 1, binding = 1) uniform sampler2D sceneDepth;
layout(set = 1, binding = 2) uniform sampler2D halfPlasma;

layout(location = 0) out vec4 outColor;

// Spreads the half-size plasma over the scene, taking only from pixels whose march ended about as deep as this one's.
void main() {

    ivec2 pixel = ivec2(gl_FragCoord.xy);
    ivec2 nearest = (pixel + 1) / 2;
    ivec2 last = textureSize(halfPlasma, 0) - 1;
    vec2 offset = vec2(pixel) * 0.5 - vec2(nearest);
    float depth = texelFetch(sceneDepth, pixel, 0).r;
    vec2 weights[3] = vec2[3](0.5 * (0.5 - offset) * (0.5 - offset), 0.75 - offset * offset, 0.5 * (0.5 + offset) * (0.5 + offset));
    vec4 sum = vec4(0.0);
    float total = 0.0;

    for (int y = 0; y < 3; y++) {

        for (int x = 0; x < 3; x++) {

            ivec2 texel = clamp(nearest + ivec2(x, y) - 1, ivec2(0), last);
            float other = texelFetch(sceneDepth, texel * 2, 0).r;
            float apart = abs(other - depth) / max(max(other, depth), 1e-12);
            float weight = weights[x].x * weights[y].y * (apart < 0.05 ? 1.0 : 1e-3);

            sum += texelFetch(halfPlasma, texel, 0) * weight;
            total += weight;

        }

    }

    outColor = sum / max(total, 1e-6);

    if (max(outColor.r, max(outColor.g, outColor.b)) < 1e-4) {

        discard;

    }

}
