#version 450

layout(set = 1, binding = 20) uniform sampler2D seen;

layout(location = 0) in vec2 vUv;

layout(location = 0) out vec4 outColor;

void main() {

    outColor = texelFetch(seen, ivec2(gl_FragCoord.xy), 0);

    if (outColor.a > 0.998 && max(outColor.r, max(outColor.g, outColor.b)) < 1e-4) {

        discard;

    }

}
