#version 450

#include "common.glsl"
#include "plume_common.glsl"
#include "puff_common.glsl"

layout(location = 0) in vec2 vCorner;
layout(location = 1) flat in vec4 vAlbedoOpacity;
layout(location = 2) flat in vec4 vLook;
layout(location = 3) flat in vec4 vCenterRadius;
layout(location = 4) flat in vec3 vSun;
layout(location = 5) flat in vec3 vAmbient;
layout(location = 6) flat in vec3 vGlow;
layout(location = 7) flat in vec3 vGlowDirection;
layout(location = 8) flat in vec4 vOwn;
layout(location = 9) flat in float vStretch;
layout(location = 10) flat in vec3 vClear;
layout(location = 11) flat in vec3 vHaze;

layout(location = 0) out vec4 outColor;

void main() {

    float squared = dot(vCorner, vCorner);

    if (squared >= 1.0) {

        discard;

    }

    vec2 uv = gl_FragCoord.xy * frame.viewport.zw;
    vec2 ndc = uv * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 rayDir = normalize(transpose(mat3(frame.view)) * view);

    vec3 toCenter = vCenterRadius.xyz - frame.cameraPosition.xyz;
    float radius = vCenterRadius.w;
    float centerDistance = length(toCenter);
    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float sceneDistance = depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30;
    bool solid = vLook.z > 0.5;
    bool ground = vLook.w > 0.5;
    bool water = vOwn.w > 0.5;

    // Half the chord through the ball the puff stands for.
    float chord = sqrt(1.0 - squared);
    float opacity;
    float crease = 1.0;
    float smother = 1.0;
    float flatten = 1.0;
    vec3 relief = vec3(0.0);

    if (solid) {

        if (sceneDistance < centerDistance) {

            discard;

        }

        opacity = vAlbedoOpacity.a * smoothstep(1.0, 0.7, squared);

    } else if (water) {

        // A torn sheet of white water: lumps that pull out into strands as it falls, breaking into spray towards its edge.
        float visible = clamp((sceneDistance - centerDistance) / (radius * 0.8) + 0.5, 0.0, 1.0);
        vec2 at = vec2(vCorner.x * sqrt(vStretch), vCorner.y);
        vec4 lumps = texture(cloudNoise, vec3(at * vec2(0.16, 0.24) - vec2(vLook.y * 0.5, 0.0), vLook.x * 9.0));
        vec4 grain = texture(cloudNoise, vec3(at * vec2(0.95, 1.75) + (lumps.gb - 0.47) * 0.35, vLook.x * 5.0 + vLook.y * 0.6));
        float torn = lumps.g * 0.52 + grain.g * 0.48;
        float worn = 0.30 + 0.20 * vLook.y + 0.22 * squared;

        opacity = vAlbedoOpacity.a * visible * smoothstep(1.0, 0.35, squared) * smoothstep(worn, worn + 0.30, torn);
        crease = mix(0.62, 1.12, smoothstep(0.34, 0.66, torn));
        relief = (lumps.gba - 0.47) * 1.5 + (grain.gba - 0.47) * 1.1 + frame.ambientUp.xyz * 0.35;

    } else {

        float visible = clamp((sceneDistance - centerDistance) / (radius * max(chord, 0.05)) * 0.5 + 0.5, 0.0, 1.0);

        // Each puff is turned its own way, so neighbours never share a shape.
        float turn = vLook.x * 40.0;
        vec2 turned = mat2(cos(turn), sin(turn), -sin(turn), cos(turn)) * vCorner;
        // Smoke off the ground swells to tens of metres: its billows keep their own size and grow in number instead.
        float crowd = ground ? clamp(radius / 9.0, 1.0, 2.6) : 1.0;
        vec3 coord = vec3(turned * (0.17 + 0.07 * vLook.x) * crowd, vLook.x * 7.0 + vLook.y * 0.35);
        vec4 broad = texture(cloudNoise, coord);
        vec4 fine = texture(cloudNoise, coord * 2.3 + broad.gbr * 0.15);
        float billow = smoothstep(0.36, 0.76, broad.g * 0.6 + fine.g * 0.4);

        // Noise eats in from the edge, deeper as the puff ages and thins; less into ground smoke, so that its puffs run together.
        float eaten = ground ? mix(0.32, 0.62, vLook.y) : mix(0.42, 0.75, vLook.y);
        float body = smoothstep(0.0, ground ? 0.55 : 0.6, chord - 0.08 - (1.0 - billow) * eaten);

        // Folds too small to make out from here average away, or each puff would read as a dot.
        float near = ground ? smoothstep(8.0, 70.0, radius / centerDistance * abs(frame.projection[1][1]) * frame.viewport.y * 0.5) : 1.0;

        crease = mix(ground ? mix(0.80, 0.55, near) : 0.70, 1.08, billow);
        smother = smoothstep(0.85, 0.25, billow);
        flatten = mix(0.45, 1.0, near);
        relief = ground ? (broad.gba - 0.47) * 1.5 + (fine.gba - 0.47) * 0.9 * near + frame.ambientUp.xyz * 0.45 : vec3(0.0);

        opacity = vAlbedoOpacity.a * body * visible * smoothstep(0.3, 1.0, centerDistance / max(radius, 0.5));

    }

    if (opacity < 0.002) {

        discard;

    }

    vec3 normal = normalize(-toCenter / max(centerDistance, 0.01) * chord + (rayDir * centerDistance - toCenter) / radius);

    // Averaged through the ball, as a shadow cast into smoke has no hard edge.
    vec3 inward = vCenterRadius.xyz + normal * radius * 0.5;
    vec3 across = normalize(cross(rayDir, KeyLightDirection()) + vec3(1e-4)) * radius;
    float shadow = ground
        ? 0.5 * (PlumeSunShadow(inward - across * 0.35) + PlumeSunShadow(inward + across * 0.35 + rayDir * radius * 0.6))
        : PlumeSunShadow(inward);

    // Lit as one rolling bank rather than a heap of balls.
    normal = normalize(normal * flatten + relief);
    vec3 sunDirection = KeyLightDirection();

    // Light seeps round a cloud of droplets, so its dark side is never black, and it brightens towards the sun behind it.
    float wrap = dot(normal, sunDirection) * 0.40 + 0.60;
    float forward = PlumePhaseHG(dot(rayDir, sunDirection), 0.55) * 1.4;
    vec3 sun = vSun * shadow * (wrap + (solid ? 0.0 : forward));
    vec3 glowDirection = vGlowDirection / max(length(vGlowDirection), 1e-6);
    vec3 glow = vGlow * (dot(normal, glowDirection) * 0.40 + 0.60);

    // Fire shows through the thick of a puff and is smothered in the folds round it.
    vec3 radiance = vAlbedoOpacity.rgb * crease / PI * (sun + vAmbient + glow) + vOwn.rgb * smother * chord * 1.5;
    vec3 shaded = (radiance * vClear + vHaze) * opacity;

    // Same blend as the plumes: what is left of the background in alpha.
    outColor = vec4(Expose(shaded), max(1.0 - opacity, 0.02));

}
