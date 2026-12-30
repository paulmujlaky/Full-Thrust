// Mirrors GpuSmokeNode in Flight/Effects/SmokeTrails.cs.
struct SmokeNode {

    vec4 positionRadius;
    vec4 apartExtinction;
    vec4 rightHeat;
    vec4 jointIce;
    vec4 look;
    vec4 flame;

};

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(std430, set = 1, binding = 1) readonly buffer SmokeNodes {

    SmokeNode items[];

} nodes;

layout(std430, set = 1, binding = 2) readonly buffer SmokeOrder {

    int items[];

} order;

// Which half of a stretch is drawn, beyond the axis of the liquid engines beside it or nearer: mirrors SmokeTrails.cs. Otherwise all of it is.
const int SmokeFarHalf = 1;
const int SmokeNearHalf = 2;

// Radii out to which billows reach.
const float SmokeReach = 1.3;
