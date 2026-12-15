#version 450

#include "common.glsl"

layout(location = 0) in vec4 inPositionSide;
layout(location = 1) in vec4 inTangentWidth;
layout(location = 2) in vec4 inColor;
layout(location = 3) in vec4 inDetail;

layout(push_constant) uniform Push {

    vec4 params;

} pc;

layout(location = 0) out float vAcross;
layout(location = 1) out vec4 vColor;
layout(location = 2) out vec3 vWorldPos;
layout(location = 3) out vec4 vDetail;

void main() {

    vec3 pos = inPositionSide.xyz;
    float side = inPositionSide.w;
    vec3 tangent = normalize(inTangentWidth.xyz);
    float baseWidth = inTangentWidth.w;

    vec3 toCamera = frame.cameraPosition.xyz - pos;
    float dist = max(length(toCamera), 1.0);
    vec3 viewDir = toCamera / dist;
    vec3 right = cross(tangent, viewDir);
    float rightLen = length(right);

    right = rightLen > 1e-4 ? right / rightLen : normalize(cross(tangent, abs(tangent.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));

    // Tight ribbon around a razor-thin core: keeps distant filaments sharp and prevents close-up bolts from turning into wide tubes.
    float branchTight = mix(1.0, 0.52, inDetail.z);
    float minWidth = dist * pc.params.x * (2.4 * branchTight);
    float ribbonHalf = max(baseWidth * 3.4, minWidth);

    // Slight endpoint cap extension closes elbow joints cleanly at sharp fractal bends.
    vec3 world = pos + right * (side * ribbonHalf) + tangent * (inDetail.w * ribbonHalf * 0.22);

    gl_Position = frame.viewProjection * vec4(world, 1.0);

    vAcross = side;
    vColor = inColor;
    vWorldPos = world;
    vDetail = inDetail;

}
