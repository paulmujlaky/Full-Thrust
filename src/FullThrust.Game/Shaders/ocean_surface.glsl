// Shared by the ocean surface's shaders. Mirrors OceanPush in Rendering/Ocean/OceanSurface.cs.

layout(push_constant) uniform OceanPush {

    // x, y: grid vertices across and down; z: how far past the screen's edges the grid reaches, in NDC; w: quality, 0 low to 2 high.
    vec4 grid;

    // Each bathymetry map: its centre relative to the floating origin in plane metres, its side, 1 when it holds data.
    vec4 nearMap;
    vec4 farMap;

    vec4 deepColor;
    vec4 shallowColor;

} ocean;

// The opaque scene under the sea and its depth, copied before the sea was drawn.
layout(set = 1, binding = 0) uniform sampler2D underlayColor;
layout(set = 1, binding = 1) uniform sampler2D underlayDepth;

// Near and far maps of bed depth, openness (0 enclosed to 1 open sea), signed metres offshore (negative inland) and exposure to the swell (OceanBathymetry).
layout(set = 1, binding = 2) uniform sampler2DArray bathymetry;

// Significant height of the sea the spectrum holds (Pierson and Moskowitz), plus the swell.
float SeaHeight() {

    return 0.022 * frame.waves[8].y * frame.waves[8].y + 1.0;

}

// How far past the screen's edges the sea's grid reaches, in NDC: waves near a low camera shove and rear it in from the edges, so it reaches further over a bigger sea.
float OceanGridMargin() {

    return ocean.grid.z + min(SeaHeight() / max(frame.waves[7].w, 0.05), 1.0);

}

// Open deep sea, where no map reaches.
const vec4 OpenSea = vec4(1e4, 1.0, 1e4, 1.0);

// Bilinear at full precision: the filter hardware weighs texels in 8-bit steps, which print as fine stripes in the surf's slopes.
vec4 FilterMap(vec2 uv, float layer) {

    ivec2 size = textureSize(bathymetry, 0).xy;
    vec2 texel = uv * vec2(size) - 0.5;
    ivec2 corner = ivec2(floor(texel));
    vec2 f = texel - vec2(corner);
    ivec2 a = clamp(corner, ivec2(0), size - 1);
    ivec2 b = clamp(corner + 1, ivec2(0), size - 1);
    int l = int(layer);

    vec4 bottom = mix(texelFetch(bathymetry, ivec3(a.x, a.y, l), 0), texelFetch(bathymetry, ivec3(b.x, a.y, l), 0), f.x);
    vec4 top = mix(texelFetch(bathymetry, ivec3(a.x, b.y, l), 0), texelFetch(bathymetry, ivec3(b.x, b.y, l), 0), f.x);

    return mix(bottom, top, f.y);

}

vec4 SampleMap(vec4 map, float layer, vec2 plane, vec4 outside) {

    if (map.w < 0.5) {

        return outside;

    }

    vec2 uv = (plane - map.xy) / map.z + 0.5;
    float edge = max(abs(uv.x - 0.5), abs(uv.y - 0.5)) * 2.0;

    if (edge >= 1.0) {

        return outside;

    }

    return mix(FilterMap(uv, layer), outside, smoothstep(0.8, 1.0, edge));

}

// Fast hardware-filtered bathymetry lookup for coastal gradients and normal estimation (1 texture tap vs 4 texelFetch).
vec4 SampleMapFast(vec4 map, float layer, vec2 plane, vec4 outside) {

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

vec4 BathymetryFast(vec2 plane) {

    return SampleMapFast(ocean.nearMap, 0.0, plane, SampleMapFast(ocean.farMap, 1.0, plane, OpenSea));

}

// The sea floor at plane: bed depth, openness, metres offshore and exposure, the near map within the far one.
vec4 Bathymetry(vec2 plane) {

    return SampleMap(ocean.nearMap, 0.0, plane, SampleMap(ocean.farMap, 1.0, plane, OpenSea));

}

// How enclosed the water is, 0 for an open coast to 1 for a lagoon the swell never reaches.
float BathymetryLagoon(vec4 bed) {

    return 1.0 - clamp(bed.y, 0.0, 1.0);

}

