#version 450

#include "common.glsl"

layout(set = 1, binding = 11) uniform sampler2D sceneDepth;

layout(location = 0) in vec2 vCorner;
layout(location = 1) flat in vec4 vLook;
layout(location = 2) flat in vec3 vLight;
layout(location = 3) flat in vec3 vHaze;

layout(location = 0) out vec4 outColor;

void main() {

    float squared = dot(vCorner, vCorner);

    if (squared >= 1.0) {

        discard;

    }

    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float gap = depth > 0.0 ? frame.projection[3][2] / depth - 1.0 / gl_FragCoord.w : 1e6;

    if (gap <= 0.0) {

        discard;

    }

    // Strands along its way that part into drops as it flies.
    vec4 noise = textureLod(cloudNoise, vec3(vCorner.x * 0.16 + vLook.x, vCorner.y * 0.34, vLook.x * 3.1 + vLook.y * 0.09), 0.0);
    float strands = noise.g * 0.5 + noise.b * 0.3 + noise.a * 0.2;
    float torn = mix(0.34, 0.47, clamp(vLook.y / 4.0, 0.0, 1.0)) + 0.26 * squared;
    float body = smoothstep(torn, torn + 0.14, strands) * (1.0 - squared * squared);
    float opacity = vLook.z * body * min(gap / vLook.w, 1.0);

    if (opacity < 0.004) {

        discard;

    }

    outColor = vec4(Expose(vLight * mix(0.72, 1.12, smoothstep(0.35, 0.65, strands)) + vHaze) * opacity, 1.0 - opacity);

}
