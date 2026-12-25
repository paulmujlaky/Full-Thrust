#version 450

#include "common.glsl"
#include "plume_common.glsl"
#include "vapor_common.glsl"

layout(location = 0) flat in int vIndex;
layout(location = 1) flat in vec3 vSun;
layout(location = 2) flat in vec3 vAmbient;
layout(location = 3) flat in vec3 vGlow;
layout(location = 4) flat in vec3 vClear;
layout(location = 5) flat in vec3 vHaze;

layout(push_constant) uniform Push {

    // x steps of the march.
    vec4 params;

} pc;

layout(location = 0) out vec4 outColor;

// Light its droplets send on by how it turns: most goes on ahead, a little comes back.
float DropletPhase(float mu) {

    return 0.62 * PlumePhaseHG(mu, 0.72) + 0.38 * PlumePhaseHG(mu, -0.15);

}

// Suction over what the air needs to cloud, to the share of its vapour that condenses.
float Condensed(float suction, float deepest) {

    float past = max(suction - 1.0, 0.0) / max(deepest - 1.0, 0.25);

    return (1.0 - exp(-2.2 * past)) / 0.89;

}

// What droplets have had to grow in by a place along the air: metres since it first clouded over, each by how far the pressure there is past that, less those since it came back. The pressure falls to deep over fall, is least where run is 0, and comes back over recovery.
float Grown(float deep, float run, float fall, float recovery) {

    // Where on the way down it clouds over: a smoothstep solved for its place.
    float first = 0.5 - sin(asin(1.0 - 2.0 / deep) / 3.0);
    float at = clamp(run / fall + 1.0, first, 1.0);
    vec2 cube = vec2(at * at * at, first * first * first);
    vec2 sum = cube - 0.5 * cube * vec2(at, first);
    float after = max(run, 0.0);

    return max(fall * (deep * (sum.x - sum.y) - (at - first)) + deep * recovery * (1.0 - exp(-after / recovery)) - after, 0.0);

}

// Extinction per metre round the hull, x metres down it: the pressure falls along waves that lean back from where the hull turns away from the air, and a shock brings it back.
float ShellCloud(Vapor v, vec3 rel, float x, float slant, float stride) {

    vec3 axis = v.axisLength.xyz;
    vec3 right = v.rightReach.xyz;
    vec3 side = rel - axis * x;
    float r = max(length(side), 0.01);
    float radius = v.originRadius.w;

    // The hull narrows ahead of here to the point of the nose.
    float narrowed = v.fall.x > 0.0 ? clamp(-x / v.fall.x, 0.0, 1.0) : 0.0;
    float away = max(r - radius * (1.0 - narrowed * narrowed), 0.0);
    float run = x - away * v.fall.w;
    float deep = v.suction.x * pow(1.0 + away / radius, -v.suction.y) * (1.0 + dot(side, v.lee.xyz) / r);

    if (deep <= 1.0 || run <= -v.fall.y) {

        return 0.0;

    }

    vec2 around = vec2(dot(side, right), dot(side, cross(axis, right))) / r;
    vec4 broad = textureLod(cloudNoise, vec3(around * 0.17 + v.look.z, 0.004 * x + v.look.w), 0.0);

    // The shock trembles, and stands a little askew.
    float askew = 0.13 * r * dot(around, vec2(cos(v.look.z * 6.2832), sin(v.look.z * 6.2832)));
    float past = x - v.suction.z - away * v.look.y - askew - (broad.b - 0.47) * 0.6 * radius;

    // No sharper than the steps that cross it.
    float soft = v.suction.w + stride * (abs(slant) + 0.15);

    if (past >= soft) {

        return 0.0;

    }

    // It is seldom whole: gusts and what stands out from the hull upstream break it into arcs.
    deep = 1.0 + (deep - 1.0) * 1.25 * smoothstep(0.56 - 0.42 * v.torn.y, 0.76 - 0.34 * v.torn.y, broad.g);

    if (deep <= 1.001) {

        return 0.0;

    }

    // Streaks finer than the steps of the march would only be grain.
    float blur = max(log2(0.6 * stride / r * float(textureSize(cloudNoise, 0).x)), 0.0);
    float streak = textureLod(cloudNoise, vec3(around * 1.1 + 0.02 * away + v.look.z * 3.0, x / StreakLength - v.look.w), blur).g;
    float grown = v.look.x * Grown(deep, run, v.fall.y, v.fall.z);

    grown *= mix(1.0, 1.7 * smoothstep(0.34, 0.62, streak), v.torn.x);

    // Air that rubs along the skin is warmed by it.
    grown *= mix(0.25, 1.0, smoothstep(0.0, 0.3 * radius, away));

    return v.torn.w * (1.0 - exp(-grown / v.torn.w)) * (1.0 - smoothstep(0.0, soft, past));

}

// Torn off the edges of a part and carried away in lumps.
float WakeSuction(Vapor v, vec2 across, float x) {

    float radius = v.originRadius.w;
    float width = radius * 0.95 + 0.10 * max(x, 0.0);
    vec2 spot = across / vec2(width, width * 0.9);

    // Emptiest where the part itself holds the air back.
    float rim = 1.0 - 0.35 * exp(-3.0 * dot(spot, spot)) * exp(-max(x, 0.0) / (2.0 * radius));

    return v.suction.x * rim * exp(-1.15 * dot(spot, spot)) * smoothstep(-0.5 * radius, 0.35 * radius, x) * (1.0 - smoothstep(0.25, 1.0, x / v.axisLength.w));

}

// Noise that streams past with the air, drawn out along it.
vec4 Stream(Vapor v, vec2 across, float x, float times) {

    return textureLod(cloudNoise, vec3(across * 0.034 + v.look.z, x / StreakLength - v.look.w) * times, 0.0);

}

vec2 Across(Vapor v, vec3 rel) {

    return vec2(dot(rel, v.rightReach.xyz), dot(rel, cross(v.axisLength.xyz, v.rightReach.xyz)));

}

// Extinction per metre behind a part, and in y how much of it lies towards the sun, by its shape alone.
vec2 WakeCloud(Vapor v, vec3 rel, float x, vec3 key) {

    float radius = v.originRadius.w;
    vec2 across = Across(v, rel);
    float suction = WakeSuction(v, across, x);

    // Even the wettest streak would not cloud over here.
    if (suction < 0.45) {

        return vec2(0.0);

    }

    vec4 broad = Stream(v, across, x, 1.0);
    vec4 fine = Stream(v, 1.6 * across + (broad.gb - 0.47) * 5.0, x, 3.0);
    float lumps = broad.g * 0.45 + fine.g * 0.55 - 0.47;

    // It comes and goes as the air sheds from one side and the other.
    float burst = textureLod(cloudNoise, vec3(v.look.z * 3.7, 0.31, 0.5 * (x / StreakLength) - v.look.w), 0.0).g;

    suction *= 1.0 + v.torn.x * 2.4 * lumps;
    suction *= smoothstep(0.56 - 0.42 * v.torn.y, 0.76 - 0.34 * v.torn.y, burst + lumps * 0.7);

    if (suction <= 1.0) {

        return vec2(0.0);

    }

    // Its droplets take a few metres to grow, and nothing ends it sharply: dry air stirred in from outside eats it away in shreds.
    float grown = 1.0 - exp(-max(x, 0.0) / (1.8 * radius));
    float whole = (1.0 - smoothstep(0.05, 1.0, x / v.axisLength.w)) * exp(-1.4 * dot(across, across) / (radius * radius * (1.0 + 0.03 * x * x / (radius * radius))));
    float amount = Condensed(suction, v.suction.x) * grown * smoothstep(0.15, 1.15, whole + lumps * 3.2);

    if (amount < 0.01) {

        return vec2(0.0);

    }

    vec3 sunward = rel + key * (0.35 * radius);
    float beside = Condensed(WakeSuction(v, Across(v, sunward), dot(sunward, v.axisLength.xyz)), v.suction.x);

    return v.look.x * vec2(amount * mix(1.0, 0.45 + 1.4 * smoothstep(0.32, 0.62, fine.g), 0.75 * v.torn.x), (0.5 * amount + beside) * 0.4 * radius);

}

vec4 Compose(Vapor v, vec3 light, float opacity, float distance) {

    float shows = CloudClear(gl_FragCoord.xy, distance);

    return vec4(Expose((light * vClear + vHaze) * opacity) * shows, 1.0 - opacity * shows);

}

// A vortex core is far thinner than a step of a march, but a straight look through a thread has an answer of its own.
void Rope(Vapor v, vec3 origin, vec3 direction, float sceneDistance) {

    vec3 axis = v.axisLength.xyz;
    vec3 offset = origin - v.originRadius.xyz;
    float slant = dot(direction, axis);
    float square = max(1.0 - slant * slant, 1e-3);
    float x = clamp((dot(offset, axis) - slant * dot(offset, direction)) / square, 0.0, v.axisLength.w);

    // It winds round itself, more so further down.
    vec3 right = v.rightReach.xyz;
    vec3 up = cross(axis, right);
    float turn = 6.2832 * (x / 11.0 - v.look.w * 6.0 + v.look.z);
    float sway = 0.10 * v.originRadius.w + 0.018 * x;
    vec4 kink = Stream(v, vec2(v.look.z * 9.0), x, 1.0);
    vec3 center = v.originRadius.xyz + axis * x + (right * cos(turn) + up * sin(turn)) * sway + (right * (kink.r - 0.5) + up * (kink.g - 0.5)) * 0.10 * x;

    float distance = dot(center - origin, direction);

    if (distance <= 0.2 || distance >= sceneDistance) {

        discard;

    }

    float down = x / v.axisLength.w;
    float core = v.originRadius.w * (1.0 + 1.6 * down);
    float pixel = distance * 1.4 / (abs(frame.projection[1][1]) * frame.viewport.y);
    float drawn = max(core, pixel);
    float miss = length(center - origin - direction * distance) / drawn;

    if (miss > 2.6) {

        discard;

    }

    vec4 lumps = Stream(v, vec2(v.look.z * 5.0), x, 4.0);
    float body = smoothstep(0.0, 0.05, down) * (1.0 - smoothstep(0.35, 1.0, down + (lumps.g - 0.5) * 0.7)) * mix(0.35, 1.25, smoothstep(0.3, 0.65, lumps.g));
    float depth = v.look.x * body * core * 1.77 * (core / drawn) * exp(-miss * miss) / sqrt(max(square, 0.04));
    float opacity = 1.0 - exp(-depth);

    if (opacity < 0.002) {

        discard;

    }

    float shadow = PlumeSunShadow(center);
    vec3 light = vSun * shadow * (DropletPhase(dot(direction, KeyLightDirection())) + 0.10 * opacity) + vAmbient + vGlow;

    outColor = Compose(v, light, opacity, distance);

}

void main() {

    Vapor v = vapors.items[vIndex];

    vec2 ndc = gl_FragCoord.xy * frame.viewport.zw * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 direction = normalize(transpose(mat3(frame.view)) * view);
    vec3 origin = frame.cameraPosition.xyz;
    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float sceneDistance = depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30;

    if (int(v.lee.w) == VaporRope) {

        Rope(v, origin, direction, sceneDistance);

        return;

    }

    vec3 axis = v.axisLength.xyz;
    float from;
    float to;

    if (!IntersectFrustum(origin, direction, v.originRadius.xyz, axis, v.rightReach.w, 0.0, -VaporLead(v), v.axisLength.w, from, to)) {

        discard;

    }

    bool shell = int(v.lee.w) == VaporShell;
    float radius = v.originRadius.w;
    float inner = 0.0;
    float outer = 1e30;

    // Round a hull it widens no faster than the first wave runs out.
    if (shell && !IntersectFrustum(origin, direction, v.originRadius.xyz, axis, radius + VaporLead(v) / v.fall.w, 1.0 / v.fall.w, -VaporLead(v), v.axisLength.w, inner, outer)) {

        discard;

    }

    from = max(from, inner);
    to = min(to, min(outer, sceneDistance));

    if (to <= from + 1e-3) {

        discard;

    }

    int steps = int(pc.params.x);
    float stride = (to - from) / float(steps);
    float dither = FrameDither(gl_FragCoord.xy, uint(frame.outputSize.w) * 64u + uint(vIndex));

    vec3 key = KeyLightDirection();
    float phase = DropletPhase(dot(direction, key));
    float transmittance = 1.0;
    float reached = 0.0;
    vec3 light = vec3(0.0);

    for (int i = 0; i < steps && transmittance > 0.01; i++) {

        float t = from + (float(i) + dither) * stride;
        vec3 rel = origin + direction * t - v.originRadius.xyz;
        float x = dot(rel, axis);
        float extinction;
        float shade;

        if (shell) {

            extinction = ShellCloud(v, rel, x, dot(direction, axis), stride);
            shade = 0.5 * extinction * radius;

        } else {

            vec2 cloud = WakeCloud(v, rel, x, key);

            extinction = cloud.x;
            shade = cloud.y;

        }

        if (extinction < 1e-4) {

            continue;

        }

        float shadow = PlumeSunShadow(origin + direction * t);

        // Light that has been scattered many times lights the thick of it from within.
        float thick = 1.0 - exp(-0.8 * extinction * radius);
        vec3 sent = vSun * shadow * (phase * exp(-shade) + 0.19 * thick * exp(-0.28 * shade)) + vAmbient * (0.55 + 0.45 * exp(-0.5 * shade)) + vGlow;
        float clear = exp(-extinction * stride);

        light += sent * (transmittance * (1.0 - clear));
        reached += t * transmittance * (1.0 - clear);
        transmittance *= clear;

    }

    float opacity = 1.0 - transmittance;

    if (opacity < 0.002) {

        discard;

    }

    outColor = Compose(v, light / opacity, opacity, reached / opacity);

}
