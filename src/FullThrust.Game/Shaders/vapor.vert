#version 450

#include "common.glsl"
#include "vapor_common.glsl"

layout(location = 0) flat out int vIndex;
layout(location = 1) flat out vec3 vSun;
layout(location = 2) flat out vec3 vAmbient;
layout(location = 3) flat out vec3 vGlow;

// What the air between leaves of its light, and adds to it.
layout(location = 4) flat out vec3 vClear;
layout(location = 5) flat out vec3 vHaze;

// A box round each cloud, as one strip.
void main() {

    Vapor v = vapors.items[gl_InstanceIndex];
    vec3 axis = v.axisLength.xyz;
    vec3 right = v.rightReach.xyz;
    vec3 up = cross(axis, right);

    int bit = 1 << gl_VertexIndex;
    vec3 corner = vec3((0x287a & bit) != 0, (0x02af & bit) != 0, (0x31e3 & bit) != 0);
    float along = mix(-VaporLead(v), v.axisLength.w, corner.z);
    vec2 across = (corner.xy * 2.0 - 1.0) * v.rightReach.w;

    gl_Position = frame.viewProjection * vec4(v.originRadius.xyz + axis * along + right * across.x + up * across.y, 1.0);

    // Lit once: the whole of it is small against the clouds and the sky.
    vec3 center = v.originRadius.xyz + axis * (0.4 * v.axisLength.w) + right * (int(v.lee.w) == VaporShell ? 0.0 : v.originRadius.w);

    vIndex = gl_InstanceIndex;
    vSun = KeyIlluminanceAt(center) * CloudShadow(center);
    vAmbient = (AmbientIrradiance(center, frame.ambientUp.xyz) + AmbientIrradiance(center, -frame.ambientUp.xyz)) / (2.0 * PI);
    vGlow = vec3(0.0);

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 toLight = frame.lightPositions[i].xyz - center;
        float soft = max(frame.lightPositions[i].w, v.originRadius.w);

        vGlow += frame.lightIntensities[i].rgb / (dot(toLight, toLight) + soft * soft) / (4.0 * PI);

    }

    vec4 clip = frame.viewProjection * vec4(center, 1.0);
    vec2 seenAt = clamp(clip.xy / max(clip.w, 1e-3) * 0.5 + 0.5, 0.0, 1.0) * frame.viewport.xy;

    vClear = ApplyAerialPerspective(vec3(1.0), center, seenAt, 0.0);
    vHaze = ApplyAerialPerspective(vec3(0.0), center, seenAt, 1.0);

}
