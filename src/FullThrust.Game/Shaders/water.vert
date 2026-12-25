#version 450

#include "common.glsl"
#include "plume_common.glsl"
#include "water_common.glsl"

layout(location = 0) out vec3 vWorld;

// x metres across the sheet, y second it left the nozzle, z seconds since, w seed; for a drop, xy where on its card.
layout(location = 1) out vec4 vAt;

// x opacity, y 1 for a sheet that runs along the trench or how much longer than wide a clot is, z how hard exhaust tears at it.
layout(location = 2) out vec3 vCover;
layout(location = 3) out vec3 vSun;
layout(location = 4) out vec3 vAround;
layout(location = 5) flat out float vKind;

// Mirror WaterRenderer.
const int Across = 8;
const int Along = 30;
const int Layers = 3;
const int DropsPerJet = 190;

const float Gravity = 9.81;
const float Drag = 0.17;

// Metres along the trench's bed at which its ramp starts, and that water gets up it.
const float ClimbStart = 22.0;
const float LongestClimb = 27.0;

// Metres from the pad's middle to the edge of the mount.
const float MountEdge = 10.6;

const vec2 Corners[6] = vec2[](vec2(0.0, 0.0), vec2(1.0, 0.0), vec2(1.0, 1.0), vec2(0.0, 0.0), vec2(1.0, 1.0), vec2(0.0, 1.0));

vec4 Hash(uint n) {

    uvec4 v = uvec4(n, n ^ 0x9E3779B9u, n * 31u + 7u, n * 131u + 77u) * 1664525u + 1013904223u;

    v.x += v.y * v.w;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v.w += v.y * v.z;
    v ^= v >> 16u;
    v.x += v.y * v.w;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v.w += v.y * v.z;

    return vec4(v & 0xFFFFu) / 65535.0;

}

// Pressure at the nozzles, and w that of the exhaust, a while ago.
vec4 Before(float age) {

    float at = clamp((age - water.state.y) / WaterSample, 0.0, float(WaterSamples - 1) - 0.001);

    return mix(water.history[int(at)], water.history[int(at) + 1], fract(at));

}

// Where the trench's water is after running so many metres along the bed from the ridge.
vec2 AlongBed(float run) {

    for (int i = 1; i < BedKnots; i++) {

        if (run < water.bed[i].z) {

            return mix(water.bed[i - 1].xy, water.bed[i].xy, (run - water.bed[i - 1].z) / max(water.bed[i].z - water.bed[i - 1].z, 1e-3));

        }

    }

    return water.bed[BedKnots - 1].xy + vec2(run - water.bed[BedKnots - 1].z, 0.0);

}

float RunAt(float along) {

    for (int i = 1; i < BedKnots; i++) {

        if (along < water.bed[i].x) {

            return mix(water.bed[i - 1].z, water.bed[i].z, (along - water.bed[i - 1].x) / max(water.bed[i].x - water.bed[i - 1].x, 1e-3));

        }

    }

    return water.bed[BedKnots - 1].z;

}

// Water thrown into the air: `across` from -1 to 1 along the nozzle, `level` how much flatter it is thrown than the rest.
vec3 Thrown(WaterJet jet, float across, float level, float age, float pressure, float blast, vec3 stray) {

    float left = water.center.w - age;
    float seed = jet.feed.y;
    vec3 speed = jet.speed.xyz;
    vec3 away = normalize(vec3(speed.x, 0.0, speed.z) + vec3(1e-4, 0.0, 0.0));
    vec3 side = vec3(-away.z, 0.0, away.x);
    float waver = 1.0 + 0.07 * sin(left * 7.3 + seed * 40.0 + across * 2.1) + 0.05 * sin(left * 17.9 + seed * 13.0 - across * 3.7);

    speed *= mix(0.30, 1.0, sqrt(pressure)) * waver;
    speed *= vec3(1.0 + 0.17 * level, 1.0 - 0.17 * level, 1.0 + 0.17 * level);
    speed += side * (across * (1.4 + 0.5 * level)) + stray;

    float held = (1.0 - exp(-Drag * age)) / Drag;
    vec3 p = jet.place.xyz + side * (across * jet.place.w) + speed * held + water.wind.xyz * (age - held);

    p.y -= Gravity * (age - held) / Drag;

    // Exhaust spilling over the deck sweeps it outwards.
    vec3 outward = normalize(vec3(p.x, 0.0, p.z) + vec3(1e-3, 0.0, 0.0));

    return p + (outward * 24.0 - vec3(0.0, 3.0, 0.0)) * (blast * age * age);

}

// Water running down the bucket and up the ramp.
vec3 Running(WaterJet jet, float across, float level, float age, float pressure, float rise) {

    float side = jet.speed.z < 0.0 ? -1.0 : 1.0;
    float run = RunAt(abs(jet.place.z)) + abs(jet.speed.z) * mix(0.5, 1.0, sqrt(pressure)) * (1.0 + 0.10 * level) * age + 2.2 * age * age;

    // It slows as it climbs.
    run = run < ClimbStart ? run : ClimbStart + LongestClimb * (1.0 - exp(-(run - ClimbStart) / LongestClimb));

    vec2 bed = AlongBed(run);

    return vec3(across * jet.place.w, bed.y + rise, side * bed.x);

}

void Light(vec3 world, float broken) {

    vec3 toLight = KeyLightDirection();
    vec3 heading = normalize(world - frame.cameraPosition.xyz);

    vSun = KeyIlluminanceAt(world) * CloudShadow(world) * PlumeSunShadow(world) * (1.0 + PlumePhaseHG(dot(heading, toLight), 0.6) * mix(2.4, 1.4, broken));
    vAround = 0.5 * (AmbientIrradiance(world, frame.ambientUp.xyz) + AmbientIrradiance(world, -frame.ambientUp.xyz));

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 offset = frame.lightPositions[i].xyz - world;
        float soft = max(frame.lightPositions[i].w, 4.0);

        vAround += frame.lightIntensities[i].rgb / (dot(offset, offset) + soft * soft) * 0.35;

    }

}

void Hide() {

    gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
    vWorld = vec3(0.0);
    vAt = vec4(0.0);
    vCover = vec3(0.0);
    vSun = vec3(0.0);
    vAround = vec3(0.0);
    vKind = 0.0;

}

// Those behind the exhaust are drawn before it, the rest after; what runs in the trench lies under it all.
bool Skipped(WaterJet jet, vec3 eye) {

    bool before = jet.speed.w == ShapeFan && dot(jet.place.xz, eye.xz) > 0.0;

    return before != (pc.params.y > 0.5);

}

void Sheet(vec3 eye) {

    WaterJet jet = water.jets[gl_InstanceIndex / Layers];
    float level = float(gl_InstanceIndex % Layers);

    if (Skipped(jet, eye) || jet.speed.w == ShapeSpray) {

        Hide();

        return;

    }

    int quad = gl_VertexIndex / 6;
    vec2 corner = Corners[gl_VertexIndex % 6];
    float across = (float(quad % Across) + corner.x) / float(Across) * 2.0 - 1.0;
    float along = (float(quad / Across) + corner.y) / float(Along);
    bool runs = jet.speed.w == ShapeRun;

    float age = pow(along, 1.25) * (runs ? 2.9 : 3.9);
    vec4 past = Before(age);
    float pressure = clamp(past[int(jet.feed.x)], 0.0, 1.0);
    float left = water.center.w - age;
    vec3 p;
    float cover;

    if (runs) {

        // Lumps of it stand off the bed as it tears along.
        float lump = textureLod(cloudNoise, vec3(across * 0.55, left * 0.75, jet.feed.y * 7.0 + level * 0.31), 0.0).g;

        p = Running(jet, across, level, age, pressure, 0.12 + (0.25 + 0.7 * lump) * smoothstep(0.0, 0.5, age) * (0.4 + 0.35 * level) * pressure);
        cover = smoothstep(0.0, 0.25, pressure) * (1.0 - smoothstep(0.55, 1.0, along)) * (1.0 - min(water.state.x * 1.6, 1.0));

    } else {

        p = Thrown(jet, across, level, age, pressure, past.w, vec3(0.0));
        cover = smoothstep(0.02, 0.35, pressure) * exp(-past.w * age * 6.5) * smoothstep(0.0, 1.2, p.y - water.state.z) * (1.0 - smoothstep(0.92, 1.0, abs(across)) * 0.7);

    }

    vWorld = water.center.xyz + QuaternionRotate(water.turn, p);
    vAt = vec4(across * jet.place.w * (1.0 + 0.35 * age), left, age, jet.feed.y + level * 0.37);
    vCover = vec3(cover, runs ? 1.0 : 0.0, past.w);
    vKind = KindSheet;

    Light(vWorld, 0.0);

    gl_Position = frame.viewProjection * vec4(vWorld, 1.0);

}

void Drop(vec3 eye) {

    WaterJet jet = water.jets[gl_InstanceIndex / DropsPerJet];

    if (Skipped(jet, eye)) {

        Hide();

        return;

    }

    vec4 own = Hash(uint(gl_InstanceIndex) * 2654435u + 11u);
    float shape = jet.speed.w;
    float life = shape == ShapeFan ? 4.1 : shape == ShapeRun ? 2.4 : 0.9;
    float turns = water.center.w / life + own.x;
    float round = floor(turns);
    float age = (turns - round) * life;
    vec4 toss = Hash(uint(gl_InstanceIndex) * 7919u + uint(int(round)) * 104729u);
    vec4 more = Hash(uint(gl_InstanceIndex) * 15485u + uint(int(round)) * 32452843u + 5u);
    vec4 past = Before(age);
    float pressure = clamp(past[int(jet.feed.x)], 0.0, 1.0);

    if (toss.w > pressure * 1.05 || (shape == ShapeRun && own.y > 0.55)) {

        Hide();

        return;

    }

    float across = toss.x * 2.0 - 1.0;
    float level = toss.y * 2.6 - 0.2;
    vec3 stray = (vec3(toss.z, more.x, more.y) - 0.5) * (shape == ShapeSpray ? 5.0 : 3.4);
    float hop = shape == ShapeRun ? 6.0 * more.z : 0.0;
    vec3 p;
    vec3 q;

    if (shape == ShapeRun) {

        p = Running(jet, across, level, age, pressure, 0.3 + max(hop * age - 4.0 * age * age, 0.0));
        q = Running(jet, across, level, age + 0.04, pressure, 0.3 + max(hop * (age + 0.04) - 4.0 * (age + 0.04) * (age + 0.04), 0.0));

    } else {

        p = Thrown(jet, across, level, age, pressure, past.w, stray);
        q = Thrown(jet, across, level, age + 0.04, pressure, past.w, stray);

    }

    // It breaks up as it goes, so there is little of it loose at first.
    float loose = smoothstep(0.05, 0.9, age) * exp(-past.w * age * 5.0);
    bool clump = more.w < 0.42 && shape != ShapeSpray;
    float width = clump ? mix(0.22, 0.75, toss.z) * (0.7 + 0.35 * age) : mix(0.03, 0.09, more.z);
    float stretch = clump ? 2.2 + 1.6 * more.y : 0.0;
    float opacity = (clump ? 0.42 : 0.75) * loose;

    vKind = clump ? KindClump : KindDrop;

    float deep = water.state.z - p.y;

    if (shape == ShapeFan && deep > 0.0 && max(abs(p.x), abs(p.z)) > MountEdge) {

        // Where it lands it bursts into a low skirt of spray.
        float since = deep / max((p.y - q.y) / 0.04, 4.0);

        if (since > 0.9) {

            Hide();

            return;

        }

        float landed = 1.0 - exp(-3.0 * since);

        p.xz *= 1.0 + 0.16 * landed;
        p.y = water.state.z + 0.3 + (0.6 + 2.2 * more.y) * landed - 1.4 * since * since;
        q = p + vec3(p.x, 0.0, p.z) * 0.01;
        width = 0.5 + 3.0 * landed * (0.6 + 0.8 * more.x);
        stretch = 1.5;
        opacity = 0.17 * smoothstep(0.9, 0.2, since) * exp(-past.w * 4.0);
        vKind = KindSplash;

    }

    vec3 world = water.center.xyz + QuaternionRotate(water.turn, p);
    vec3 onward = QuaternionRotate(water.turn, q - p);
    vec3 toEye = frame.cameraPosition.xyz - world;
    float range = max(length(toEye), 0.1);
    vec3 way = normalize(onward + vec3(1e-5));
    vec3 across3 = normalize(cross(way, toEye / range) + vec3(1e-5));

    // One finer than a pixel keeps a pixel's width and gives up opacity instead, or it would flicker.
    float pixel = range * 2.0 / (abs(frame.projection[1][1]) * frame.viewport.y);
    float drawn = max(width, pixel * 0.55);
    float reach = max(stretch > 0.0 ? width * stretch : length(onward) * 0.8, drawn);
    vec2 corner = Corners[gl_VertexIndex % 6] * 2.0 - 1.0;

    opacity *= min(width / drawn, 1.0) * smoothstep(0.4, 2.0, range / width);

    vWorld = world + across3 * (corner.x * drawn) + way * (corner.y * reach);
    vAt = vec4(corner, own.z * 19.0 + round * 0.37, age);
    vCover = vec3(opacity, stretch, past.w);

    Light(world, 1.0);

    gl_Position = frame.viewProjection * vec4(vWorld, 1.0);

}

void main() {

    vec3 eye = QuaternionRotate(vec4(-water.turn.xyz, water.turn.w), frame.cameraPosition.xyz - water.center.xyz);

    if (pc.params.x > 0.5) {

        Drop(eye);

    } else {

        Sheet(eye);

    }

}
