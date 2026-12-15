#version 450

#include "common.glsl"

layout(location = 0) in vec2 vUv;

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(location = 0) out vec4 outColor;

// Mirrors PrecipitationPush in Rendering/Weather/PrecipitationPass.cs.
layout(push_constant) uniform Push {

    vec4 params;
    vec4 weights;

} pc;

const int RainLayers = 8;
const int SnowLayers = 6;
const int DustLayers = 3;

const float RainFallSpeed = 8.4;
const float SnowFallSpeed = 1.75;
const float Shutter = 1.0 / 24.0;

vec3 Hash32(vec2 p, float salt) {

    vec3 q = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973) + salt * 0.137);

    q += dot(q, q.yxz + 33.33);

    return fract((q.xxy + q.yxx) * q.zyx);

}

vec3 LightningScatterAt(vec3 p) {

    int count = int(weather.keyframe.w + 0.5);
    vec3 sum = vec3(0.0);

    for (int i = 0; i < MaxLightningBolts && i < count; i++) {

        float flash = weather.lightningPos[i].w;

        if (flash > 0.01) {

            float d = length(weather.lightningPos[i].xyz - p);
            float rad = max(weather.lightningColor[i].w, 1200.0);

            sum += weather.lightningColor[i].rgb * exp(-d / (rad * 1.5)) * 0.03;

        }

    }

    return sum;

}

// Evaluates one raindrop streak inside a grid cell on a depth shell.
void AccumulateRainDrop(vec2 side, float along, float radius, float cell, float pixelAngle, float streak, float rainRate, vec3 tint, float salt, inout vec3 light, inout float cover) {

    vec2 index = floor(side / cell);
    vec3 rnd = Hash32(index, salt);

    if (rnd.z > rainRate * 0.94 + 0.04) {

        return;

    }

    vec2 centre = (index + 0.14 + 0.72 * rnd.xy) * cell;
    float dist = length(side - centre);
    float footprint = radius * pixelAngle;
    float dropRadius = 0.0018 + 0.0012 * rnd.z;
    float width = max(dropRadius, footprint * 0.75);
    float energy = dropRadius / width;
    float period = 0.85 + 0.95 * rnd.y;
    float phase = fract(along / period + rnd.x) * period;
    float dropStreak = streak * (0.75 + 0.5 * rnd.x);
    float body = smoothstep(0.0, dropStreak * 0.16, phase) * (1.0 - smoothstep(dropStreak * 0.58, dropStreak, phase));
    float alpha = energy * (1.0 - smoothstep(width * 0.4, width, dist)) * body * smoothstep(0.28, 0.95, radius);

    light += (1.0 - cover) * tint * alpha * 1.15;
    cover += (1.0 - cover) * alpha * 0.36;

}

void main() {

    float snowRate = pc.weights.x;
    float dustRate = pc.weights.y;
    float gustiness = pc.weights.z;
    float rainRate = pc.weights.w;

    vec2 ndc = vUv * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 direction = normalize(transpose(mat3(frame.view)) * view);
    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float sceneDistance = depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30;

    vec3 camera = frame.cameraPosition.xyz;
    vec3 up = normalize(PlanetRelative(camera));
    vec3 wind = WeatherWind();
    float time = pc.params.x;
    float pixelAngle = pc.params.z;

    vec3 sky = AtmosphereIrradiance(camera, up) / PI;
    vec3 sun = SunIlluminanceAt(camera) * CloudShadow(camera);
    vec3 flashLight = LightningScatterAt(camera);

    vec3 light = vec3(0.0);
    float cover = 0.0;

    // 1. Dense multi-layer liquid rain: 8 shells with dual staggered drops per near cell for torrential storm density.
    if (rainRate > 0.015) {

        vec3 velocity = wind * 0.85 - up * RainFallSpeed;
        float speed = length(velocity);
        vec3 fall = velocity / max(speed, 0.1);
        vec3 across = normalize(cross(fall, abs(fall.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
        vec3 beside = cross(fall, across);

        float glintPhase = pow(max(dot(direction, frame.sunDirection.xyz), 0.0), 6.0);
        vec3 tint = sky * 0.88 + sun * (0.024 + 0.08 * glintPhase) + flashLight * 0.85;
        float streak = speed * Shutter;

        for (int layer = 0; layer < RainLayers; layer++) {

            float radius = 0.65 * pow(1.72, float(layer));

            if (radius > sceneDistance) {

                break;

            }

            vec3 p = camera + direction * radius;
            float along = dot(p, fall) - speed * time;
            vec2 side = vec2(dot(p, across), dot(p, beside));
            float sway = sin(along * 0.42 + time * 3.1 + float(layer) * 1.9) * 0.035 * gustiness;

            side.x += sway;

            float cell = 0.052 * pow(radius, 0.72);

            AccumulateRainDrop(side, along, radius, cell, pixelAngle, streak, rainRate, tint, float(layer) + 1.0, light, cover);

            // Second staggered drop population in the nearest 5 shells doubles perceived raindrop volume in downpours.
            if (layer < 5 && rainRate > 0.18) {

                vec2 sideB = side + vec2(cell * 0.47, cell * 0.63);
                float alongB = along - speed * 0.13;

                AccumulateRainDrop(sideB, alongB, radius, cell * 1.12, pixelAngle, streak * 0.88, rainRate * 0.92, tint * 0.92, float(layer) + 27.0, light, cover);

            }

            if (cover > 0.85) {

                break;

            }

        }

    }

    // 2. Dense swirling snow / blizzard flakes across 6 depth shells.
    if (snowRate > 0.015) {

        vec3 velocity = wind * 0.65 - up * SnowFallSpeed;
        float speed = length(velocity);
        vec3 fall = velocity / max(speed, 0.1);
        vec3 across = normalize(cross(fall, abs(fall.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
        vec3 beside = cross(fall, across);

        vec3 snowTint = (sky * 0.96 + sun * 0.24 + flashLight * 0.55) * vec3(0.96, 0.98, 1.0);

        for (int layer = 0; layer < SnowLayers; layer++) {

            float radius = 0.95 * pow(1.82, float(layer));

            if (radius > sceneDistance) {

                break;

            }

            vec3 p = camera + direction * radius;
            float along = dot(p, fall) - speed * time;
            vec2 side = vec2(dot(p, across), dot(p, beside));
            float cell = 0.15 * pow(radius, 0.7);
            vec2 index = floor(side / cell);
            vec3 rnd = Hash32(index, float(layer) + 41.0);

            if (rnd.z > snowRate * 0.88 + 0.06) {

                continue;

            }

            float period = 1.45 + 1.35 * rnd.y;
            float phase = fract(along / period + rnd.x);
            float flutter = time * (2.3 + 1.8 * rnd.x) + rnd.y * 6.2832;
            vec2 drift = vec2(cos(flutter), sin(flutter * 0.83)) * (0.048 + 0.055 * gustiness) * cell;
            vec2 centre = (index + 0.2 + 0.6 * rnd.xy) * cell + drift;

            float dSide = length(side - centre);
            float dAlong = abs(phase - 0.5) * period;
            float flakeSize = max((0.0055 + 0.0065 * rnd.x) * (1.0 + 0.18 * float(layer)), radius * pixelAngle * 0.9);
            float dist = length(vec2(dSide, dAlong * 0.65));
            float flake = (1.0 - smoothstep(flakeSize * 0.25, flakeSize, dist)) * smoothstep(0.4, 1.1, radius);
            float alpha = flake * mix(0.48, 0.78, snowRate);

            light += (1.0 - cover) * snowTint * alpha;
            cover += (1.0 - cover) * alpha * 0.65;

        }

    }

    // 3. Desert dust / sandstorm ribbons.
    if (dustRate > 0.02) {

        vec3 flowDir = length(wind) > 0.5 ? normalize(wind) : normalize(cross(up, vec3(0.0, 0.0, 1.0)));
        vec3 sideDir = cross(up, flowDir);
        float flowSpeed = max(length(wind), 9.0);
        vec3 dustTint = (sky * 0.55 + sun * 0.28) * vec3(0.84, 0.62, 0.40);

        for (int layer = 0; layer < DustLayers; layer++) {

            float radius = 2.8 * pow(2.4, float(layer));

            if (radius > sceneDistance) {

                break;

            }

            vec3 p = camera + direction * radius;
            float along = dot(p, flowDir) - flowSpeed * time * 0.75;
            float across = dot(p, sideDir);
            float vert = dot(p, up);

            vec2 gustCoord = vec2(along * 0.14 + float(layer) * 3.7, vert * 0.35 + across * 0.08);
            vec2 cell = floor(gustCoord);
            vec2 f = fract(gustCoord);
            vec2 u = f * f * (3.0 - 2.0 * f);

            float n00 = Hash32(cell, float(layer) + 81.0).x;
            float n10 = Hash32(cell + vec2(1.0, 0.0), float(layer) + 81.0).x;
            float n01 = Hash32(cell + vec2(0.0, 1.0), float(layer) + 81.0).x;
            float n11 = Hash32(cell + vec2(1.0, 1.0), float(layer) + 81.0).x;
            float wisp = mix(mix(n00, n10, u.x), mix(n01, n11, u.x), u.y);

            float sheet = smoothstep(0.32, 0.85, wisp) * dustRate * 0.15 * smoothstep(0.8, 2.5, radius);

            light += (1.0 - cover) * dustTint * sheet;
            cover += (1.0 - cover) * sheet;

        }

    }

    outColor = vec4(min(light * frame.exposure.x, vec3(64000.0)), 1.0 - cover);

}
