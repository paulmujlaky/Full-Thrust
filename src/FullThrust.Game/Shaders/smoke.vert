#version 450

#include "common.glsl"
#include "smoke_common.glsl"

// Light at both ends of a stretch, so that it runs on unbroken from one to the next: of the sun, of the sky, of flames, and what the air between lets through and adds.
layout(location = 0) flat out int vNode;
layout(location = 1) flat out vec3 vSun[2];
layout(location = 3) flat out vec3 vSky[2];
layout(location = 5) flat out vec3 vGround[2];
layout(location = 7) flat out vec3 vGlow[2];
layout(location = 9) flat out vec3 vClear[2];
layout(location = 11) flat out vec3 vHaze[2];
layout(location = 13) flat out int vHalf;

const int Corners[36] = int[36](0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5);

void main() {

    int index = order.items[gl_InstanceIndex] & 0xffff;

    SmokeNode one = nodes.items[index];
    SmokeNode two = nodes.items[index + 1];

    vec3 from = one.positionRadius.xyz;
    vec3 way = two.positionRadius.xyz - from;
    float len = length(way);
    vec3 axis = way / len;

    float wide = SmokeReach * max(one.positionRadius.w + length(one.apartExtinction.xyz), two.positionRadius.w + length(two.apartExtinction.xyz));

    // Where the way bends, a stretch runs on to the plane it shares with its neighbour.
    vec2 bend = clamp(vec2(dot(one.jointIce.xyz, axis), dot(two.jointIce.xyz, axis)), 0.35, 1.0);
    vec2 past = wide * sqrt(1.0 - bend * bend) / bend;

    vec3 side = normalize(cross(axis, abs(axis.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
    vec3 rise = cross(axis, side);

    int corner = Corners[gl_VertexIndex];
    float along = (corner & 4) != 0 ? len + past.y : -past.x;
    vec2 square = vec2((corner & 1) * 2 - 1, (corner & 2) - 1) * wide;

    gl_Position = frame.viewProjection * vec4(from + axis * along + side * square.x + rise * square.y, 1.0);

    vNode = index;
    vHalf = order.items[gl_InstanceIndex] >> 16;

    for (int end = 0; end < 2; end++) {

        SmokeNode node = end == 0 ? one : two;
        vec3 center = node.positionRadius.xyz;
        vec3 glow = vec3(0.0);

        for (int i = 0; i < int(frame.lightCount.x); i++) {

            vec3 toLight = frame.lightPositions[i].xyz - center;
            float soft = max(frame.lightPositions[i].w, node.positionRadius.w);

            glow += frame.lightIntensities[i].rgb / (dot(toLight, toLight) + soft * soft);

        }

        vec4 clip = frame.viewProjection * vec4(center, 1.0);
        vec2 seenAt = clamp(clip.xy / max(clip.w, 1e-3) * 0.5 + 0.5, 0.0, 1.0) * frame.viewport.xy;

        vSun[end] = KeyIlluminanceAt(center) * CloudShadow(center);
        vSky[end] = AmbientIrradiance(center, frame.ambientUp.xyz);
        vGround[end] = AmbientIrradiance(center, -frame.ambientUp.xyz);
        vGlow[end] = glow;
        vClear[end] = ApplyAerialPerspective(vec3(1.0), center, seenAt, 0.0);
        vHaze[end] = ApplyAerialPerspective(vec3(0.0), center, seenAt, 1.0);

    }

}
