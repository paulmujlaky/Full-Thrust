// Mirrors GpuBlaze in Flight/Effects/BlazeSystem.cs.
struct Blaze {

    // Render-local, w how wide it is.
    vec4 place;

    // The way it burns, w how far.
    vec4 axis;

    // x heat, y soot, z how pale it burns, w seconds it has.
    vec4 look;

    // x kind, y seed, z how much of it shows, w seconds a ball burns for, or how hard the air tears at a fire, 0 to 1.
    vec4 more;

};

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(std430, set = 1, binding = 1) readonly buffer Blazes {

    Blaze items[];

} blazes;

// Mirrors BlazeKind.
const float Ball = 0.0;
const float Fire = 1.0;
const float Jet = 2.0;

// How much wider the smoke of a fire is at its top than at its foot, and the flare of a jet.
const float Spread = 2.6;
