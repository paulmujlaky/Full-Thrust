// The air round something that burst: a cube of cells that stands on the ground or goes along with the wreck. Needs common.glsl.

// Mirrors BlastCloud.MostSources in Flight/Effects/BlastCloud.cs.
const int BlastSources = 64;

struct BlastSource {

    // Metres from the middle of the cube's floor, and how far it reaches.
    vec4 place;

    // Metres a second it is thrown at, and how hard.
    vec4 push;

    // Of smoke, fire, dust and lift.
    vec4 amounts;

};

// Mirrors BlastHeader in Flight/Effects/BlastCloud.cs.
layout(std430, set = 1, binding = 0) readonly buffer BlastState {

    // Render-local: the middle of the cube's floor, w seconds; and the turn from its axes to render-local ones.
    vec4 center;
    vec4 turn;

    // x seconds this step covers, y 1 to clear the air, z metres to a cell, w height of the ground in the cube.
    vec4 step;

    // Air that streams through the cube; w how much of it all still shows.
    vec4 wind;

    // x soot, y how pale it burns, z share of its fire lost a second, w how much it swells a second.
    vec4 fuel;

    // x how far the shock has run, y how much dust it lifts, z metres to a side of the cube, w how many sources there are.
    vec4 shock;

    // xyz how far the folds have drifted, w which pixel of each two by two the rays go through.
    vec4 folds;

    // xyz how fast they do, w 1 when last frame's smoke is at hand.
    vec4 drift;

    // x 1 over water, which throws up spray where land gives dust.
    vec4 ground;

    BlastSource sources[BlastSources];

} blast;

vec3 BlastCorner() {

    return vec3(-0.5, 0.0, -0.5) * blast.shock.z;

}

vec3 BlastPlace(vec3 world) {

    return QuaternionRotate(vec4(-blast.turn.xyz, blast.turn.w), world - blast.center.xyz);

}

vec3 BlastWorld(vec3 place) {

    return blast.center.xyz + QuaternionRotate(blast.turn, place);

}

vec3 BlastUvw(vec3 place) {

    return (place - BlastCorner()) / blast.shock.z;

}

// Whether a cell lies in the ground.
bool BlastSolid(ivec3 cell) {

    return (float(cell.y) + 0.5) * blast.step.z < blast.step.w;

}

// Share of the thickest smoke that cells holding this much come to.
float BlastHeld(float amount) {

    return 1.0 - exp(-1.7 * amount);

}

// The pixel of each two by two that rays go through this frame; in four frames they go through all.
ivec2 BlastRay() {

    int turn = int(blast.folds.w);

    return ivec2((turn + 1) >> 1 & 1, turn & 1);

}
