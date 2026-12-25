// Cloud that air forms where it speeds up round a vessel. Needs common.glsl.

const int VaporShell = 0;
const int VaporWake = 1;
const int VaporRope = 2;

// Metres along the air in which the noise repeats; mirrors StreakLength in Flight/Effects/AeroSystem.cs.
const float StreakLength = 60.0;

// Mirrors GpuVapor in Flight/Effects/AeroSystem.cs.
struct Vapor {

    vec4 originRadius;
    vec4 axisLength;
    vec4 rightReach;
    vec4 suction;
    vec4 look;
    vec4 lee;
    vec4 torn;

};

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(std430, set = 1, binding = 1) readonly buffer Vapors {

    Vapor items[];

} vapors;

// How far upstream of its place a cloud may begin.
float VaporLead(Vapor v) {

    return int(v.lee.w) == VaporShell ? 0.15 * v.originRadius.w : 0.6 * v.originRadius.w;

}
