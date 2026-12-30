#version 450

#include "common.glsl"
#include "pad_cloud_common.glsl"

layout(set = 1, binding = 2) uniform sampler3D smokeMap;
layout(set = 1, binding = 7) uniform sampler3D shadeMap;

layout(push_constant) uniform Push {

    // x jets thrown out of each end of the trench, y sheets thrown off each side of the deck.
    vec4 params;

} pc;

layout(location = 0) out vec3 vWorld;
layout(location = 1) out vec3 vNormal;

// Where in the water it is, in metres as it left the nozzles, which holds as it flies.
layout(location = 2) out vec3 vWater;

// x share of its flight behind it, y how near the side of its sheet, z what of it shows, w 1 in a round jet.
layout(location = 3) out vec4 vFlight;

// Shares of sunlight and skylight, and how hard the water ran as it left.
layout(location = 4) out vec3 vShade;
layout(location = 5) out vec3 vGlow;

// Must match PadCloudRenderer.SheetAcross and SheetAlong.
const int Across = 36;
const int Along = 44;

const float Gravity = 9.8;

// Share of its speed through the air the water loses in a second.
const float Drag = 0.22;

const float Life = 4.8;

const ivec2 Corners[6] = ivec2[](ivec2(0, 0), ivec2(1, 0), ivec2(1, 1), ivec2(0, 0), ivec2(1, 1), ivec2(0, 1));

struct Sheet {

    bool deck;

    // From 0 for the lowest of its kind to 1 for the highest, and which end of the trench or side of the deck it leaves.
    float place;
    float side;
    float seed;

};

// Where water is that left the nozzles so long ago, at a share of the way across a sheet or about a jet.
vec3 Flown(Sheet sheet, float across, float age, out vec3 water) {

    float born = pad.center.w - age;
    vec2 flows = PadFlow(age);
    vec3 start;
    vec3 speed;

    if (sheet.deck) {

        float x = across * 2.0 - 1.0;
        float angle = x * PadDeckFan + atan(PadDeckWay.y, PadDeckWay.x) + (sheet.side < 0.0 ? PI : 0.0);
        vec2 away = vec2(cos(angle), sin(angle));
        vec4 uneven = textureLod(cloudNoise, vec3(away * 0.22, born * 0.24 + sheet.seed).xzy, 1.0) - 0.47;
        float rise = radians(mix(22.0, 50.0, sheet.place) + 22.0 * uneven.g);

        start = vec3(away.x * 8.6, pad.state.y + 0.3, away.y * 8.6);
        speed = vec3(away.x * cos(rise), sin(rise), away.y * cos(rise)) * (mix(18.0, 21.0, sheet.place) * (1.0 - 0.25 * x * x) * (1.0 + 0.55 * uneven.b) * sqrt(flows.y));
        water = vec3(away.x * 9.0, born * 17.0, away.y * 9.0 + sheet.seed * 41.0);

    } else {

        // Each jet is round and has its own aim, bursts as it flies, and so crosses those beside it.
        vec4 aim = fract(vec4(0.618, 0.755, 0.570, 0.819) * (sheet.seed * 61.0 + 1.0));
        float turn = across * 2.0 * PI;
        vec2 about = vec2(cos(turn), sin(turn));
        vec4 uneven = textureLod(cloudNoise, vec3(about * 0.09, born * 0.30) + sheet.seed * 1.7, 1.0) - 0.47;
        vec4 pulse = textureLod(cloudNoise, vec3(sheet.seed, born * 0.13, 0.5), 1.0) - 0.47;
        float rise = radians(mix(20.0, 58.0, aim.x) + 14.0 * pulse.g);
        float swerve = (aim.z - 0.5) * 0.5 + 0.4 * pulse.b;
        vec3 along = vec3(swerve * cos(rise), sin(rise), sheet.side * cos(rise));
        vec3 over = vec3(0.0, cos(rise), -sheet.side * sin(rise));
        float burst = 3.4 * (1.0 + 2.2 * uneven.g);

        start = vec3((aim.y * 2.0 - 1.0) * (pad.trench.x - 1.6), mix(5.0, 10.0, aim.w), sheet.side * (pad.trench.z - 1.0 + 5.0 * aim.z)) + (vec3(about.x, 0.0, 0.0) + over * about.y) * 0.8;
        speed = (along * (mix(32.0, 25.0, aim.x) * (1.0 + 0.5 * uneven.b + 0.4 * pulse.a)) + vec3(about.x * burst, 0.0, 0.0) + over * (about.y * burst)) * (sqrt(flows.x) * pad.wind.w);
        water = vec3(about.x * 2.6, born * 29.0, about.y * 2.6 + sheet.seed * 41.0);

        // Up through a plate on the ground, from holes all over it.
        if (pad.fuel.y > 0.5) {

            float bearing = aim.y * 2.0 * PI;
            vec2 off = vec2(cos(bearing), sin(bearing));
            vec3 up = normalize(vec3(off.x * 0.32, 1.0, off.y * 0.32) + 0.25 * vec3(swerve, 0.0, pulse.b));

            start = vec3(off.x, 0.0, off.y) * (7.0 * sqrt(aim.x)) + vec3(about.x, 0.0, about.y) * 0.8 + vec3(0.0, pad.state.y + 0.1, 0.0);
            speed = (up * (mix(13.0, 18.0, aim.w) * (1.0 + 0.5 * uneven.b)) + vec3(about.x, 0.0, about.y) * (0.5 * burst)) * sqrt(flows.x);

        }

    }

    float carried = (1.0 - exp(-Drag * age)) / Drag;
    vec3 fall = vec3(pad.wind.x, -Gravity / Drag, pad.wind.z);

    return start + (speed - fall) * carried + fall * age;

}

// Deluge water as whole sheets and jets that run unbroken from their nozzles until they tear: a grid of when each bit of water left, and from where along them.
void main() {

    int trench = int(pc.params.x);
    int index = gl_InstanceIndex - 2 * trench;
    Sheet sheet;

    sheet.deck = index >= 0;
    sheet.place = sheet.deck ? (float(index >> 1) + 0.5) / pc.params.y : (float(gl_InstanceIndex >> 1) + 0.5) / float(trench);
    sheet.side = (gl_InstanceIndex & 1) == 0 ? 1.0 : -1.0;
    sheet.seed = float(gl_InstanceIndex) * 0.377;

    int quad = gl_VertexIndex / 6;
    ivec2 corner = ivec2(quad % Across, quad / Across) + Corners[gl_VertexIndex % 6];
    float across = float(corner.x) / float(Across);
    float flown = float(corner.y) / float(Along);
    float age = Life * pow(flown, 1.25);

    vec3 water;
    vec3 aside;
    vec3 place = Flown(sheet, across, age, water);
    vec3 wide = Flown(sheet, across + 0.01, age, aside) - place;
    vec3 run = Flown(sheet, across, age + 0.03, aside) - place;
    vec3 normal = cross(wide, run);

    vec2 flows = PadFlow(age);
    float flow = sheet.deck ? flows.y : flows.x;

    vWorld = PadWorld(place);
    vNormal = QuaternionRotate(pad.turn, normal / max(length(normal), 1e-5));
    vWater = water;

    vec3 toEye = frame.cameraPosition.xyz - vWorld;
    float range = max(length(toEye), 0.1);
    vec3 way = QuaternionRotate(vec4(-pad.turn.xyz, pad.turn.w), toEye / range);
    float reach = min(range, 90.0);
    float hidden = 0.0;

    // What of it shows through the smoke between here and the eye.
    for (int i = 0; i < 5; i++) {

        vec3 uvw = PadUvw(place + way * (reach * (float(i) + 0.8) / 5.0));

        hidden += PadHeld(textureLod(smokeMap, uvw, 0.0).r) * float(all(greaterThan(uvw, vec3(0.0))) && all(lessThan(uvw, vec3(1.0))));

    }

    float shows = exp(-0.05 * hidden * reach / 5.0) * smoothstep(0.03, 0.25, flow);

    vFlight = vec4(flown, sheet.deck ? abs(across * 2.0 - 1.0) : 0.0, shows, sheet.deck ? 0.0 : 1.0);

    vec4 shade = textureLod(shadeMap, PadUvw(place), 0.0);
    vGlow = vec3(0.0);

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 toLight = frame.lightPositions[i].xyz - vWorld;
        float soft = max(frame.lightPositions[i].w, 2.0);

        vGlow += frame.lightIntensities[i].rgb / (dot(toLight, toLight) + soft * soft);

    }

    vShade = vec3(shade.rg, flow);
    gl_Position = frame.viewProjection * vec4(vWorld, 1.0);

}
