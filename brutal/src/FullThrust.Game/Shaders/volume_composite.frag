#version 450

#include "common.glsl"

layout(location = 0) in vec2 vUv;

layout(set = 1, binding = 0) uniform sampler2D volumeColor;
layout(set = 1, binding = 1) uniform sampler2D volumeDepth;
layout(set = 1, binding = 2) uniform sampler2D sceneDepth;

layout(location = 0) out vec4 outColor;

float ViewDistance(float depth) {

    return frame.projection[3][2] / max(depth, 1e-12);

}

// How well a reduced-resolution sample stands for a full-resolution pixel: 1 on the same surface, 0 across a silhouette.
float DepthMatch(ivec2 tap, float distance, float spread) {

    float difference = abs(ViewDistance(texelFetch(volumeDepth, tap, 0).r) - distance) / (distance * 0.02 + 0.05 + spread);

    return exp(-difference * difference);

}

// How far this surface's distance runs across a reduced-resolution texel; grazing water toward the horizon outruns the fixed share and would match nothing.
float DepthSpread(ivec2 pixel, float depth, float distance) {

    if (depth <= 0.0) {

        return 0.0;

    }

    ivec2 limit = textureSize(sceneDepth, 0) - 1;
    float spread = 0.0;

    for (int axis = 0; axis < 2; axis++) {

        int scale = max(int(VolumeScale() + 0.5), 1);
        ivec2 stride = axis == 0 ? ivec2(scale, 0) : ivec2(0, scale);
        float before = texelFetch(sceneDepth, clamp(pixel - stride, ivec2(0), limit), 0).r;
        float after = texelFetch(sceneDepth, clamp(pixel + stride, ivec2(0), limit), 0).r;
        float a = before > 0.0 ? abs(ViewDistance(before) - distance) : 1e30;
        float b = after > 0.0 ? abs(ViewDistance(after) - distance) : 1e30;
        float side = min(a, b);

        spread = max(spread, side < 1e29 ? side : 0.0);

    }

    return spread;

}

// Depth-aware upsample of the reduced-resolution volumes; blending gives scene * transmittance + light.
void main() {

    ivec2 size = textureSize(volumeColor, 0);
    // The resolved texels stand for the centres of their blocks.
    vec2 position = gl_FragCoord.xy / VolumeScale() - 0.5;
    ivec2 base = ivec2(floor(position));
    vec2 f = position - vec2(base);

    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float distance = ViewDistance(depth);
    float spread = DepthSpread(ivec2(gl_FragCoord.xy), depth, distance);

    vec4 sum = vec4(0.0);
    float weights = 0.0;
    float matched = 0.0;
    float unmatched = 1.0;
    vec4 low = vec4(1e30);
    vec4 high = vec4(-1e30);

    for (int y = 0; y < 2; y++) {

        for (int x = 0; x < 2; x++) {

            ivec2 tap = clamp(base + ivec2(x, y), ivec2(0), size - 1);
            float bilinear = (x == 0 ? 1.0 - f.x : f.x) * (y == 0 ? 1.0 - f.y : f.y);
            float match = DepthMatch(tap, distance, spread);
            vec4 colour = texelFetch(volumeColor, tap, 0);

            sum += colour * (bilinear * match);
            weights += bilinear * match;
            matched = max(matched, match);
            unmatched = min(unmatched, match);
            low = min(low, colour);
            high = max(high, colour);

        }

    }

    // Where all four samples saw this pixel's surface (open sky, most of all), Catmull-Rom over the sixteen round them keeps cloud edges as sharp as the reduced-resolution march drew them, where a bilinear blend softened them by a texel; held within the four, it cannot ring.
    if (unmatched > 0.9) {

        vec2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
        vec2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
        vec2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
        vec2 w3 = f * f * (-0.5 + 0.5 * f);
        vec4 cubic = vec4(0.0);

        for (int y = 0; y < 4; y++) {

            float wy = y == 0 ? w0.y : y == 1 ? w1.y : y == 2 ? w2.y : w3.y;

            for (int x = 0; x < 4; x++) {

                float wx = x == 0 ? w0.x : x == 1 ? w1.x : x == 2 ? w2.x : w3.x;

                cubic += texelFetch(volumeColor, clamp(base + ivec2(x - 1, y - 1), ivec2(0), size - 1), 0) * (wx * wy);

            }

        }

        outColor = clamp(cubic, low, high);

        return;

    }

    // The matching tap can carry no bilinear weight while the others match nothing, which would leave 0 / 0.
    if (matched > 0.5 && weights > 1e-4) {

        outColor = sum / weights;

        return;

    }

    // None of the four samples saw this pixel's surface: a thin edge between them. The best match among the sixteen around takes over, so a silhouette keeps its own side's volume instead of a blocky blend of both.
    vec4 best = vec4(0.0);
    float bestMatch = -1.0;

    for (int y = -1; y <= 2; y++) {

        for (int x = -1; x <= 2; x++) {

            ivec2 tap = clamp(base + ivec2(x, y), ivec2(0), size - 1);
            vec2 offset = vec2(x, y) - f;
            float match = DepthMatch(tap, distance, spread) - 0.02 * dot(offset, offset);

            if (match > bestMatch) {

                bestMatch = match;
                best = texelFetch(volumeColor, tap, 0);

            }

        }

    }

    // Where even those miss, the plain blend is the least wrong.
    float found = smoothstep(0.05, 0.5, bestMatch);
    vec4 blended = weights > 1e-4 ? sum / weights : best;

    outColor = mix(blended, best, max(found, weights > 1e-4 ? 0.0 : 1.0));

}
