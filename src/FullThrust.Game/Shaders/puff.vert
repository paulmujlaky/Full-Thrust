#version 450

#include "common.glsl"
#include "puff_common.glsl"

layout(location = 0) out vec2 vCorner;
layout(location = 1) flat out vec4 vAlbedoOpacity;
layout(location = 2) flat out vec4 vLook;
layout(location = 3) flat out vec4 vCenterRadius;
layout(location = 4) flat out vec3 vSun;
layout(location = 5) flat out vec3 vAmbient;
layout(location = 6) flat out vec3 vGlow;
layout(location = 7) flat out vec3 vGlowDirection;
layout(location = 8) flat out vec3 vOwn;

// What the air between leaves of its light, and adds to it.
layout(location = 9) flat out vec3 vClear;
layout(location = 10) flat out vec3 vHaze;

void main() {

    Puff puff = puffs.items[int(pc.params.x) + gl_InstanceIndex];
    vec3 center = puff.positionRadius.xyz;
    float radius = puff.positionRadius.w;

    vec3 toEye = frame.cameraPosition.xyz - center;
    float range = max(length(toEye), 0.01);
    vec3 forward = toEye / range;

    // A flake smaller than a pixel keeps a pixel's size and gives up opacity instead, or it would flicker.
    float pixel = range * 2.0 / (abs(frame.projection[1][1]) * frame.viewport.y);
    float drawn = puff.look.z > 0.5 ? max(radius, pixel * 0.75) : radius;
    float cover = (radius * radius) / (drawn * drawn);

    vec3 side = normalize(cross(abs(forward.y) < 0.95 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0), forward));
    // Smoke still racing out over the ground is drawn out along its way.
    vec3 along = puff.drift.xyz - forward * dot(puff.drift.xyz, forward);
    float seen = length(along);

    if (seen > 1e-3) {

        side = along / seen;

    }

    float stretch = 1.0 + puff.drift.w * seen;
    vec3 rise = cross(forward, side);
    vec2 corner = vec2((gl_VertexIndex & 1) * 2 - 1, (gl_VertexIndex & 2) - 1);

    gl_Position = frame.viewProjection * vec4(center + (side * corner.x * stretch + rise * corner.y) * drawn, 1.0);

    // Lit once per puff: it is soft enough for one sample of each light.
    vGlow = vec3(0.0);
    vGlowDirection = vec3(0.0);

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 toLight = frame.lightPositions[i].xyz - center;
        float soft = max(frame.lightPositions[i].w, radius);
        float squared = dot(toLight, toLight) + soft * soft;
        vec3 light = frame.lightIntensities[i].rgb / squared;

        vGlow += light;
        vGlowDirection += normalize(toLight + vec3(1e-4)) * dot(light, vec3(0.333));

    }

    vGlow *= puff.light.z;
    vCorner = corner;
    vAlbedoOpacity = vec4(puff.albedoOpacity.rgb, puff.albedoOpacity.a * cover);
    vLook = puff.look;
    vOwn = puff.glow.rgb;
    vCenterRadius = vec4(center, drawn);

    vec4 clip = frame.viewProjection * vec4(center, 1.0);
    vec2 seenAt = clamp(clip.xy / max(clip.w, 1e-3) * 0.5 + 0.5, 0.0, 1.0) * frame.viewport.xy;

    vClear = ApplyAerialPerspective(vec3(1.0), center, seenAt, 0.0);
    vHaze = ApplyAerialPerspective(vec3(0.0), center, seenAt, 1.0);

    // Only smoke off the ground: a vessel's own vapour is close by, and must not fade when the camera is in cloud.
    if (puff.look.w > 0.5) {

        vAlbedoOpacity.a *= CloudClear(seenAt, range);

    }

    vSun = KeyIlluminanceAt(center) * puff.light.x * CloudShadow(center);
    vAmbient = 0.5 * puff.light.y * (AmbientIrradiance(center, frame.ambientUp.xyz) + AmbientIrradiance(center, -frame.ambientUp.xyz));

}
