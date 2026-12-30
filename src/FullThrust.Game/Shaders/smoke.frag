#version 450

#include "common.glsl"
#include "plume_common.glsl"
#include "smoke_common.glsl"

layout(location = 0) flat in int vNode;
layout(location = 1) flat in vec3 vSun[2];
layout(location = 3) flat in vec3 vSky[2];
layout(location = 5) flat in vec3 vGround[2];
layout(location = 7) flat in vec3 vGlow[2];
layout(location = 9) flat in vec3 vClear[2];
layout(location = 11) flat in vec3 vHaze[2];
layout(location = 13) flat in int vHalf;

layout(location = 0) out vec4 outColor;

const vec3 Alumina = vec3(0.84, 0.81, 0.77);
const vec3 Ice = vec3(0.95);

// Radiance of burning aluminium at the bell.
const float FireLight = 4.6e5;

SmokeNode one = nodes.items[vNode];
SmokeNode two = nodes.items[vNode + 1];

// Share of the way from one node to the next: planes the neighbours share bound it, so nothing shows where stretches meet.
float ShareAt(vec3 p) {

    float from = dot(p - one.positionRadius.xyz, one.jointIce.xyz);
    float to = dot(two.positionRadius.xyz - p, two.jointIce.xyz);

    return clamp(from / max(from + to, 1e-4), 0.0, 1.0);

}

// How far inside the column a point lies, in radii: 1 on the axis of a jet and 0 at its rim, before billows cut into it.
float DepthAt(vec3 p, float share, out vec3 offset) {

    vec3 center = mix(one.positionRadius.xyz, two.positionRadius.xyz, share);
    vec3 apart = mix(one.apartExtinction.xyz, two.apartExtinction.xyz, share);
    float radius = mix(one.positionRadius.w, two.positionRadius.w, share);
    vec3 axis = normalize(two.positionRadius.xyz - one.positionRadius.xyz);

    offset = p - center;
    offset -= axis * dot(offset, axis);

    float miss = PlumeSmin(length(offset - apart), length(offset + apart), radius * 0.9);

    return 1.0 - miss / radius;

}

// Billows, about 0.5: x broad with finer ones on it, y the fine ones alone.
vec2 Billows(vec3 offset, float share, float detail) {

    vec3 axis = normalize(two.positionRadius.xyz - one.positionRadius.xyz);
    vec3 right = mix(one.rightHeat.xyz, two.rightHeat.xyz, share);

    right = normalize(right - axis * dot(right, axis));

    float radius = mix(one.positionRadius.w, two.positionRadius.w, share);
    vec4 look = mix(one.look, two.look, share);
    vec2 across = vec2(dot(offset, right), dot(offset, cross(axis, right))) / radius * 0.21;
    float rolled = look.w * 0.006;
    vec2 found = vec2(0.0);

    // Racing out of the bell they stretch and close up again: one noise fits them there, another at rest.
    for (int at = 0; at < 2; at++) {

        float weight = at == 0 ? 1.0 - look.z : look.z;

        if (weight < 0.01) {

            continue;

        }

        vec3 place = vec3(across + float(at) * 0.37, (at == 0 ? look.x : look.y) * 0.21 + rolled);
        vec4 broad = textureLod(cloudNoise, place, 0.0);
        vec4 fine = textureLod(cloudNoise, place * 2.63 + broad.gbr * 0.10 + 0.19, detail);

        found += weight * vec2(broad.g * 0.50 + broad.b * 0.18 + fine.g * 0.32, fine.g * 0.55 + fine.b * 0.45);

    }

    return smoothstep(0.22, 0.72, found);

}

float Shape(float depth, vec2 billow, float young, float ice) {

    // Billows bite deeper as smoke ages; at the bell the jet still runs smooth.
    float bite = mix(mix(0.26, 0.62, young), 1.0, ice);
    float edge = mix(mix(0.12, 0.22, young), 0.75, ice);

    return smoothstep(0.0, edge, depth + 0.16 - (1.0 - billow.x) * bite);

}

void main() {

    vec2 uv = gl_FragCoord.xy * frame.viewport.zw;
    vec2 ndc = uv * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 rayDir = normalize(transpose(mat3(frame.view)) * view);
    vec3 eye = frame.cameraPosition.xyz;

    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float enter = 0.0;
    float leave = depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30;

    vec3 from = one.positionRadius.xyz;
    vec3 to = two.positionRadius.xyz;

    // Between the planes it shares with its neighbours.
    vec2 heights = vec2(dot(eye - from, one.jointIce.xyz), dot(to - eye, two.jointIce.xyz));
    vec2 climbs = vec2(dot(rayDir, one.jointIce.xyz), -dot(rayDir, two.jointIce.xyz));

    for (int i = 0; i < 2; i++) {

        if (abs(climbs[i]) < 1e-6) {

            leave = heights[i] < 0.0 ? -1.0 : leave;

            continue;

        }

        float crossing = -heights[i] / climbs[i];

        enter = climbs[i] > 0.0 ? max(enter, crossing) : enter;
        leave = climbs[i] < 0.0 ? min(leave, crossing) : leave;

    }

    vec3 axis = normalize(to - from);
    float wide = SmokeReach * max(one.positionRadius.w + length(one.apartExtinction.xyz), two.positionRadius.w + length(two.apartExtinction.xyz));
    vec3 aside = eye - from - axis * dot(eye - from, axis);
    vec3 slant = rayDir - axis * dot(rayDir, axis);
    float a = max(dot(slant, slant), 1e-6);
    float b = dot(aside, slant);
    float inside = b * b - a * (dot(aside, aside) - wide * wide);

    if (inside <= 0.0) {

        discard;

    }

    enter = max(enter, (-b - sqrt(inside)) / a);
    leave = min(leave, (-b + sqrt(inside)) / a);

    if (vHalf != 0) {

        vec3 core = one.flame.yzw - eye;
        vec3 down = normalize(two.flame.yzw - one.flame.yzw);
        float turned = dot(rayDir, down);
        float level = (dot(core, rayDir) - dot(core, down) * turned) / max(1.0 - turned * turned, 1e-3);

        enter = vHalf == SmokeFarHalf ? max(enter, level) : enter;
        leave = vHalf == SmokeNearHalf ? min(leave, level) : leave;

    }

    if (leave <= enter) {

        discard;

    }

    float narrow = min(one.positionRadius.w, two.positionRadius.w);
    float ice = one.jointIce.w;
    int steps = clamp(int(ceil((leave - enter) / (narrow * 0.24))), 2, 13);
    float stride = (leave - enter) / float(steps);
    float jitter = FrameDither(gl_FragCoord.xy);

    // Folds too small to make out average away.
    float pixels = narrow / max(enter, 1.0) * abs(frame.projection[1][1]) * frame.viewport.y * 0.5;
    float detail = clamp(log2(60.0 / max(pixels, 1.0)), 0.0, 4.0);

    vec3 sunward = KeyLightDirection();
    float mu = dot(rayDir, sunward);
    float once = mix(PlumePhaseHG(mu, 0.35) * PI, 0.55 + PlumePhaseHG(mu, 0.70) * PI * 0.6, ice);

    vec3 radiance = vec3(0.0);
    float clear = 1.0;
    float reached = 0.0;

    for (int i = 0; i < steps && clear > 0.02; i++) {

        float t = enter + (float(i) + jitter) * stride;
        vec3 p = eye + rayDir * t;
        float share = ShareAt(p);
        vec3 offset;
        float within = DepthAt(p, share, offset);

        if (within < -SmokeReach + 1.0) {

            continue;

        }

        float radius = mix(one.positionRadius.w, two.positionRadius.w, share);
        float heat = mix(one.rightHeat.w, two.rightHeat.w, share);
        float young = smoothstep(1.0, 0.55, heat);
        vec2 billow = Billows(offset, share, detail);
        float shape = Shape(within, billow, young, ice);

        if (shape <= 0.002) {

            continue;

        }

        float extinction = mix(one.apartExtinction.w, two.apartExtinction.w, share);
        float thickness = extinction * radius;
        float left = exp(-extinction * shape * stride);

        // What stands between here and the sun: the folds close by, then the rest of the column.
        vec3 nearOffset;
        vec3 farOffset;
        float nearWithin = DepthAt(p + sunward * radius * 0.16, share, nearOffset);
        float farWithin = DepthAt(p + sunward * radius * 0.55, share, farOffset);
        float folds = nearWithin > -0.2 ? Shape(nearWithin, Billows(nearOffset, share, detail + 0.5), young, ice) : 0.0;
        float blocked = min(thickness, 5.0) * mix(1.0, 0.35, ice) * (folds * 0.62 + smoothstep(-0.15, 0.5, farWithin) * 0.40);
        float lit = 0.72 * exp(-blocked) + 0.28 * exp(-0.22 * blocked);

        // Light turned over and over within the thick of it comes out evenly; a thin veil sends most of it straight on.
        float turned = mix(once, 0.55 + 0.45 * once, smoothstep(0.1, 1.5, thickness)) / PI;
        float open = mix(mix(0.42, 1.0, smoothstep(0.75, 0.0, within)) * mix(0.45, 1.20, billow.x), 1.0, 0.7 * ice);
        float up = clamp(0.5 + 0.5 * dot(offset, frame.ambientUp.xyz) / radius, 0.0, 1.0);

        vec3 light = mix(vSun[0], vSun[1], share) * (lit * turned);

        light += mix(mix(vGround[0], vGround[1], share), mix(vSky[0], vSky[1], share), 0.35 + 0.4 * up) * (open / PI);
        light += mix(vGlow[0], vGlow[1], share) * (0.10 * open / PI);

        vec3 source = light * mix(Alumina, Ice, ice);

        if (heat > -0.9 && ice < 0.5) {

            // Burning folds cool from the rim inwards and go out one by one.
            float hot = heat + (billow.x - 0.55) * 0.62 * young + (billow.y - 0.5) * 0.25 * young - (1.0 - clamp(within, 0.0, 1.0)) * 0.30 * young;
            float fire = clamp(hot * 1.15, 0.0, 1.0);
            vec3 color = mix(mix(vec3(1.0, 0.20, 0.025), vec3(1.0, 0.42, 0.09), smoothstep(0.05, 0.35, fire)), vec3(1.0, 0.74, 0.42), smoothstep(0.30, 0.85, fire));

            source += color * (FireLight * fire * fire * (0.25 + 0.75 * fire));

            // The flame shows through the smoke it turns to.
            float beyond = max(-heat, 0.0);

            source += Alumina * vec3(1.0, 0.44, 0.15) * (2.2e4 * exp(-beyond * 11.0) * smoothstep(0.55, 0.0, heat) * (0.35 + 0.65 * (1.0 - billow.x)));

        }

        float shown = clear * (1.0 - left);

        radiance += source * mix(vClear[0], vClear[1], share) * shown + mix(vHaze[0], vHaze[1], share) * shown;
        reached += shown * t;
        clear *= left;

    }

    float opacity = 1.0 - clear;

    if (opacity < 0.002) {

        discard;

    }

    float shows = CloudClear(gl_FragCoord.xy, reached / opacity);

    // Same blend as the plumes: what is left of the background in alpha.
    outColor = vec4(Expose(radiance * shows), max(1.0 - opacity * shows, 0.02));

}
