#version 450

#include "common.glsl"
#include "pad_cloud_common.glsl"

layout(set = 1, binding = 11) uniform sampler2D sceneDepth;
layout(set = 1, binding = 14) uniform sampler2D beyond;
layout(set = 1, binding = 15) uniform sampler2D before;

layout(push_constant) uniform Push {

    // x 1 for the smoke before the exhaust.
    vec4 params;

} pc;

layout(location = 0) in vec2 vUv;

layout(location = 0) out vec4 outColor;

// Metres into the scene, no farther than all of the smoke: what stands behind it cuts none of it.
float Reach(ivec2 pixel, float limit) {

    float depth = texelFetch(sceneDepth, min(pixel, ivec2(frame.viewport.xy) - 1), 0).r;

    return depth > 0.0 ? min(frame.projection[3][2] / depth, limit) : limit;

}

void main() {

    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec2 at = vec2(pixel) * 0.5;
    ivec2 nearest = ivec2(round(at));
    ivec2 last = textureSize(before, 0) - 1;
    float limit = length(pad.center.xyz - frame.cameraPosition.xyz) + 0.5 * length(PadSize);
    float own = Reach(pixel, limit);

    vec4 sum = vec4(0.0);
    float total = 0.0;

    for (int y = -1; y <= 1; y++) {

        for (int x = -1; x <= 1; x++) {

            ivec2 texel = clamp(nearest + ivec2(x, y), ivec2(0), last);
            vec2 away = vec2(nearest + ivec2(x, y)) - at;
            float other = Reach(texel * 2, limit);
            float weight = exp(-1.6 * dot(away, away)) * (abs(other - own) < 0.06 * own ? 1.0 : 1e-3);

            sum += (pc.params.x > 0.5 ? texelFetch(before, texel, 0) : texelFetch(beyond, texel, 0)) * weight;
            total += weight;

        }

    }

    outColor = sum / total;

    if (outColor.a > 0.998) {

        discard;

    }

}
