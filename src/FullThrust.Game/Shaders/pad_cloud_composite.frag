#version 450

layout(set = 1, binding = 14) uniform sampler2D beyond;
layout(set = 1, binding = 15) uniform sampler2D before;

layout(push_constant) uniform Push {

    // x 1 for the smoke before the exhaust.
    vec4 params;

} pc;

layout(location = 0) in vec2 vUv;

layout(location = 0) out vec4 outColor;

void main() {

    ivec2 pixel = ivec2(gl_FragCoord.xy);

    outColor = pc.params.x > 0.5 ? texelFetch(before, pixel, 0) : texelFetch(beyond, pixel, 0);

    if (outColor.a > 0.998) {

        discard;

    }

}
