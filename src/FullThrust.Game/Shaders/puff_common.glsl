// Mirrors GpuPuff in Flight/Effects/PuffSystem.cs.
struct Puff {

    vec4 positionRadius;
    vec4 albedoOpacity;
    vec4 look;
    vec4 drift;
    vec4 glow;
    vec4 light;

};

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(std430, set = 1, binding = 1) readonly buffer Puffs {

    Puff items[];

} puffs;

layout(push_constant) uniform Push {

    // x first puff of this draw.
    vec4 params;

} pc;
