#version 450

#include "common.glsl"

layout(location = 0) in vec4 inStart;
layout(location = 1) in vec4 inEnd;
layout(location = 2) in vec4 inShape;

layout(location = 0) out float vAcross;
layout(location = 1) out float vLight;
layout(location = 2) out float vCore;
layout(location = 3) out vec3 vPosition;

// Widths of the channel its glow reaches out to on the ribbon.
const float Glow = 14.0;

// Every segment is an instance: a ribbon of four corners that faces the eye. inStart.w is its half width and inEnd.w its brightness.
void main() {

    vec2 corner = vec2(gl_VertexIndex & 1, gl_VertexIndex >> 1);
    vec3 along = normalize(inEnd.xyz - inStart.xyz);
    vec3 p = mix(inStart.xyz, inEnd.xyz, corner.y);
    vec3 toEye = frame.cameraPosition.xyz - p;
    float distance = length(toEye);
    vec3 side = normalize(cross(along, toEye / distance) + 1e-6);

    // At least a pixel wide, and dimmer by as much as that widens it.
    float pixel = distance * 2.0 * frame.viewport.w / abs(frame.projection[1][1]);
    float core = max(inStart.w, 0.6 * pixel);
    float reach = core * Glow;

    p += side * ((corner.x * 2.0 - 1.0) * reach) + along * ((corner.y * 2.0 - 1.0) * core * 0.5);

    gl_Position = frame.viewProjection * vec4(p, 1.0);

    vAcross = (corner.x * 2.0 - 1.0) * Glow;
    vLight = inEnd.w * max(inStart.w / core, 0.15);
    vCore = inShape.x;
    vPosition = p;

}
