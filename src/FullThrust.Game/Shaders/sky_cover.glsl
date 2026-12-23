// What the clouds do to the light over each point of the ground round the eye: sky_cover.comp works it out once a frame. Every lit pixel wants it several times over, for its sky, its reflection and the fog before it, and each time from the weather map took seven fetches and four inverse sines and tangents.

#include "ground_map.glsl"

// Two square tiles side by side.
layout(set = 0, binding = 30) uniform sampler2D skyCover;

struct Overcast {

    // Share of the clear sky the deck replaces, the share of light it lets down, how dark a storm tints it, and how much of its own top shows from above.
    float amount;
    float diffuse;
    float storm;
    float ceiling;

};

GroundMap SkyCoverMap() {

    return GroundMap(frame.groundMapUp.xyz, frame.groundMapEast.xyz, frame.groundMapNorth.xyz, frame.groundMapUp.w, frame.groundMapEast.w);

}

vec4 SkyCoverTile(vec3 p, float tile) {

    vec2 uv = GroundMapUv(SkyCoverMap(), frame.cloudShell.xyz, frame.cloudShell.w, p);
    float margin = 0.5 / float(textureSize(skyCover, 0).y);

    return textureLod(skyCover, vec2((clamp(uv.x, margin, 1.0 - margin) + tile) * 0.5, uv.y), 0.0);

}

Overcast OvercastOver(vec3 p) {

    vec4 cover = SkyCoverTile(p, 0.0);

    return Overcast(cover.r, cover.g, cover.b, cover.a);

}

// Cloud between a point of the layer and the ground under it, before any threshold.
float CloudCoverAt(vec3 p) {

    return SkyCoverTile(p, 1.0).r;

}
