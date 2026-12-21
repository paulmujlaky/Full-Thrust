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

const int RainLayers = 9;
const int SnowLayers = 10;
const int DustLayers = 3;

const float RainFallSpeed = 8.4;
const float SnowFallSpeed = 1.5;

// The eye smears a falling drop over about a twelfth of a second, which is why rain reads as streaks.
const float RainExposure = 1.0 / 18.0;
const float RainStreakLimit = 1.1;
const float SnowExposure = 1.0 / 40.0;

// Drops refract the scene behind them rather than hiding it: against bright mist at night, more than a trace of occlusion drew them as dark specks.
const float RainOcclusion = 0.04;

vec3 Hash32(vec2 p, float salt) {

    vec3 q = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973) + salt * 0.137);

    q += dot(q, q.yxz + 33.33);

    return fract((q.xxy + q.yxx) * q.zyx);

}

struct FallFrame {

    vec3 fall;
    vec3 a;
    vec3 b;

    float speed;

};

FallFrame MakeFall(vec3 velocity) {

    FallFrame f;

    f.speed = max(length(velocity), 0.1);
    f.fall = velocity / f.speed;
    f.a = normalize(cross(f.fall, abs(f.fall.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
    f.b = cross(f.fall, f.a);

    return f;

}

// Layers are cylinders round the fall axis through the eye, so a whole streak lies in its layer; a sphere would only slice each one to a dot.
// Returns (arc, along) on the layer and the distance t along the view ray. Layers ride sideways with the eye, which falling rain hides, but stay true to the world along the fall.
bool FallLayer(FallFrame f, vec3 camera, vec3 direction, float radius, float time, float cellArc, out vec2 coord, out float t) {

    float down = dot(direction, f.fall);
    // Straight along the fall the layer lies at infinity; held just short of it, the vanishing point keeps its haze rather than a hole.
    float perp = max(sqrt(max(1.0 - down * down, 0.0)), 0.004);

    t = radius / perp;

    vec2 around = vec2(dot(direction, f.a), dot(direction, f.b)) / perp;
    float arc = atan(around.y, around.x) * radius;

    coord = vec2(arc / cellArc, dot(camera, f.fall) + t * down - f.speed * time);

    return true;

}

// How far one pixel steps along the fall on this layer; toward the fall's vanishing point it races, and drops there blur into haze instead of aliasing.
float FallStep(FallFrame f, vec3 direction, float radius, float pixelAngle) {

    float down = dot(direction, f.fall);
    float perpSquared = max(1.0 - down * down, 1e-5);

    return radius * pixelAngle / perpSquared;

}

// Cells round a layer: a whole number, so the seam behind the eye never shows.
float LayerCells(float radius, float target) {

    return max(floor(2.0 * PI * radius / target), 3.0);

}

// The average a layer of streaks leaves on a pixel, for the share of it too fine to draw.
float RainHaze(float cellArc, float t, float pixelAngle, float rate) {

    float width = max(0.0027, t * pixelAngle * 0.85);
    float coverage = min(width * 0.9 / cellArc, 1.0);

    return rate * 0.47 * coverage * pow(0.0027 / width, 0.55) * 0.2;

}

void RainStreaks(vec2 coord, float cells, float cellArc, float t, float pixelAngle, float streak, float rate, float salt, vec3 tint, inout vec3 light, inout float cover) {

    float column = mod(floor(coord.x), cells);
    vec3 lane = Hash32(vec2(column, salt), salt);
    float period = streak * (1.35 + 0.9 * lane.y);
    float a = coord.y / period + lane.x * 7.0;
    float row = floor(a);
    vec3 rnd = Hash32(vec2(column, row), salt + 13.0);

    if (rnd.z > rate) {

        return;

    }

    float footprint = t * pixelAngle;
    float drop = 0.0016 + 0.0022 * rnd.x;
    float width = max(drop, footprint * 0.85);
    float x = (fract(coord.x) - 0.15 - 0.7 * rnd.y) * cellArc;
    float len = streak * (0.65 + 0.5 * rnd.y);
    float y = fract(a) * period - (period - len) * rnd.x;

    if (y < 0.0 || y > len) {

        return;

    }

    // Thin streaks keep their light spread over the pixel they smear across, but never fade below a faint thread.
    float energy = pow(drop / width, 0.55);
    float across = 1.0 - smoothstep(width * 0.3, width * 0.5 + footprint * 0.5, abs(x));
    float along = smoothstep(0.0, len * 0.25, y) * (1.0 - smoothstep(len * 0.7, len, y));
    // Drops are nearly clear: they show as the sky they refract, and those just past the eye are out of focus.
    float focus = mix(0.4, 1.0, smoothstep(0.8, 4.0, t));
    float alpha = energy * across * along * focus * mix(0.12, 0.28, rnd.z / max(rate, 1e-3));

    light += (1.0 - cover) * tint * alpha;
    cover += (1.0 - cover) * alpha * RainOcclusion;

}

void SnowFlakes(vec2 coord, float cells, float cellArc, float t, float pixelAngle, float blur, float rate, float gustiness, float time, float salt, vec3 tint, inout vec3 light, inout float cover) {

    float period = cellArc * 1.25;
    float column = mod(floor(coord.x), cells);
    float a = coord.y / period + Hash32(vec2(column, salt), salt).x * 5.0;
    vec2 cell = vec2(column, floor(a));
    vec3 rnd = Hash32(cell, salt + 41.0);

    if (rnd.z > rate) {

        return;

    }

    float flutter = time * (1.6 + 1.9 * rnd.x) + rnd.y * 6.2832;
    vec2 drift = vec2(cos(flutter), sin(flutter * 0.83)) * (0.12 + 0.12 * gustiness);
    vec2 centre = vec2(0.2 + 0.6 * rnd.x, 0.2 + 0.6 * rnd.y) + drift * 0.5;
    vec2 local = (vec2(fract(coord.x), fract(a)) - centre) * vec2(cellArc, period);

    float footprint = t * pixelAngle;
    float flake = 0.004 + 0.007 * rnd.x * rnd.x;
    float size = max(flake, footprint * 0.8);
    float smear = min(blur, period * 0.4);
    float dist = length(vec2(local.x, max(abs(local.y) - smear * 0.5, 0.0)));
    float energy = pow(flake / size, 0.7) * inversesqrt(1.0 + smear / size);
    float alpha = energy * (1.0 - smoothstep(size * 0.35, size, dist)) * mix(0.55, 0.85, rnd.z / max(rate, 1e-3));

    light += (1.0 - cover) * tint * alpha;
    cover += (1.0 - cover) * alpha * 0.6;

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
    vec3 flashLight = LightningGlowAt(camera, 1.0) * 0.05;

    vec3 light = vec3(0.0);
    float cover = 0.0;

    if (rainRate > 0.015) {

        FallFrame f = MakeFall(wind * 0.85 - up * RainFallSpeed);
        float glint = pow(max(dot(direction, frame.sunDirection.xyz), 0.0), 6.0);
        vec3 tint = sky * 0.9 + sun * (0.024 + 0.08 * glint) + flashLight;
        float streak = min(f.speed * RainExposure, RainStreakLimit);
        float rate = rainRate * 0.6 + 0.06;
        float extra = max(rainRate - 0.55, 0.0) * 0.9;
        float haze = 0.0;

        for (int layer = 0; layer < RainLayers; layer++) {

            float radius = 1.1 * pow(1.52, float(layer));
            float cells = LayerCells(radius, 0.065 * pow(radius, 0.8));
            float cellArc = 2.0 * PI * radius / cells;
            vec2 coord;
            float t;

            if (!FallLayer(f, camera, direction, radius, time, cellArc, coord, t) || t > sceneDistance) {

                continue;

            }

            float clarity = 1.0 - smoothstep(0.15, 0.9, FallStep(f, direction, radius, pixelAngle) / streak);

            haze += (1.0 - clarity) * RainHaze(cellArc, t, pixelAngle, rate + extra);

            if (clarity < 0.01) {

                continue;

            }

            coord.x += sin(coord.y * 0.37 + time * 2.3 + float(layer)) * 0.06 * gustiness;

            RainStreaks(coord, cells, cellArc, t, pixelAngle, streak, rate, float(layer) + 1.0, tint * clarity, light, cover);

            // A second staggered population fills downpours without one cell holding two drops.
            if (extra > 0.0) {

                RainStreaks(coord + vec2(0.5, streak * 0.61), cells, cellArc, t, pixelAngle, streak * 0.9, extra, float(layer) + 31.0, tint * (0.9 * clarity), light, cover);

            }

        }

        light += (1.0 - cover) * tint * haze;
        cover += (1.0 - cover) * haze * RainOcclusion;

    }

    if (snowRate > 0.015) {

        FallFrame f = MakeFall(wind * 0.7 - up * SnowFallSpeed);
        vec3 baseTint = (sky * 0.96 + sun * 0.24 + flashLight) * vec3(0.96, 0.98, 1.0);
        vec3 tint = baseTint;
        float blur = f.speed * SnowExposure;
        float rate = snowRate * 0.8 + 0.15;
        float haze = 0.0;

        for (int layer = 0; layer < SnowLayers; layer++) {

            float radius = 0.9 * pow(1.5, float(layer));
            float cells = LayerCells(radius, 0.055 * pow(radius, 0.75));
            float cellArc = 2.0 * PI * radius / cells;
            vec2 coord;
            float t;

            if (!FallLayer(f, camera, direction, radius, time, cellArc, coord, t) || t > sceneDistance) {

                continue;

            }

            float clarity = 1.0 - smoothstep(0.1, 0.7, FallStep(f, direction, radius, pixelAngle) / (cellArc * 1.25));
            float flake = max(0.0065, t * pixelAngle * 0.8);

            haze += (1.0 - clarity) * min(flake * flake * 0.9 / (cellArc * cellArc), 1.0) * pow(0.0065 / flake, 0.7) * 0.7 * rate * (1.0 + 1.5 * snowRate);

            if (clarity < 0.01) {

                continue;

            }

            tint = baseTint * clarity;

            SnowFlakes(coord, cells, cellArc, t, pixelAngle, blur, rate, gustiness, time, float(layer) + 1.0, tint, light, cover);

            // Blizzards pack a second and third population into every layer.
            if (snowRate > 0.3) {

                SnowFlakes(coord + vec2(0.5, cellArc * 0.55), cells, cellArc, t, pixelAngle, blur, (snowRate - 0.3) * 1.4, gustiness, time, float(layer) + 23.0, tint, light, cover);

            }

            if (snowRate > 0.6) {

                SnowFlakes(coord + vec2(0.27, cellArc * 0.87), cells, cellArc, t, pixelAngle, blur, (snowRate - 0.6) * 2.2, gustiness, time * 1.13, float(layer) + 57.0, tint, light, cover);

            }

        }

        haze = min(haze, 0.35);
        light += (1.0 - cover) * baseTint * haze;
        cover += (1.0 - cover) * haze * 0.6;

    }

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
