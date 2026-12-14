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

// Height above the calm sea of a point at this offset from the camera, exact from a metre away to orbit: r^2 - R^2 is summed without the cancellation that subtracting radii would suffer.
float SeaAltitude(vec3 offset) {

    float radius = frame.waves[8].x;
    float height = frame.waves[7].w;
    float excess = height * (2.0 * radius + height) + 2.0 * (radius + height) * dot(offset, frame.waves[7].xyz) + dot(offset, offset);

    return excess / (sqrt(max(radius * radius + excess, 0.0)) + radius);

}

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

// The sea floor at plane: bed depth, openness, metres offshore and exposure, the near map within the far one.
vec4 Bathymetry(vec2 plane) {

    return SampleMap(ocean.nearMap, 0.0, plane, SampleMap(ocean.farMap, 1.0, plane, OpenSea));

}

// 1 where the map holds sea, 0 on land: offshore is signed, its zero the waterline the terrain's heights put between texels, so this edge follows the coast rather than the texel grid.
float BathymetrySea(vec4 bed) {

    return smoothstep(0.0, 1.5, bed.z);

}

// The bed under water whose floor was drawn and measured depth metres down: the map is sampled from terrain coarser than the mesh, which near a gentle beach calls land the mesh holds under water, and there the waves stilled to a grey mirror and the surf stopped short of the sand.
vec4 MeasuredBed(vec2 plane, float depth) {

    vec4 bed = Bathymetry(plane);

    return vec4(depth, bed.y, max(bed.z, 1.5), bed.w);

}

// How enclosed the water is, 0 for an open coast to 1 for a lagoon the swell never reaches.
float BathymetryLagoon(vec4 bed) {

    return 1.0 - clamp(bed.y, 0.0, 1.0);

}

// The shallows depth metres deep over the bed at plane: x the surf's foam, y how far the surf zone stirs the water, z its turbidity from stirred silt and swamp water. Shared by the sea and by the floor it leaves undrawn, so both read as the same water.
vec3 SeaShallows(vec4 bed, vec2 plane, float depth, float time, float wind, float footprint) {

    vec2 absolute = plane + vec2(frame.waves[0].w, frame.waves[1].w);
    vec2 surf = SurfFoam(bed.z, depth, bed.w, vec3(absolute.x, 0.0, absolute.y), time, wind, footprint) * BathymetrySea(bed);
    float turbidity = clamp(0.7 * surf.y + 0.35 * (1.0 - smoothstep(1.0, 12.0, depth)) * bed.w + 0.4 * BathymetryLagoon(bed), 0.0, 1.0);

    return vec3(surf, turbidity);

}

// Whether the terrain left a lake's surface at this pixel for the water pass.
bool LakeMarked(float mark) {

    return abs(mark - (LakeMark + 0.5 * LakeMarkSpan)) <= 0.5 * LakeMarkSpan + 0.01;

}

// Height over the calm sea of the surface the sea's grid draws over plane, with vertices spacing metres apart, as ocean.vert lifts them. Waves carry a vertex sideways, so the one over plane started about one shift back.
float DrawnSeaHeight(WaveLayout waves, vec2 plane, float spacing, float wind) {

    vec4 bed = Bathymetry(plane);
    vec2 start = plane - WaveDisplacement(waves, plane, spacing, DepthGains(bed.x, bed.w), DisplacementLayer).xz;

    bed = Bathymetry(start);

    vec2 absolute = start + vec2(frame.waves[0].w, frame.waves[1].w);
    float surf = BathymetrySea(bed) * SurfHeight(bed.z, bed.x, bed.w, vec3(absolute.x, 0.0, absolute.y), frame.exposure.w, wind);

    return WaveDisplacement(waves, start, spacing, DepthGains(bed.x, bed.w), DisplacementLayer).y + surf;

}
