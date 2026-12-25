#version 450

#include "common.glsl"
#include "pad_cloud_common.glsl"

layout(set = 1, binding = 2) uniform sampler3D smokeMap;
layout(set = 1, binding = 7) uniform sampler3D shadeMap;

layout(push_constant) uniform Push {

    // x sheets thrown out of each end of the trench, y those thrown round the deck.
    vec4 params;

} pc;

layout(location = 0) out vec3 vWorld;
layout(location = 1) out vec3 vNormal;

// Where in the water it is, in metres as it left the nozzles, which holds as it flies.
layout(location = 2) out vec3 vWater;

// x share of its flight behind it, y how near the side of its sheet, z what of it shows, w metres it has spread to for each one it left with.
layout(location = 3) out vec4 vFlight;
layout(location = 4) out vec4 vShade;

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

    // From 0 for the lowest of its kind to 1 for the highest, and which end of the trench it leaves.
    float place;
    float side;
    float seed;

};

// Where water is that left the nozzles so long ago, at a share of the way across them.
vec3 Flown(Sheet sheet, float across, float age, out vec3 water) {

    float born = pad.center.w - age;
    vec2 flows = PadFlow(age);
    vec3 start;
    vec3 speed;

    if (sheet.deck) {

        float angle = across * 2.0 * PI;
        vec2 away = vec2(cos(angle), sin(angle));
        vec4 uneven = textureLod(cloudNoise, vec3(away * 0.22, born * 0.24 + sheet.seed).xzy, 1.0) - 0.47;
        float rise = radians(mix(24.0, 52.0, sheet.place) + 15.0 * uneven.g);

        start = vec3(away.x * 8.6, pad.state.y + 0.3, away.y * 8.6);
        speed = vec3(away.x * cos(rise), sin(rise), away.y * cos(rise)) * (mix(17.0, 19.0, sheet.place) * (1.0 + 0.40 * uneven.b) * sqrt(flows.y));
        water = vec3(away.x * 9.0, born * 17.0, away.y * 9.0 + sheet.seed * 41.0);

    } else {

        float x = across * 2.0 - 1.0;
        vec4 uneven = textureLod(cloudNoise, vec3(across * 0.5, born * 0.22, sheet.seed), 1.0) - 0.47;
        float rise = radians(mix(24.0, 56.0, sheet.place) + 16.0 * uneven.g);

        start = vec3(x * (pad.trench.x - 0.8), mix(6.0, 10.0, sheet.place), sheet.side * (pad.trench.z - 1.0));
        speed = vec3(x * 0.16 + uneven.a * 0.5, sin(rise), sheet.side * cos(rise)) * (mix(31.0, 27.0, sheet.place) * (1.0 + 0.38 * uneven.b) * sqrt(flows.x));
        water = vec3(x * pad.trench.x, born * 29.0, sheet.seed * 41.0);

    }

    float carried = (1.0 - exp(-Drag * age)) / Drag;
    vec3 fall = vec3(pad.wind.x, -Gravity / Drag, pad.wind.z);

    return start + (speed - fall) * carried + fall * age;

}

// Deluge water as whole sheets that run unbroken from their nozzles until they tear: a grid of when each bit of water left, and from where along them.
void main() {

    int trench = int(pc.params.x);
    int index = gl_InstanceIndex - 2 * trench;
    Sheet sheet;

    sheet.deck = index >= 0;
    sheet.place = sheet.deck ? (float(index) + 0.5) / pc.params.y : (float(gl_InstanceIndex >> 1) + 0.5) / float(trench);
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

    float shows = exp(-0.05 * hidden * reach / 5.0) * (1.0 - smoothstep(0.1, 0.6, pad.step.z)) * smoothstep(0.03, 0.25, flow);
    float left = sheet.deck ? 2.0 * PI * 8.6 : 2.0 * (pad.trench.x - 0.8);

    vFlight = vec4(flown, sheet.deck ? 0.0 : abs(across * 2.0 - 1.0), shows, length(wide) * 100.0 / left);

    vec4 shade = textureLod(shadeMap, PadUvw(place), 0.0);
    vec3 glow = vec3(0.0);

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 toLight = frame.lightPositions[i].xyz - vWorld;
        float soft = max(frame.lightPositions[i].w, 2.0);

        glow += frame.lightIntensities[i].rgb / (dot(toLight, toLight) + soft * soft);

    }

    vShade = vec4(shade.rg, dot(glow, vec3(0.333)), 0.0);
    gl_Position = frame.viewProjection * vec4(vWorld, 1.0);

}
