#version 450

#include "common.glsl"
#include "plume_common.glsl"
#include "blaze_common.glsl"
#include "blast_fire.glsl"

layout(location = 0) flat in int vBlaze;
layout(location = 1) flat in vec4 vBound;
layout(location = 2) flat in vec3 vSun;
layout(location = 3) flat in vec3 vSky;
layout(location = 4) flat in vec3 vClear;
layout(location = 5) flat in vec3 vHaze;

layout(location = 0) out vec4 outColor;

const int StepLimit = 110;

// In widths of the fire: a step through clear air, and one through what burns.
const float Leap = 0.20;
const float Stride = 0.055;

// One octave of folds, only as fine as a pixel can show.
vec4 Fold(vec3 q, float width) {

    return textureLod(cloudNoise, q, max(log2(width * float(textureSize(cloudNoise, 0).x)), 0.0)) - 0.47;

}

// Density over the width of the fire in x, and its heat in y; grain is a pixel in the same widths.
vec2 Burn(Blaze blaze, vec3 p, float grain, bool fine) {

    float wide = blaze.place.w;
    float age = blaze.look.w;
    float seed = blaze.more.y;
    vec3 q = (p - blaze.place.xyz) / wide;

    if (blaze.more.x == Ball) {

        float gone = clamp(age / blaze.more.w, 0.0, 4.0);
        float r = length(q);
        vec4 broad = textureLod(cloudNoise, q * 0.21 / (1.0 + 0.35 * gone) + seed + vec3(0.0, -0.03 * age, 0.0), 0.0) - 0.47;
        float fold = broad.g * 1.1;

        if (fine) {

            vec4 lesser = Fold(q * 0.62 + broad.gba * 0.2 + seed, grain * 0.62);
            vec4 least = Fold(q * 1.7 + lesser.gba * 0.15 - seed, grain * 1.7);

            fold += lesser.g * 0.75 + least.g * 0.42 + Fold(q * 4.6 + least.gba * 0.12, grain * 4.6).g * 0.24;

        }

        float body = smoothstep(0.0, 0.22, 0.86 - r + fold * 1.1) * exp(-0.55 * gone);

        return vec2(body, clamp(blaze.look.x * exp(-1.4 * gone) * (1.15 - 0.9 * fold - 0.45 * r), 0.0, 1.2));

    }

    float down = dot(q, blaze.axis.xyz);
    float reach = blaze.axis.w / wide;
    float along = down / reach;

    // Nothing of it reaches far up behind its foot, however long it is.
    if (down < -0.15 || along > 1.0) {

        return vec2(0.0);

    }

    vec3 off = q - blaze.axis.xyz * down;
    float r = length(off);

    if (blaze.more.x == Jet) {

        // Straight out of the hole, and torn into tongues farther on.
        vec3 rush = off * 0.35 + vec3(0.0, down * 0.10 - age * 3.1, 0.0) + seed;
        vec4 torn = Fold(rush, grain * 0.35);

        torn.g += fine ? Fold(rush * 3.4 + torn.gba * 0.2, grain * 1.2).g * 0.5 : 0.0;

        float width = 0.25 + 1.3 * along;
        float body = smoothstep(width, width * 0.35, r + torn.g * 0.8 * along * width * 2.0) * smoothstep(1.0, 0.55, along);

        return vec2(body * mix(1.4, 0.35, along), clamp(blaze.look.x * (1.2 - 0.75 * along - 0.2 * r / width), 0.0, 1.2));

    }

    float width = 0.75 + (Spread - 0.75) * sqrt(max(along, 0.0)) * mix(1.0, 0.7, blaze.more.w);

    if (r > max(1.9 * width, 1.7)) {

        return vec2(0.0);

    }

    // Flames lick up from the foot, close in, and hand over to smoke that widens as it goes; a slipstream combs them into streaks.
    float swept = blaze.more.w;
    float rush = 1.6 / sqrt(wide) * (1.0 + 5.0 * swept);
    vec3 flow = off + blaze.axis.xyz * (down * mix(0.55, 0.20, swept) - age * rush);
    vec4 tongue = Fold(flow * 0.32 + seed, grain * 0.32);
    float ragged = tongue.g * 1.2;

    if (fine && r < max(width, 0.95) + max(ragged, 0.0) * width + 0.6) {

        vec4 lick = Fold(flow * 0.95 + tongue.gba * 0.2 + seed, grain * 0.95);
        vec4 wisp = Fold(flow * 2.6 + lick.gba * 0.16 - seed, grain * 2.6);

        ragged += lick.g * 0.75 + wisp.g * 0.42 + Fold(flow * 6.8 + wisp.gba * 0.12, grain * 6.8).g * 0.22;

    }

    float flameHeight = (1.1 + 1.6 * blaze.look.x) * (1.0 + 1.4 * swept);
    float up = down / flameHeight;
    float flame = smoothstep(-0.15, 0.10, down) * smoothstep(0.0, 0.25, 0.95 - 0.75 * up - r + ragged * (0.5 + 0.9 * up)) * smoothstep(1.35, 0.75, up + ragged * 0.6) * blaze.look.x;
    float smoke = smoothstep(0.0, 0.45, 1.0 - r / width + ragged * 1.0) * smoothstep(1.0, 0.35 * (1.0 - swept), along) * smoothstep(0.2, 1.4, down * mix(1.0, 0.45, swept)) * mix(0.75, 0.25, sqrt(max(along, 0.0))) * mix(1.0, 0.55, swept);

    return vec2(max(flame * 0.8, smoke * (0.35 + 0.65 * blaze.look.x)), clamp(flame * (1.05 - 0.55 * up + 0.8 * ragged), 0.0, 1.2));

}

void main() {

    Blaze blaze = blazes.items[vBlaze];
    vec2 ndc = gl_FragCoord.xy * frame.viewport.zw * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 heading = normalize(transpose(mat3(frame.view)) * view);
    vec3 eye = frame.cameraPosition.xyz;
    vec3 offset = eye - vBound.xyz;
    float b = dot(offset, heading);
    float hit = b * b - dot(offset, offset) + vBound.w * vBound.w;

    if (hit <= 0.0) {

        discard;

    }

    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float enter = max(-b - sqrt(hit), 0.0);
    float leave = min(-b + sqrt(hit), depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30);

    if (blaze.more.x != Ball) {

        // Only as far as the ray stays near its axis, or a tall fire would get no more than a step or two.
        vec3 from = eye - blaze.place.xyz;
        vec3 flatWay = heading - blaze.axis.xyz * dot(heading, blaze.axis.xyz);
        vec3 flatFrom = from - blaze.axis.xyz * dot(from, blaze.axis.xyz);
        float a = max(dot(flatWay, flatWay), 1e-5);
        float half_b = dot(flatWay, flatFrom);
        float wide = blaze.place.w * (Spread + 0.4);
        float within = half_b * half_b - a * (dot(flatFrom, flatFrom) - wide * wide);

        if (within <= 0.0) {

            discard;

        }

        enter = max(enter, (-half_b - sqrt(within)) / a);
        leave = min(leave, (-half_b + sqrt(within)) / a);

    }

    if (leave <= enter) {

        discard;

    }

    float wide = blaze.place.w;
    float texel = 0.7 / (abs(frame.projection[1][1]) * frame.viewport.y);
    float dither = FrameDither(gl_FragCoord.xy);
    float t = enter + Leap * wide * dither;
    float combed = 0.0;
    bool close = false;
    vec3 light = vec3(0.0);
    float left = 1.0;
    vec3 toSun = KeyLightDirection();
    float forward = 0.8 + 1.1 * PlumePhaseHG(dot(heading, toSun), 0.5);
    float thick = (blaze.more.x == Jet ? 1.6 : 3.4) / blaze.place.w * mix(1.0, 0.35, blaze.look.z);
    vec3 albedo = BlastSmoke(blaze.look.y, blaze.look.z, vec4(0.0), 0.0);

    for (int i = 0; i < StepLimit && t < leave && left > 0.02; i++) {

        vec3 p = eye + heading * t;
        float grain = texel * t / wide;
        float pace = max(Stride * (1.0 + 0.02 * float(i)), 1.5 * grain) * wide;
        vec2 burn = Burn(blaze, p, grain, true);

        if (burn.x < 0.003) {

            close = close && t < combed;
            t += close ? pace * 1.3 : max(Leap * wide, pace);

            continue;

        }

        // Back to where it began, once.
        if (!close && pace < Leap * wide && t > enter + Leap * wide) {

            close = true;
            combed = t;
            t -= (Leap - Stride * dither) * wide;

            continue;

        }

        close = true;

        float ahead = Burn(blaze, p + toSun * wide * 0.4, grain, false).x;
        float through = exp(-burn.x * thick * pace);
        vec3 lit = albedo / PI * (vSun * forward * exp(-1.6 * ahead) + vSky) + BlastFire(burn.y, blaze.look.z) * (blaze.more.x == Jet ? 3.0 : 1.0);

        // The fire at its foot shows on the smoke above it.
        lit += albedo * vec3(1.0, 0.42, 0.12) * (2.0e3 * blaze.look.x * exp(-0.6 * length(p - blaze.place.xyz) / blaze.place.w));
        light += lit * (left * (1.0 - through));
        left *= through;
        t += pace;

    }

    float shows = blaze.more.z;
    float cover = (1.0 - left) * shows;

    if (cover < 0.002) {

        discard;

    }

    outColor = vec4(Expose(light * shows * vClear + vHaze * cover), 1.0 - cover);

}
