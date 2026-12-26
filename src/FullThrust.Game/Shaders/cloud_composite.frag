#version 450

#include "common.glsl"

layout(location = 0) in vec2 vUv;

layout(set = 1, binding = 0) uniform sampler2D clouds;
layout(set = 1, binding = 1) uniform sampler2D sceneDepth;

layout(location = 0) out vec4 outColor;

// Lays the clouds over the scene, blending as scene * transmittance + light.
void main() {

    ivec2 size = textureSize(clouds, 0);

    // The rays were cast without this frame's jitter, the scene with it.
    vec2 pixel = gl_FragCoord.xy - frame.jitter.xy * 0.5 * frame.viewport.xy;
    vec2 position = pixel / VolumeScale();
    vec2 centre = floor(position - 0.5) + 0.5;
    vec2 f = position - centre;

    // Clear sky takes nothing from the scene and adds nothing to it.
    if (all(greaterThan(textureGather(clouds, (centre + 0.5) / vec2(size), 3), vec4(0.9999)))) {

        discard;

    }

    vec2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    vec2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    vec2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    vec2 w3 = f * f * (-0.5 + 0.5 * f);

    vec4 cloud = vec4(0.0);
    vec4 low = vec4(1e30);
    vec4 high = vec4(0.0);

    for (int y = -1; y <= 2; y++) {

        float wy = y < 0 ? w0.y : y == 0 ? w1.y : y == 1 ? w2.y : w3.y;

        for (int x = -1; x <= 2; x++) {

            float wx = x < 0 ? w0.x : x == 0 ? w1.x : x == 1 ? w2.x : w3.x;
            vec4 tap = texelFetch(clouds, clamp(ivec2(centre) + ivec2(x, y), ivec2(0), size - 1), 0);

            cloud += tap * (wx * wy);

            if (x >= 0 && x <= 1 && y >= 0 && y <= 1) {

                low = min(low, tap);
                high = max(high, tap);

            }

        }

    }

    cloud = clamp(cloud, low, high);

    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;

    if (depth > 0.0 && cloud.a < 0.999) {

        vec3 direction = ViewDirection(gl_FragCoord.xy * frame.viewport.zw * 2.0 - 1.0);
        float scene = frame.projection[3][2] / depth / max(-(frame.view * vec4(direction, 0.0)).z, 1e-4);
        vec3 seen = CloudSeen(ivec2(position));

        // What stands within the cloud is veiled only by the share in front of it, taken as even from the cloud's front through its middle.
        float thickness = -log(max(cloud.a, 0.005));
        float reached = clamp((CloudReach(scene) - seen.b) / max(2.0 * (seen.r - seen.b), 30.0), 0.0, 1.0);

        if (reached < 1.0) {

            float veil = 1.0 - exp(-thickness * reached);

            cloud.rgb *= veil / max(1.0 - cloud.a, 1e-3);
            cloud.a = 1.0 - veil;

        }

    }

    outColor = cloud;

}
