#version 450

#include "common.glsl"

layout(location = 0) in vec2 vUv;

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(location = 0) out vec4 outColor;

// Mirrors RainPush in Rendering/Weather/RainPass.cs.
layout(push_constant) uniform Push {

    // x wrapped seconds, y rain and z snow falling round the eye 0..1, w radians a pixel spans.
    vec4 params;

} pc;

const int RainLayers = 8;
const int SnowLayers = 9;

// Metres a second drops of two millimetres and dry flakes settle at.
const float RainSpeed = 6.5;
const float SnowSpeed = 1.1;

// Seconds the eye smears a falling thing over.
const float Smear = 0.045;

// Water is clear: a drop bends the scene behind it rather than hiding it.
const float RainCover = 0.05;
const float SnowCover = 0.65;

vec3 Hash(ivec3 cell) {

    uvec3 v = uvec3(cell + 65536) * 1664525u + 1013904223u;

    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;

    v ^= v >> 16u;

    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;

    return vec3(v & 0xFFFFFu) / float(0xFFFFF);

}

struct Fall {

    vec3 axis;
    vec3 a;
    vec3 b;

    float speed;

};

Fall FallAlong(vec3 velocity) {

    Fall f;

    f.speed = max(length(velocity), 0.1);
    f.axis = velocity / f.speed;
    f.a = normalize(cross(f.axis, abs(f.axis.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
    f.b = cross(f.axis, f.a);

    return f;

}

// Drops fall on cylinders round the axis of their fall through the eye, so each streak lies whole in its layer.
struct Layer {

    // x metres round the cylinder, y metres along the fall.
    vec2 at;

    // Metres along the view ray, metres a pixel covers across the fall and along it, cells round the layer and the width of one.
    float t;
    float across;
    float along;
    float cells;
    float width;

};

Layer LayerAt(Fall f, vec3 direction, float radius, float cell, float time) {

    Layer l;

    float down = dot(direction, f.axis);
    float side = max(sqrt(max(1.0 - down * down, 0.0)), 0.004);

    l.t = radius / side;
    l.at = vec2(atan(dot(direction, f.b), dot(direction, f.a)) * radius, dot(frame.cameraPosition.xyz, f.axis) + l.t * down - f.speed * time);
    l.across = l.t * pc.params.w;
    l.along = l.across / side;

    // Whole cells, so there is no seam behind the eye.
    l.cells = max(floor(2.0 * PI * radius / cell), 3.0);
    l.width = 2.0 * PI * radius / l.cells;

    return l;

}

// Light a streak of a given thickness and length catches in this pixel, 0..1.
float Streak(Layer l, float thickness, float reach, float share, int salt) {

    float x = l.at.x / l.width;
    int column = int(mod(floor(x), l.cells));
    float lane = Hash(ivec3(column, salt, 7)).x;
    float period = reach * (1.4 + lane);
    float y = l.at.y / period + 9.0 * lane;
    vec3 random = Hash(ivec3(column, int(floor(y)), salt));

    if (random.z > share) {

        return 0.0;

    }

    float drop = thickness * (0.6 + 0.8 * random.x);
    float seen = max(drop, l.across);
    float off = abs((fract(x) - 0.2 - 0.6 * random.y) * l.width);
    float u = (fract(y) * period - (period - reach) * random.x) / reach;

    if (u < 0.0 || u > 1.0) {

        return 0.0;

    }

    // A drop thinner than a pixel lights only its share of it.
    return drop / seen * (1.0 - smoothstep(0.35 * seen, 0.6 * seen + 0.4 * l.across, off)) * smoothstep(0.0, 0.2, u) * smoothstep(1.0, 0.75, u);

}

float Flake(Layer l, float smear, float share, float time, int salt) {

    vec2 cell = vec2(l.width, l.width * 1.3);
    vec2 p = l.at / cell;
    int column = int(mod(floor(p.x), l.cells));

    p.y += 7.0 * Hash(ivec3(column, salt, 3)).x;

    vec3 random = Hash(ivec3(column, int(floor(p.y)), salt));

    if (random.z > share) {

        return 0.0;

    }

    // Flakes swing from side to side as they sink.
    float swing = time * (1.3 + 1.7 * random.x) + 6.28 * random.y;
    vec2 centre = 0.25 + 0.5 * random.xy + 0.12 * vec2(cos(swing), sin(0.8 * swing));
    vec2 off = abs((fract(p) - centre) * cell);
    float size = 0.0025 + 0.004 * random.x * random.x;
    float seen = max(size, l.across);
    float d = length(vec2(off.x, max(off.y - 0.5 * smear, 0.0)));

    return size * size / (seen * seen) * (1.0 - smoothstep(0.5 * seen, 1.1 * seen, d)) / (1.0 + 0.5 * smear / seen);

}

void main() {

    vec3 direction = ViewDirection(vUv * 2.0 - 1.0);
    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float scene = depth > 0.0 ? frame.projection[3][2] / depth / max(-(frame.view * vec4(direction, 0.0)).z, 1e-4) : 1e30;

    vec3 camera = frame.cameraPosition.xyz;
    vec3 up = normalize(PlanetRelative(camera));
    float time = pc.params.x;
    float rain = pc.params.y;
    float snow = pc.params.z;

    vec3 sky = AtmosphereIrradiance(camera, up) / PI + LightningGlowAt(camera) * 0.05;
    vec3 sun = SunIlluminanceAt(camera) * CloudShadow(camera);

    vec3 light = vec3(0.0);
    float clear = 1.0;

    if (rain > 0.01) {

        Fall f = FallAlong(WeatherWind() * 0.8 - up * RainSpeed);
        float reach = min(f.speed * Smear, 0.7);

        // Drops send sunlight mostly onward.
        vec3 tint = sky + sun * (0.02 + 0.25 * pow(max(dot(direction, frame.sunDirection.xyz), 0.0), 12.0));

        for (int i = 0; i < RainLayers; i++) {

            float radius = 1.1 * pow(1.55, float(i));
            Layer l = LayerAt(f, direction, radius, 0.05 * pow(radius, 0.75), time);

            if (l.t > scene) {

                break;

            }

            // Looking along the fall, streaks run together into a haze.
            float drawn = 1.0 - smoothstep(0.2, 0.8, l.along / reach);
            float share = 0.12 + 0.75 * sqrt(rain);
            float haze = share * 0.0022 / l.width * 0.35;
            float lit = haze;

            if (drawn > 0.01) {

                lit = mix(haze, max(Streak(l, 0.0022, reach, share, i + 1), Streak(Layer(l.at + vec2(0.5 * l.width, 0.37), l.t, l.across, l.along, l.cells, l.width), 0.0016, reach, share * rain, i + 40)), drawn);

            }

            lit *= 0.45 * smoothstep(0.5, 2.5, l.t);
            light += clear * tint * lit;
            clear *= 1.0 - lit * RainCover;

        }

    }

    if (snow > 0.01) {

        Fall f = FallAlong(WeatherWind() * 0.9 - up * SnowSpeed);
        vec3 tint = sky * 0.95 + sun * 0.12;

        for (int i = 0; i < SnowLayers; i++) {

            float radius = 0.8 * pow(1.55, float(i));
            Layer l = LayerAt(f, direction, radius, 0.06 * pow(radius, 0.7), time);

            if (l.t > scene) {

                break;

            }

            float share = 0.1 + 0.85 * sqrt(snow);
            float smear = min(f.speed * Smear, 0.5 * l.width);
            float drawn = 1.0 - smoothstep(0.15, 0.6, l.along / l.width);
            float haze = share * 2.0e-5 / (l.width * l.width);
            float lit = haze;

            if (drawn > 0.01) {

                lit = mix(haze, max(Flake(l, smear, share, time, i + 1), Flake(Layer(l.at + 0.5 * l.width, l.t, l.across, l.along, l.cells, l.width), smear, share * snow, time, i + 40)), drawn);

            }

            lit = min(lit, 1.0) * 0.85;
            light += clear * tint * lit;
            clear *= 1.0 - lit * SnowCover;

        }

    }

    outColor = vec4(Expose(light), clear);

}
