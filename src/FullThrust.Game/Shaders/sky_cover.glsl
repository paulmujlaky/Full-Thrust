// What the clouds do to the light over each point of the ground round the eye: sky_cover.comp works it out once a frame, since every lit pixel wants it several times over, for its sky, its reflection and the fog before it.

#include "ground_map.glsl"

// Two square tiles side by side.
layout(set = 0, binding = 30) uniform sampler2D skyCover;

struct Overcast {

    // Share of the clear sky the clouds replace, the share of light they let down, how deep and dark they are, and how much of their own tops shows from above.
    float amount;
    float diffuse;
    float storm;
    float ceiling;

};

GroundMap SkyCoverMap() {

    return GroundMap(frame.groundMapUp.xyz, frame.groundMapEast.xyz, frame.groundMapNorth.xyz, frame.groundMapUp.w, frame.groundMapEast.w);

}

vec4 SkyCoverTile(vec3 p, float tile) {

    vec2 uv = GroundMapUv(SkyCoverMap(), frame.cloudShell.xyz, frame.cloudWeather.z, p);
    float margin = 0.5 / float(textureSize(skyCover, 0).y);

    return textureLod(skyCover, vec2((clamp(uv.x, margin, 1.0 - margin) + tile) * 0.5, uv.y), 0.0);

}

Overcast OvercastOver(vec3 p) {

    vec4 cover = SkyCoverTile(p, 0.0);

    return Overcast(cover.r, cover.g, cover.b, cover.a);

}

// Share of the sun the clouds over a point take away, on average.
float CloudCoverAt(vec3 p) {

    return SkyCoverTile(p, 1.0).r;

}

// 1 at a radius below the common run of clouds, 0 above it.
float UnderClouds(float r) {

    return 1.0 - smoothstep(1500.0, 6500.0, r - frame.cloudWeather.z);

}
