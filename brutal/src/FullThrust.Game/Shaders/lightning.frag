#version 450

#include "common.glsl"

layout(location = 0) in float vAcross;
layout(location = 1) in vec4 vColor;
layout(location = 2) in vec3 vWorldPos;
layout(location = 3) in vec4 vDetail;

layout(location = 0) out vec4 outColor;

float MicroCrackle(float t, float seed) {

    float env = sin(clamp(t, 0.0, 1.0) * PI);
    float w1 = abs(fract(t * 2.0 + seed * 0.37) * 2.0 - 1.0) * 2.0 - 1.0;
    float w2 = abs(fract(t * 5.0 + seed * 0.83) * 2.0 - 1.0) * 2.0 - 1.0;
    float w3 = abs(fract(t * 11.0 + seed * 1.41) * 2.0 - 1.0) * 2.0 - 1.0;

    return env * (w1 * 0.14 + w2 * 0.085 + w3 * 0.045);

}

void main() {

    float t = vDetail.x;
    float seed = vDetail.y;
    float branch = vDetail.z;

    float offset = MicroCrackle(t, seed);
    float u = abs(vAcross - offset);

    if (u >= 1.0) {

        discard;

    }

    float boltDist = length(vWorldPos - frame.cameraPosition.xyz);

    // Volumetric cloud & rain curtain occlusion: bolts behind or inside clouds lose their crisp core and diffuse into a veiled atmospheric glow.
    vec2 volUv = gl_FragCoord.xy * frame.viewport.zw;
    vec2 volInfo = textureLod(cloudDistance, volUv, 0.0).rg;
    float volDist = abs(volInfo.r);
    float volTrans = clamp(volInfo.g, 0.0, 1.0);
    float behindCloud = smoothstep(-250.0, 450.0, boltDist - volDist);
    float cloudVisibility = mix(1.0, volTrans, behindCloud);

    // Rain curtains & intervening humid storm air scatter the crisp channel into softer atmospheric mist with distance.
    float rainScatter = clamp(weather.local.w * 0.55 + weather.nearby.x * 0.45, 0.0, 1.0);
    float airExtinction = weather.fog.x * 0.85 + rainScatter * 0.00018;
    float airTrans = exp(-boltDist * airExtinction);
    float coreClarity = clamp(cloudVisibility * airTrans, 0.0, 1.0);
    // A channel buried in cloud shows only through the glow the volumetrics give it, never as a line drawn over the tops.
    float veilGlow = pow(cloudVisibility, 0.6) * exp(-boltDist * airExtinction * 0.45);

    // Upper portion of a bolt softens naturally as it climbs up into the cloud base.
    float altitude = length(PlanetRelative(vWorldPos)) - BottomRadius();
    float cloudBase = max(weather.nearby.z, 800.0);
    float inCloudFade = 1.0 - smoothstep(cloudBase - 120.0, cloudBase + 650.0, altitude);
    float coreVis = coreClarity * mix(0.18, 1.0, inCloudFade);

    float coreSharp = mix(165.0, 250.0, branch) * mix(0.35, 1.0, coreVis);
    float core = exp(-u * u * coreSharp) * coreVis;
    float sheath = exp(-u * mix(6.5, 13.0, coreVis)) * mix(0.45, 1.0, coreVis);
    float corona = exp(-u * 2.8) * pow(max(1.0 - u, 0.0), 1.3) * (0.28 + 0.35 * (1.0 - coreVis));

    float hotSpot = 0.84 + 0.28 * sin(t * 19.0 + seed * 3.1) * cos(t * 7.0 - seed * 1.7);

    vec3 coreTint = vec3(0.96, 0.98, 1.0);
    vec3 sheathTint = mix(vColor.rgb, coreTint, 0.48);
    vec3 coronaTint = vColor.rgb;
    float flash = vColor.a * hotSpot;

    vec3 radiance = (coreTint * core * 11.5 + sheathTint * sheath * 1.65 * veilGlow + coronaTint * corona * veilGlow) * (flash * 62000.0);
    vec3 exposed = min(radiance * frame.exposure.x, vec3(64000.0));

    outColor = vec4(exposed, 1.0);

}
