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

// Metres aft for each outward at which air round the hull first feels its edge. Mirrors AeroSystem.
const float ShellSlope = 1.05;

// Light its droplets send on by how it turns: most goes on ahead, a little comes back.
float DropletPhase(float mu) {

    return 0.62 * PlumePhaseHG(mu, 0.72) + 0.38 * PlumePhaseHG(mu, -0.15);

}

// Suction over what the air needs to cloud, to the share of its vapour that condenses.
float Condensed(float suction, float deepest) {

    float past = max(suction - 1.0, 0.0) / max(deepest - 1.0, 0.25);

    return (1.0 - exp(-2.2 * past)) / 0.89;

}

// Pressure round the hull, falling behind the first wave off its edge and brought back by the shock. x runs down the hull, away outward from it.
float ShellSuction(Vapor v, vec3 side, float r, float x) {

    float radius = v.originRadius.w;
    float away = max(r - radius, 0.0);
    float lean = v.look.y;
    float behind = x - away * (ShellSlope + lean) + 0.1 * radius;
    float before = v.suction.z + away * lean - x;

    if (behind <= 0.0 || before <= -v.suction.w) {

        return 0.0;

    }

    float deep = pow(max(r / radius, 1.0), -v.suction.y) * (1.0 + dot(side / max(r, 0.1), v.lee.xyz));

    return v.suction.x * deep * smoothstep(0.0, 0.45 * radius, behind) * smoothstep(-v.suction.w, 0.0, before);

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

float Suction(Vapor v, vec3 rel, float x, out vec3 side, out vec2 across) {

    side = rel - v.axisLength.xyz * x;
    across = vec2(dot(side, v.rightReach.xyz), dot(side, cross(v.axisLength.xyz, v.rightReach.xyz)));

    return int(v.lee.w) == VaporShell ? ShellSuction(v, side, length(side), x) : WakeSuction(v, across, x);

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

    // A shell starts at the hull and widens no faster than its first wave runs out.
    if (shell && !IntersectFrustum(origin, direction, v.originRadius.xyz, axis, radius * (1.0 + 0.35 / ShellSlope), 1.0 / (ShellSlope + v.look.y), -VaporLead(v), v.axisLength.w, inner, outer)) {

        discard;

    }

    from = max(from, inner);
    to = min(to, min(outer, sceneDistance));

    if (to <= from + 1e-3) {

        discard;

    }

    int steps = int(pc.params.x);
    float stride = (to - from) / float(steps);
    float dither = FrameDither(gl_FragCoord.xy, uint(vIndex) * 17u + 3u);

    vec3 key = KeyLightDirection();
    float phase = DropletPhase(dot(direction, key));
    float transmittance = 1.0;
    float reached = 0.0;
    vec3 light = vec3(0.0);

    for (int i = 0; i < steps && transmittance > 0.01; i++) {

        float t = from + (float(i) + dither) * stride;
        vec3 rel = origin + direction * t - v.originRadius.xyz;
        float x = dot(rel, axis);
        vec3 side;
        vec2 across;
        float suction = Suction(v, rel, x, side, across);

        // Even the wettest streak would not cloud over here.
        if (suction < 0.45) {

            continue;

        }

        vec4 broad = Stream(v, across, x, 1.0);

        // The shock trembles as lumps of air pass through it.
        if (shell) {

            suction = min(suction, Suction(v, rel + axis * ((broad.b - 0.47) * 0.5 * radius), x + (broad.b - 0.47) * 0.5 * radius, side, across));

        }

        vec4 fine = Stream(v, across + (broad.gb - 0.47) * 5.0, x, 3.0);
        float lumps = broad.g * 0.55 + fine.g * 0.45 - 0.47;

        suction *= 1.0 + v.torn.x * 2.4 * lumps;

        if (v.torn.y < 1.0) {

            // It comes and goes as the air sheds from one side and the other.
            float burst = textureLod(cloudNoise, vec3(v.look.z * 3.7, 0.31, 0.5 * (x / StreakLength) - v.look.w), 0.0).g;

            suction *= smoothstep(0.56 - 0.42 * v.torn.y, 0.76 - 0.34 * v.torn.y, burst + lumps * 0.7);

        }

        float amount = suction > 1.0 ? Condensed(suction, v.suction.x) : 0.0;

        // Where nothing ends it sharply, dry air stirred in from outside eats it away in shreds.
        if (v.torn.z > 0.0) {

            float whole = 1.0 - smoothstep(0.05, 1.0, x / v.axisLength.w);

            whole *= shell ? 1.0 : exp(-0.9 * dot(across, across) / (radius * radius * (1.0 + 0.02 * x * x / (radius * radius))));
            amount *= mix(1.0, smoothstep(0.30, 0.75, whole + lumps * 3.2), v.torn.z);

        }

        if (amount < 0.01) {

            continue;

        }

        float extinction = v.look.x * amount * mix(1.0, 0.45 + 1.4 * smoothstep(0.32, 0.62, fine.g), 0.75 * v.torn.x);

        // How much of it lies towards the sun, by its shape alone.
        vec3 dummySide;
        vec2 dummyAcross;
        vec3 sunward = rel + key * (0.35 * radius);
        float beside = Condensed(Suction(v, sunward, dot(sunward, axis), dummySide, dummyAcross), v.suction.x);
        float shade = v.look.x * (0.5 * amount + beside) * 0.4 * radius;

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
