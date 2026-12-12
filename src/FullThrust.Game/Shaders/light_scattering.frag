#version 450

// Adds the half-resolution lamp scattering over the scene.

layout(location = 0) in vec2 vUv;

layout(set = 0, binding = 0) uniform sampler2D scattering;

layout(location = 0) out vec4 outColor;

void main() {

    outColor = vec4(texture(scattering, vUv).rgb, 0.0);

}
