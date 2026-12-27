#version 450

layout(location = 0) in vec2 vCorner;
layout(location = 1) in flat vec3 vLight;

layout(location = 0) out vec4 outColor;

void main() {

    outColor = vec4(min(vLight * exp(-0.5 * dot(vCorner, vCorner)), vec3(64000.0)), 1.0);

}
