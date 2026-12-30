// The air over a launch pad: a box of cells fixed to it, x across the trench, y up and z along it. Needs common.glsl.

// Mirrors PadCloud in Flight/Effects/PadCloud.cs.
const ivec3 PadCells = ivec3(80, 48, 160);
const float PadCell = 7.0;
const vec3 PadSize = vec3(PadCells) * PadCell;
const vec3 PadCorner = vec3(-0.5 * PadSize.x, 0.0, -0.5 * PadSize.z);

const ivec3 PadLightCells = PadCells / 2;

const int PadFlowKnots = 32;
const float PadFlowInterval = 0.1;

// Mirrors PadHeader in Flight/Effects/PadCloud.cs.
layout(std430, set = 1, binding = 0) readonly buffer PadState {

    // Render-local: the pad's middle, w seconds; and the turn from its axes to render-local ones.
    vec4 center;
    vec4 turn;

    // x seconds this step covers, y 1 to clear the air, z how hard exhaust beats on the pad, w share of it that boils water.
    vec4 step;

    // xy where the exhaust meets the deck, across and along; z how wide it is there, w share of it that goes down the opening.
    vec4 exhaust;

    // x steam still rising off the trench, y height of the deck, z of the bells, w seconds since the newest sample of the flows.
    vec4 state;

    // w how fast the trench throws its water, 1 for fountains.
    vec4 wind;

    // The folds of the smoke drift whole with the bank they are on, one bank out of each end of the trench: x how far they have come up, y outwards; z which pixel of each two by two the rays go through; w 1 when last frame's smoke is at hand.
    vec4 folds;

    // xy how fast they do; and zw how far the wind has carried both banks, across and along.
    vec4 drift;

    // x half its width, y half its length, z how far the mount covers it, w height of its rim.
    vec4 trench;

    // x share of the exhaust that is smoke of solid motors, y 1 where it strikes a plate on open ground under a mount on legs.
    vec4 fuel;

    // Water thrown lately, newest first, two samples each: trench and deck, trench and deck.
    vec4 flows[PadFlowKnots];

    // One bit for each cell that is concrete or steel.
    uint solid[];

} pad;

bool PadSolid(ivec3 cell) {

    if (cell.y < 0) {

        return true;

    }

    if (any(lessThan(cell, ivec3(0))) || any(greaterThanEqual(cell, PadCells))) {

        return false;

    }

    int index = (cell.z * PadCells.y + cell.y) * PadCells.x + cell.x;

    return (pad.solid[index >> 5] >> (index & 31) & 1u) != 0u;

}

// Water thrown some seconds ago: x by the trench, y by the deck.
vec2 PadFlow(float age) {

    float at = clamp((age - pad.state.w) / PadFlowInterval, 0.0, float(PadFlowKnots * 2 - 1) - 0.01);
    int first = int(at);
    vec4 a = pad.flows[first >> 1];
    vec4 b = pad.flows[(first + 1) >> 1];

    return mix((first & 1) == 0 ? a.xy : a.zw, ((first + 1) & 1) == 0 ? b.xy : b.zw, fract(at));

}

vec3 PadPlace(vec3 world) {

    return QuaternionRotate(vec4(-pad.turn.xyz, pad.turn.w), world - pad.center.xyz);

}

vec3 PadWorld(vec3 place) {

    return pad.center.xyz + QuaternionRotate(pad.turn, place);

}

vec3 PadUvw(vec3 place) {

    return (place - PadCorner) / PadSize;

}

// Share of the thickest smoke that cells holding this much come to.
float PadHeld(float amount) {

    return 1.0 - exp(-1.7 * amount);

}

// How far the folds of the bank out of one end of the trench, 1 or -1, have drifted; and how fast they do.
vec3 PadDrift(float side) {

    return vec3(pad.drift.z, pad.folds.x, pad.drift.w + side * pad.folds.y);

}

vec3 PadDriftSpeed(float side) {

    return vec3(pad.wind.x, pad.drift.x, pad.wind.z + side * pad.drift.y);

}

// The pixel of each two by two that rays go through this frame; in four frames they go through all.
ivec2 PadRay() {

    int turn = int(pad.folds.z);

    return ivec2((turn + 1) >> 1 & 1, turn & 1);

}

// Which way the deck throws its water, across and along: over the quick disconnects on one side, and towards the tower on the other.
const vec2 PadDeckWay = vec2(0.940, -0.342);

// Radians to either side of that.
const float PadDeckFan = 1.0;
