// Shared by the ocean surface's shaders. Mirrors OceanPush in Rendering/Ocean/OceanSurface.cs.

layout(push_constant) uniform OceanPush {

    // x, y: grid vertices across and down; z: how far past the screen's edges the grid reaches, in NDC; w: quality, 0 low to 2 high.
    vec4 grid;

    // Each bathymetry map: its centre relative to the floating origin in plane metres, its side, 1 when it holds data.
    vec4 nearMap;
    vec4 farMap;

    vec4 deepColor;
    vec4 shallowColor;
    vec4 sand;

} ocean;

// The opaque scene under the sea and its depth, copied before the sea was drawn.
layout(set = 1, binding = 0) uniform sampler2D underlayColor;
layout(set = 1, binding = 1) uniform sampler2D underlayDepth;

// Near and far maps of bed depth, sea share, metres offshore and exposure to the swell (OceanBathymetry).
layout(set = 1, binding = 2) uniform sampler2DArray bathymetry;

// Open deep sea, where no map reaches.
const vec4 OpenSea = vec4(1e4, 1.0, 1e4, 1.0);

vec4 SampleMap(vec4 map, float layer, vec2 plane, vec4 outside) {

    if (map.w < 0.5) {

        return outside;

    }

    vec2 uv = (plane - map.xy) / map.z + 0.5;
    float edge = max(abs(uv.x - 0.5), abs(uv.y - 0.5)) * 2.0;

    if (edge >= 1.0) {

        return outside;

    }

    return mix(textureLod(bathymetry, vec3(uv, layer), 0.0), outside, smoothstep(0.8, 1.0, edge));

}

// The sea floor at plane: bed depth, sea share, metres offshore and exposure, the near map within the far one.
vec4 Bathymetry(vec2 plane) {

    return SampleMap(ocean.nearMap, 0.0, plane, SampleMap(ocean.farMap, 1.0, plane, OpenSea));

}
