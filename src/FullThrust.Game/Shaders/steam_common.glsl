// The steam close about a launch pad, in cells fixed to it.

#include "trench_bed.glsl"

// Mirrors SteamGrid in Flight/Effects/SteamGrid.cs.
const ivec3 SteamCells = ivec3(32, 24, 72);
const float SteamCellSize = 4.0;
const vec3 SteamSize = vec3(SteamCells) * SteamCellSize;
const vec3 SteamCorner = vec3(-0.5 * SteamSize.x, -2.0, -0.5 * SteamSize.z);

// Mirrors SteamHeader in Rendering/Effects/SteamRenderer.cs.
struct SteamHeader {

    // Render-local: the pad's middle, w seconds; and the turn from its axes to render-local ones.
    vec4 center;
    vec4 turn;

    // x how hard exhaust beats on the pad, y share of it that boils water, zw the scene pixel each marched one stands on this frame, within its two by two.
    vec4 state;

    // The trench's bed: distance from the ridge, height, and metres run along it; w of the first is half its width.
    vec4 bed[BedKnots];

};

struct SteamCell {

    vec4 body;
    vec4 flowFire;

};

// The trench's own bed under a point.
float SteamBed(SteamHeader h, float z) {

    float along = abs(z);

    for (int i = 1; i < BedKnots; i++) {

        if (along < h.bed[i].x) {

            return mix(h.bed[i - 1].y, h.bed[i].y, (along - h.bed[i - 1].x) / max(h.bed[i].x - h.bed[i - 1].x, 1e-3));

        }

    }

    return h.bed[BedKnots - 1].y;

}
