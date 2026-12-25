#version 450

#include "common.glsl"
#include "plume_common.glsl"
#include "pad_cloud_common.glsl"

layout(set = 1, binding = 2) uniform sampler3D smokeMap;
layout(set = 1, binding = 7) uniform sampler3D shadeMap;

layout(location = 0) out vec2 vCorner;
layout(location = 1) flat out vec4 vLook;
layout(location = 2) flat out vec3 vLight;
layout(location = 3) flat out vec3 vHaze;

const float Gravity = 9.8;

// Share of its speed through the air a gout of water loses in a second.
const float Drag = 0.28;

const float LongestLife = 5.6;

vec4 Hash(uvec2 seed) {

    uvec4 v = uvec4(seed, seed.x ^ 0x9e3779b9u, seed.y + 0x7f4a7c15u) * 1664525u + 1013904223u;

    v += v.yzxy * v.wxyz;
    v ^= v >> 16u;
    v += v.yzxy * v.wxyz;

    return vec4(v & 0xffffffu) / 16777216.0;

}

void Hide() {

    gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
    vCorner = vec2(0.0);
    vLook = vec4(0.0);
    vLight = vec3(0.0);
    vHaze = vec3(0.0);

}

// One gout of deluge water: where it is follows from when it was thrown, so nothing about it has to be kept.
void main() {

    uint index = uint(gl_InstanceIndex);
    vec4 fixedHash = Hash(uvec2(index, 77u));
    float life = LongestLife * mix(0.6, 1.0, fixedHash.x);
    float turns = pad.center.w / life + fixedHash.y;
    float age = fract(turns) * life;
    vec4 a = Hash(uvec2(index, uint(floor(turns))));
    vec4 b = Hash(uvec2(index + 40961u, uint(floor(turns))));

    bool deck = index % 5u >= 3u;
    vec2 flows = PadFlow(age);
    float flow = deck ? flows.y : flows.x;

    // Fewer gouts from a system that is still filling, not fainter ones.
    if (flow < 0.02 || b.w > flow * 1.2) {

        Hide();

        return;

    }

    vec3 start;
    vec3 speed;

    if (deck) {

        float angle = a.x * 2.0 * PI;
        vec2 away = vec2(cos(angle), sin(angle));

        // Some only runs over the edge.
        bool runs = b.z < 0.3;
        float rise = radians(runs ? mix(0.0, 18.0, a.z) : mix(30.0, 50.0, a.z));

        start = vec3(away * (runs ? mix(9.0, 11.5, a.y) : mix(7.0, 10.0, a.y)), pad.state.y + 0.3).xzy;
        speed = vec3(away * cos(rise), sin(rise)).xzy * (runs ? mix(3.0, 8.0, a.w) : mix(15.0, 20.0, a.w));

    } else {

        float side = b.x < 0.5 ? -1.0 : 1.0;
        float rise = radians(mix(32.0, 52.0, a.z));

        start = vec3((a.x * 2.0 - 1.0) * (pad.trench.x - 1.2), mix(4.5, 11.0, b.y), side * (pad.trench.z + mix(-2.0, 5.0, a.y)));
        speed = vec3((b.z - 0.5) * 0.45, sin(rise), side * cos(rise)) * mix(25.0, 32.0, pow(a.w, 0.7));

    }

    speed *= sqrt(flow);

    float kept = exp(-Drag * age);
    float carried = (1.0 - kept) / Drag;
    vec3 fall = vec3(pad.wind.x, -Gravity / Drag, pad.wind.z);
    vec3 place = start + (speed - fall) * carried + fall * age;
    vec3 moving = (speed - fall) * kept + fall;

    vec3 center = PadWorld(place);
    vec3 eye = frame.cameraPosition.xyz;
    vec3 toEye = eye - center;
    float range = length(toEye);

    if (place.y < 0.0 || range < 1.0 || range > 6000.0) {

        Hide();

        return;

    }

    // What of it shows through the smoke between here and the eye.
    vec3 way = QuaternionRotate(vec4(-pad.turn.xyz, pad.turn.w), toEye / range);
    float reach = min(range, 90.0);
    float hidden = 0.0;

    for (int i = 0; i < 6; i++) {

        vec3 uvw = PadUvw(place + way * (reach * (float(i) + 0.7) / 6.0));

        hidden += PadHeld(textureLod(smokeMap, uvw, 0.0).r) * float(all(greaterThan(uvw, vec3(0.0))) && all(lessThan(uvw, vec3(1.0))));

    }

    float shows = exp(-0.045 * hidden * reach / 6.0) * (1.0 - smoothstep(0.1, 0.6, pad.step.z));
    float radius = mix(0.35, 0.95, fixedHash.z) + age * mix(0.30, 0.70, fixedHash.w);
    float opacity = shows * smoothstep(0.0, 0.15, age) * smoothstep(1.0, 0.45, age / life) * mix(0.9, 0.5, age / life) * smoothstep(3.0, 14.0, range);

    if (opacity < 0.01) {

        Hide();

        return;

    }

    vec3 forward = toEye / range;
    vec3 run = QuaternionRotate(pad.turn, moving);
    vec3 across = run - forward * dot(run, forward);
    float seen = length(across);
    vec3 along = seen > 0.1 ? across / seen : frame.ambientUp.xyz;
    vec3 side = cross(forward, along);
    vec2 corner = vec2((gl_VertexIndex & 1) * 2 - 1, (gl_VertexIndex & 2) - 1);

    gl_Position = frame.viewProjection * vec4(center + (along * corner.x * (1.0 + 0.10 * seen) + side * corner.y) * radius, 1.0);

    vec4 shade = textureLod(shadeMap, PadUvw(place), 0.0);
    vec3 toSun = KeyLightDirection();
    vec3 sunlight = KeyIlluminanceAt(center) * (CloudShadow(center) * shade.r * PlumeSunShadow(center)) * (0.95 + 2.2 * PlumePhaseHG(-dot(forward, toSun), 0.7));
    vec3 skylight = 0.5 * (AmbientIrradiance(center, frame.ambientUp.xyz) + AmbientIrradiance(center, -frame.ambientUp.xyz)) * shade.g;
    vec3 light = (sunlight + skylight) * (0.92 / PI);

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 toLight = frame.lightPositions[i].xyz - center;
        float soft = max(frame.lightPositions[i].w, 2.0);

        light += frame.lightIntensities[i].rgb * (0.5 / PI) / (dot(toLight, toLight) + soft * soft);

    }

    vec4 clip = frame.viewProjection * vec4(center, 1.0);
    vec2 seenAt = clamp(clip.xy / max(clip.w, 1e-3) * 0.5 + 0.5, 0.0, 1.0) * frame.viewport.xy;

    vCorner = corner;
    vLook = vec4(a.x * 9.0 + fixedHash.z, age, opacity * CloudClear(seenAt, range), radius);
    vLight = light * ApplyAerialPerspective(vec3(1.0), center, seenAt, 0.0);
    vHaze = ApplyAerialPerspective(vec3(0.0), center, seenAt, 1.0);

}
