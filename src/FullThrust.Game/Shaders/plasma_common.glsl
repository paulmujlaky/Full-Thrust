// The hot gas about a vessel in its entry. Mirrors the structs in Flight/Entry/PlasmaSystem.cs, where the fields are explained.

const int MaxPlasmas = 4;
const int MaxPlasmaStrips = 32;
const int MaxPlasmaHulls = 64;

struct Plasma {

    vec4 center;
    vec4 gas;
    vec4 across;
    vec4 extent;
    vec4 shock;
    vec4 layer;
    vec4 wake;
    ivec4 runs;

};

struct PlasmaStrip {

    vec4 from;
    vec4 to;

};

// Same records as the exhaust's hulls: a capped cone or a rounded box.
struct PlasmaHull {

    vec4 aft;
    vec4 fore;
    vec4 extra;
    vec4 meta;

};

layout(std430, set = 1, binding = 1) readonly buffer Plasmas {

    Plasma items[MaxPlasmas];
    PlasmaStrip strips[MaxPlasmaStrips];
    PlasmaHull hulls[MaxPlasmaHulls];

} plasmas;

layout(push_constant) uniform Push {

    // x index of the plasma drawn, y most march steps.
    ivec4 params;

} pc;

// Distance to a capped cone, with the way its surface faces there and its girth.
float PlasmaCone(vec3 p, PlasmaHull h, out vec3 normal, out float girth) {

    vec3 axis = h.fore.xyz - h.aft.xyz;
    float len = length(axis);

    axis /= max(len, 1e-4);

    vec3 rel = p - h.aft.xyz;
    float y = dot(rel, axis);
    vec3 radial = rel - axis * y;
    float x = length(radial);

    radial /= max(x, 1e-4);
    girth = mix(h.aft.w, h.fore.w, clamp(y / max(len, 1e-4), 0.0, 1.0));

    float slope = (h.aft.w - h.fore.w) / max(len, 1e-4);
    float lift = inversesqrt(1.0 + slope * slope);
    float side = (x - h.aft.w + slope * y) * lift;
    float cap = abs(y - 0.5 * len) - 0.5 * len;

    normal = (radial + axis * slope) * lift;

    if (cap <= 0.0) {

        return side - h.extra.x;

    }

    vec3 end = axis * sign(y - 0.5 * len);
    float over = max(x - girth, 0.0);

    normal = over > 0.0 ? normalize(radial * over + end * cap) : end;

    return length(vec2(over, cap)) - h.extra.x;

}

// `cover` falls off towards the rim, where a tapered flap no longer fills its box.
float PlasmaBox(vec3 p, PlasmaHull h, out vec3 normal, out float girth, out float cover) {

    vec3 rel = p - h.aft.xyz;
    mat3 axes = mat3(h.fore.xyz, h.extra.xyz, cross(h.fore.xyz, h.extra.xyz));
    vec3 half3 = vec3(h.aft.w, h.fore.w, h.extra.w);
    vec3 local = rel * axes;
    vec3 q = abs(local) - half3;
    vec3 out3 = max(q, 0.0);
    float away = length(out3);

    // Inside, the nearest face; the march never needs it exact.
    vec3 facing = away > 1e-4 ? out3 / away : vec3(greaterThanEqual(q, vec3(max(q.x, max(q.y, q.z)))));

    normal = axes * (facing * sign(local));
    girth = min(half3.x, min(half3.y, half3.z)) + 0.35 * min(max(half3.x, half3.z), half3.y);

    vec3 rim = smoothstep(0.45, 1.05, abs(local) / max(half3, vec3(1e-3))) * step(vec3(0.8), half3);

    cover = (1.0 - 0.85 * rim.x) * (1.0 - 0.85 * rim.y) * (1.0 - 0.85 * rim.z);

    return away + min(max(q.x, max(q.y, q.z)), 0.0) - h.meta.w;

}
