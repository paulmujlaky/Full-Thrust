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

    // Half the chord through the ball the puff stands for.
    float chord = sqrt(1.0 - squared);
    float opacity;
    float crease = 1.0;

    if (solid) {

        if (sceneDistance < centerDistance) {

            discard;

        }

        opacity = vAlbedoOpacity.a * smoothstep(1.0, 0.7, squared);

    } else {

        float visible = clamp((sceneDistance - centerDistance) / (radius * max(chord, 0.05)) * 0.5 + 0.5, 0.0, 1.0);

        // Each puff is turned its own way, so neighbours never share a shape.
        float turn = vLook.x * 40.0;
        vec2 turned = mat2(cos(turn), sin(turn), -sin(turn), cos(turn)) * vCorner;
        vec3 coord = vec3(turned * (0.17 + 0.07 * vLook.x), vLook.x * 7.0 + vLook.y * 0.35);
        vec4 broad = texture(cloudNoise, coord);
        float fine = texture(cloudNoise, coord * 2.3 + broad.gbr * 0.15).g;
        float billow = smoothstep(0.36, 0.76, broad.g * 0.6 + fine * 0.4);

        // Noise eats in from the edge, deeper as the puff ages and thins.
        float body = smoothstep(0.0, 0.6, chord - 0.08 - (1.0 - billow) * mix(0.42, 0.75, vLook.y));

        crease = mix(0.70, 1.06, billow);

        opacity = vAlbedoOpacity.a * body * visible * smoothstep(0.3, 1.0, centerDistance / max(radius, 0.5));

    }

    if (opacity < 0.002) {

        discard;

    }

    vec3 normal = normalize(-toCenter / max(centerDistance, 0.01) * chord + (rayDir * centerDistance - toCenter) / radius);
    vec3 sunDirection = KeyLightDirection();
    vec3 position = vCenterRadius.xyz + normal * radius * 0.5;

    // Light seeps round a cloud of droplets, so its dark side is never black, and it brightens towards the sun behind it.
    float wrap = dot(normal, sunDirection) * 0.40 + 0.60;
    float forward = PlumePhaseHG(dot(rayDir, sunDirection), 0.55) * 1.4;
    vec3 sun = vSun * PlumeSunShadow(position) * CloudShadow(vCenterRadius.xyz) * (wrap + (solid ? 0.0 : forward));
    vec3 glowDirection = vGlowDirection / max(length(vGlowDirection), 1e-6);
    vec3 glow = vGlow * (dot(normal, glowDirection) * 0.40 + 0.60);

    vec3 radiance = vAlbedoOpacity.rgb * crease / PI * (sun + vAmbient + glow);
    vec3 shaded = ApplyAerialPerspective(radiance * opacity, vCenterRadius.xyz, gl_FragCoord.xy, opacity);

    // Same blend as the plumes: what is left of the background in alpha, which also marks the pixel as moving for TAA.
    outColor = vec4(Expose(shaded), max(1.0 - opacity, 0.02));

}
