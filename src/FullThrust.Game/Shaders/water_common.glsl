// The water a launch pad throws. Every drop's flight follows from when it left its nozzle, so nothing is kept from frame to frame.

#include "trench_bed.glsl"

// Mirrors WaterRenderer in Rendering/Effects/WaterRenderer.cs.
const int WaterSamples = 64;
const float WaterSample = 0.0625;

const float ShapeFan = 0.0;
const float ShapeRun = 1.0;
const float ShapeSpray = 2.0;

const float KindSheet = 0.0;
const float KindDrop = 1.0;
const float KindClump = 2.0;
const float KindSplash = 3.0;

struct WaterJet {

    // Where it leaves, w metres it is wide to either side; how fast, w its shape; x the system that feeds it, y its seed.
    vec4 place;
    vec4 speed;
    vec4 feed;

};

layout(std430, set = 1, binding = 0) readonly buffer Water {

    // Render-local: the pad's middle, w seconds; and the turn from its axes to render-local ones.
    vec4 center;
    vec4 turn;

    // x how hard exhaust beats on the pad, y seconds since the newest sample, z height of the platform.
    vec4 state;

    // The wind in the pad's axes.
    vec4 wind;

    // The trench's bed: distance from the ridge, height, and metres run along it.
    vec4 bed[BedKnots];

    // Pressure of each system and w the exhaust's, newest first.
    vec4 history[WaterSamples];

    WaterJet jets[];

} water;

layout(set = 1, binding = 1) uniform sampler2D sceneDepth;

layout(push_constant) uniform Push {

    // x 1 to draw drops, 0 for sheets; y 1 for those before the exhaust.
    vec4 params;

} pc;
