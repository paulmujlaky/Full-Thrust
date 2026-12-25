#version 450

#include "common.glsl"
#include "steam_common.glsl"

layout(std430, set = 1, binding = 0) readonly buffer Steam {

    SteamHeader header;

} steam;

layout(set = 1, binding = 4) uniform sampler2D sceneDepth;
layout(set = 1, binding = 10) uniform sampler2D beyond;
layout(set = 1, binding = 11) uniform sampler2D before;

layout(push_constant) uniform Push {

    // x 1 for the steam before the exhaust.
    vec4 params;

} pc;

layout(location = 0) in vec2 vUv;

layout(location = 0) out vec4 outColor;

// Spreads the half-size steam over the scene, taking only from pixels whose march ended about as deep as this one's.
void main() {

    ivec2 pixel = ivec2(gl_FragCoord.xy);
    ivec2 place = ivec2(steam.header.state.zw);
    vec2 at = (vec2(pixel) - vec2(place)) * 0.5;
    ivec2 nearest = ivec2(floor(at + 0.5));
    vec2 offset = at - vec2(nearest);
    ivec2 last = textureSize(before, 0) - 1;
    float depth = texelFetch(sceneDepth, pixel, 0).r;

    // What stands behind all of the steam cuts none of it, however uneven it is.
    vec3 forward = -transpose(mat3(frame.view))[2];
    vec3 through = abs(QuaternionRotate(vec4(-steam.header.turn.xyz, steam.header.turn.w), forward));
    float behind = frame.projection[3][2] / max(dot(steam.header.center.xyz - frame.cameraPosition.xyz, forward) + dot(through, SteamSize) * 0.5, 1.0);

    // Quadratic spline weights: they blur every pixel alike, so the march's dither leaves no grid.
    vec2 weights[3] = vec2[3](0.5 * (0.5 - offset) * (0.5 - offset), 0.75 - offset * offset, 0.5 * (0.5 + offset) * (0.5 + offset));
    vec4 sum = vec4(0.0);
    float total = 0.0;

    for (int y = 0; y < 3; y++) {

        for (int x = 0; x < 3; x++) {

            ivec2 texel = clamp(nearest + ivec2(x, y) - 1, ivec2(0), last);
            float other = texelFetch(sceneDepth, min(texel * 2 + place, ivec2(frame.viewport.xy) - 1), 0).r;
            float apart = max(other, depth) < behind ? 0.0 : abs(other - depth) / max(max(other, depth), 1e-12);
            float weight = weights[x].x * weights[y].y * (apart < 0.05 ? 1.0 : 1e-3);

            sum += (pc.params.x > 0.5 ? texelFetch(before, texel, 0) : texelFetch(beyond, texel, 0)) * weight;
            total += weight;

        }

    }

    outColor = sum / max(total, 1e-6);

    if (outColor.a > 0.998) {

        discard;

    }

}
