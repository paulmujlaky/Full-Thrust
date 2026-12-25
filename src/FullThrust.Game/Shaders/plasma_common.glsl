// The hot gas about a vessel in its entry. Mirrors GpuPlasma in Flight/Entry/PlasmaSystem.cs, where the fields are explained.

const int MaxPlasmas = 4;

struct Plasma {

    vec4 center;
    vec4 gas;
    vec4 across;
    vec4 beside;
    vec4 hot;
    vec4 cool;
    vec4 before0;
    vec4 before1;

};

layout(std430, set = 1, binding = 0) readonly buffer Plasmas {

    Plasma plasmas[MaxPlasmas];

};

layout(push_constant) uniform Push {

    // x the plasma, y most steps of the march, or 1 for the second way of a pass that runs along each side of the maps, z texels the body reaches from their middle that way.
    ivec4 params;

} pc;

// Blurs of the body's outline the wake is cut from, each twice as wide as the last, and the first one's width in texels of a 128 x 64 map.
const int WakeLevels = 5;
const float WakeFirst = 0.8;

// Depth given where there is no body.
const float NoBody = 1e5;
