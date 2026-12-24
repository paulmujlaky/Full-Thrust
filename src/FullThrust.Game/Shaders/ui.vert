#version 450

layout(location = 0) in vec2 inPosition;
layout(location = 1) in vec2 inLocal;
layout(location = 2) in vec4 inShape;
layout(location = 3) in vec4 inColor;
layout(location = 4) in float inKind;

layout(push_constant) uniform Push {

    vec2 screen;

} pc;

layout(location = 0) out vec2 vLocal;
layout(location = 1) flat out vec4 vShape;
layout(location = 2) out vec4 vColor;
layout(location = 3) flat out float vKind;

void main() {

    vLocal = inLocal;
    vShape = inShape;
    vColor = inColor;
    vKind = inKind;

    gl_Position = vec4(inPosition / pc.screen * 2.0 - 1.0, 0.0, 1.0);

}
