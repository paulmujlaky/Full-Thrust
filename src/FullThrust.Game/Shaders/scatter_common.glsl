// Ground scatter tables and helpers. Mirrors Scatter/ScatterGpu.cs.

// Only compute shaders write the scatter buffers; graphics stages must see them read-only.
#ifdef SCATTER_COMPUTE
#define SCATTER_RW
#else
#define SCATTER_RW readonly
#endif

// Bucket counts, offsets and write cursors share one buffer; each section is this long.
const uint MaxBuckets = 4096u;

const uint ViewCount = 5u;

const uint KindTree = 0u;
const uint KindPalm = 1u;
const uint KindShrub = 2u;
const uint KindGrass = 3u;
const uint KindRock = 4u;
const uint KindDebris = 5u;
const uint KindLitter = 6u;

const uint PrototypeMask = 1023u;

#ifndef SCATTER_BAKE
#include "scars.glsl"
#endif

struct ScatterInstance {

    // Root on the chunk's own surface, chunk-local.
    vec3 position;

    // Low 10 bits the prototype, 6 of how much snow lies here, then a byte of yaw and one of the sky the land leaves open.
    uint prototype;

    // Half floats: step onto the parent chunk's surface (xyz) and the instance's scale.
    uint morphXY;
    uint morphZScale;

    // Growth axis in the chunk's frame, octahedral snorm16x2.
    uint up;

    // Ground colour beneath as sqrt-encoded rgb, and a random byte for colour variation.
    uint tint;

};

struct ScatterPrototype {

    // xyz: bounding sphere centre in model space, w: its radius.
    vec4 bounds;

    // Camera distances where mesh levels 0, 1 and 2 end; w the model's height.
    vec4 lods;

    // x mesh level count, y impostor layer or -1, z first bucket, w kind | flags << 8 (1 casts shadows).
    ivec4 info;

    // Ground tint, translucency, flexibility, colour jitter.
    vec4 shading;

    // Bury, conform, lean in radians, the layer's range.
    vec4 placement;

};

struct ScatterRule {

    // Instances per square metre for each TerrainCover, then for each TerrainChannel.
    vec4 cover[5];
    vec4 channels[2];

    // Latitude min and max in degrees, altitude min and max in metres.
    vec4 band;

    // Slope cosine min and max, scale min and max.
    vec4 shape;

    // Cluster wavelength in metres, clustering, shore multiplier.
    vec4 cluster;

    // First prototype, prototype count, then as floats' bits how unbroken the cover is and how much of it snow buries.
    uvec4 species;

    // Moisture min and max, and how far it keeps to where bedrock comes up.
    vec4 climate;

};

struct ScatterLayer {

    // First rule, rule count, seed, cell level.
    uvec4 info;

    // Range, cell size and start in metres; w is 1 when the layer casts no shadows.
    vec4 params;

};

struct ScatterChunk {

    mat4 model;

    // Morph start and end distances, the body's slot in the terrain motion uniforms.
    vec4 morph;

};

struct ScatterBlock {

    // Pool offset, capacity, chunk record, planner block id.
    uvec4 info;

    // First cull thread, layer.
    uvec4 threads;

};

struct ScatterGeneration {

    // Terrain vertex base, cells per side, layer, pool offset.
    uvec4 a;

    // Block id, cube face, first cell x and y on the face.
    uvec4 b;

    // Clearing count.
    ivec4 counts;

    // The body radius in metres.
    vec4 body;

    // Chunk centre in the body-fixed frame; w is 1 when the body has seas.
    vec4 center;

    // Clearings as capsules in chunk-local metres: (a, radius), (b, blend).
    vec4 clearings[16];

};

struct ScatterMaterial {

    vec4 baseColor;

    // Base colour, normal and metallic-roughness texture indices, flags (1 cutout, 2 foliage, 4 strata: laid by position, its uv the tone of the bed and the open sky), then from bit 8 the levels under its whole texture, of which only a small copy may be bound.
    ivec4 textures;

    // Metallic, roughness, alpha cutoff, normal scale.
    vec4 params;

    // Linear mean base colour, and tiles a metre of strata.
    vec4 mean;

};

layout(std430, set = 1, binding = 0) SCATTER_RW buffer Instances { ScatterInstance instances[]; };
layout(std430, set = 1, binding = 1) SCATTER_RW buffer Visible { uvec2 visible[]; };
layout(std430, set = 1, binding = 2) SCATTER_RW buffer BlockCounts { uint blockCounts[]; };
layout(std430, set = 1, binding = 3) readonly buffer Prototypes { ScatterPrototype prototypes[]; };
layout(std430, set = 1, binding = 4) readonly buffer Rules { ScatterRule rules[]; };
layout(std430, set = 1, binding = 5) readonly buffer Layers { ScatterLayer layers[]; };
layout(std430, set = 1, binding = 6) readonly buffer Chunks { ScatterChunk chunks[]; };
layout(std430, set = 1, binding = 7) readonly buffer Blocks { ScatterBlock blocks[]; };
layout(std430, set = 1, binding = 8) readonly buffer Generations { ScatterGeneration generations[]; };

layout(std430, set = 1, binding = 9) readonly buffer Views {

    // Camera then sun cascades: six planes each.
    vec4 planes[ViewCount * 6u];

    // xyz camera in render-local space; w LOD distance scale.
    vec4 camera;

    // x views in use, y blocks, z buckets per view, w visible capacity.
    uvec4 counts;

    // x seconds, y last frame's seconds, zw how far the softest plants lean in a lull and in a gust, as a share of their height.
    vec4 time;

    // Wind direction in render-local space, w density scale.
    vec4 wind;

    // x: metres within which plants that cast no shadows of their own still cast into the first cascade, 0 for none; y: the shadow map's side in texels.
    vec4 shadows;

    // Last frame's wind direction.
    vec4 windBefore;

    // Ground axes of the gusts' noise in render-local space, in cells a metre; w last frame's leaning in a lull and in a gust.
    vec4 gustX;
    vec4 gustZ;

    // Where the camera stands in both bands of the noise, now and last frame.
    vec4 gusts;
    vec4 gustsBefore;

} views;

layout(std430, set = 1, binding = 10) SCATTER_RW buffer Buckets { uint buckets[]; };

struct DrawCommand {

    uint indexCount;
    uint instanceCount;
    uint firstIndex;
    int vertexOffset;
    uint firstInstance;

};

layout(std430, set = 1, binding = 11) SCATTER_RW buffer Commands { DrawCommand commands[]; };

// x bucket within a view, y index count, z first index, w vertex offset.
layout(std430, set = 1, binding = 12) readonly buffer Templates { ivec4 templates[]; };

// Low 16 bits what each view sees, for scatter_cull.comp alone; then the gust at the plant, now and last frame, as unorm bytes.
layout(std430, set = 1, binding = 13) SCATTER_RW buffer Visibility { uint visibility[]; };

layout(std430, set = 1, binding = 14) readonly buffer TerrainVertices { float terrainVertices[]; };

layout(std430, set = 1, binding = 17) readonly buffer Materials { ScatterMaterial materials[]; };

layout(set = 1, binding = 18) uniform sampler2D scatterTextures[384];

layout(set = 1, binding = 19) uniform sampler2DArray impostorAlbedo;
layout(set = 1, binding = 20) uniform sampler2DArray impostorNormal;

// The same, sharper, for the plants that fill most of the view: which layer each prototype has of these, or -1.
layout(set = 1, binding = 15) uniform sampler2DArray sharpAlbedo;
layout(set = 1, binding = 16) uniform sampler2DArray sharpNormal;
layout(std430, set = 1, binding = 21) readonly buffer SharpLayers { int sharpLayers[]; };

uvec3 Pcg3d(uvec3 v) {

    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;

    return v;

}

float Unit(uint bits) {

    return float(bits >> 8u) * (1.0 / 16777216.0);

}

vec2 OctEncode(vec3 n) {

    n /= abs(n.x) + abs(n.y) + abs(n.z);

    vec2 e = n.xy;

    if (n.z < 0.0) {

        e = (1.0 - abs(n.yx)) * vec2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);

    }

    return e;

}

vec3 OctDecode(vec2 e) {

    vec3 n = vec3(e, 1.0 - abs(e.x) - abs(e.y));
    float t = max(-n.z, 0.0);

    n.x += n.x >= 0.0 ? -t : t;
    n.y += n.y >= 0.0 ? -t : t;

    return normalize(n);

}

uint PackUp(vec3 n) {

    return packSnorm2x16(OctEncode(n));

}

vec3 UnpackUp(uint bits) {

    return OctDecode(unpackSnorm2x16(bits));

}

// An orthonormal frame whose y is the growth axis, turned about it by yaw.
mat3 InstanceBasis(vec3 up, float yaw) {

    vec3 helper = abs(up.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    vec3 x = normalize(cross(helper, up));
    vec3 z = cross(x, up);
    float c = cos(yaw);
    float s = sin(yaw);

    return mat3(x * c - z * s, up, x * s + z * c);

}

struct InstanceFrame {

    vec3 root;
    mat3 basis;
    float scale;
    float openSky;
    uint prototype;
    uint chunk;

    // 0..1 of the ground here under snow.
    float snow;

    // How charred a blast has left it.
    float burnt;

};

// Most a crown is drawn out tall or squat; bounding spheres grow by this so culling never clips one.
const float MaxCrownStretch = 1.15;

// Height over width of one tree against its model's, at constant volume, from the random byte its colour also draws on: no two neighbours share a silhouette.
float CrownStretch(uint kind, uint random) {

    if (kind != KindTree && kind != KindPalm && kind != KindShrub) {

        return 1.0;

    }

    float spread = kind == KindShrub ? 0.5 : 1.0;

    return pow(MaxCrownStretch, spread * (2.0 * fract(float(random) * 0.7548777 + 0.13) - 1.0));

}

// Rocks run from pebbles to cliffs, so what their levels are good for goes by the size of each.
float LodReach(uint kind, float scale) {

    return kind == KindRock ? clamp(scale, 0.15, 2.0) : 1.0;

}

// How much of one surface with the ground a plant forms: grass that takes most of the ground's colour is turf, lit and shaded as the ground is.
float Sward(uint kind, float groundTint) {

    return kind == KindGrass ? smoothstep(0.3, 0.9, groundTint) : 0.0;

}

// Height over width against the model's: turf lies low and spreads until its tufts meet.
float SwardStretch(uint kind, float groundTint) {

    return mix(1.0, 0.55, Sward(kind, groundTint));

}

#ifndef SCATTER_BAKE

// What a blast does to a plant once it gets there: nearest it leaves nothing, farther out it throws trees down away from itself, and past that they only lean.
void BlowDown(inout InstanceFrame place, uint kind, float random) {

    place.burnt = ScarSinge(place.root);

    if (kind == KindRock || kind == KindDebris || kind == KindLitter) {

        return;

    }

    for (int i = 0; i < ScarCount(); i++) {

        vec4 look = frame.scars[i * 2 + 1];
        float ball = frame.scars[i * 2].w * max(look.x, 0.2);
        vec3 off = place.root - frame.scars[i * 2].xyz;
        float away = length(off);
        float r = away / ball;

        if (r > 4.0) {

            continue;

        }

        float since = look.y - away / BlastPace;
        float gone = smoothstep(0.2, 2.5, since) * (1.0 - look.z);

        if (kind == KindGrass || kind == KindShrub) {

            place.scale *= 1.0 - gone * smoothstep(1.35, 0.85, r + 0.4 * (random - 0.5));
            continue;

        }

        place.scale *= 1.0 - gone * step(r + 0.25 * random, 0.65);

        // It falls as a mast does, slowly and then all at once.
        float fell = clamp(since / (1.6 + 1.4 * random), 0.0, 1.0);
        bool down = random < smoothstep(2.6, 1.1, r);
        float lean = fell * fell * (down ? 1.40 + 0.12 * random : 0.35 * smoothstep(4.0, 1.6, r) * (0.5 + random));
        vec3 up = normalize(place.basis[1]);
        vec3 outward = off - up * dot(off, up);
        vec3 axis = cross(up, normalize(outward + vec3(1e-3)));

        axis = normalize(axis + up * 0.35 * (random - 0.5));

        float c = cos(lean);
        float s = sin(lean);
        mat3 turned = mat3(0.0, axis.z, -axis.y, -axis.z, 0.0, axis.x, axis.y, -axis.x, 0.0);

        place.basis = (mat3(c) + s * turned + (1.0 - c) * outerProduct(axis, axis)) * place.basis;

    }

}

#endif

// Where an instance stands this frame in render-local space, sliding with its chunk's morph like the ground under it.
InstanceFrame PlaceInstance(ScatterInstance instance, uint chunkIndex, vec3 camera) {

    ScatterChunk chunk = chunks[chunkIndex];
    vec2 morphXY = unpackHalf2x16(instance.morphXY);
    vec2 morphZScale = unpackHalf2x16(instance.morphZScale);
    vec3 fine = (chunk.model * vec4(instance.position, 1.0)).xyz;
    float morph = smoothstep(chunk.morph.x, chunk.morph.y, distance(fine, camera));
    vec3 local = instance.position + vec3(morphXY, morphZScale.x) * morph;

    InstanceFrame frame;

    frame.prototype = instance.prototype & PrototypeMask;
    frame.snow = float((instance.prototype >> 10u) & 63u) / 63.0;

    uint kind = uint(prototypes[frame.prototype].info.w) & 0xFFu;
    float stretch = CrownStretch(kind, instance.tint >> 24u) * SwardStretch(kind, prototypes[frame.prototype].shading.x);
    mat3 shape = mat3(inversesqrt(stretch), 0.0, 0.0, 0.0, stretch, 0.0, 0.0, 0.0, inversesqrt(stretch));

    frame.root = (chunk.model * vec4(local, 1.0)).xyz;
    frame.basis = mat3(chunk.model) * InstanceBasis(UnpackUp(instance.up), float((instance.prototype >> 16u) & 0xFFu) * (6.28318531 / 256.0)) * shape;
    frame.scale = morphZScale.y;
    frame.openSky = float(instance.prototype >> 24u) / 255.0;
    frame.chunk = chunkIndex;
    frame.burnt = 0.0;

#ifndef SCATTER_BAKE
    if (ScarCount() > 0) {

        BlowDown(frame, uint(prototypes[frame.prototype].info.w) & 0xFFu, float(instance.tint >> 24u) / 255.0);

    }
#endif

    return frame;

}

// How far a kind of plant gives way against grass, and how quickly it swings; stones and fallen wood stay still.
vec2 WindResponse(uint kind) {

    return kind == KindGrass ? vec2(1.0) : kind == KindShrub ? vec2(0.35, 0.6) : kind == KindTree || kind == KindPalm ? vec2(0.1, 0.3) : vec2(0.0);

}

// x how far a plant of some softness leans as a share of its height, y how far its leaves flutter in metres. Plants give way ever less as the wind grows.
vec2 WindLean(vec2 lullAndGust, float gust, float softness) {

    float blow = mix(lullAndGust.x, lullAndGust.y, gust);
    float lean = blow * softness;

    return vec2(lean / (1.0 + lean), softness > 0.0 ? 0.07 * blow / (1.0 + blow) : 0.0);

}

// Bending under wind in the instance's own frame: the stem leans downwind with height, leaves flutter on top.
vec3 WindOffset(vec3 local, float height, uint wind, vec2 lean, float pace, float seconds, vec3 windLocal, float phaseSeed) {

    vec4 w = unpackUnorm4x8(wind);
    float branch = w.x;
    float leaf = w.y;
    float phase = w.z * 6.28318531 + phaseSeed;
    float along = clamp(local.y / max(height, 0.1), 0.0, 1.25);

    // Neighbours feel the same gust, but each swings across it at a rate of its own.
    float swing = 0.19 * sin(seconds * pace * mix(4.7, 8.1, fract(phaseSeed * 7.31)) + phaseSeed);

    // Stems bend quadratically, so their base stays put.
    vec3 offset = (windLocal + vec3(-windLocal.z, 0.0, windLocal.x) * swing) * (lean.x * along * along * height);

    offset += windLocal * branch * lean.x * height * 0.2 * sin(seconds * 2.9 + phase);
    offset += vec3(sin(seconds * 9.0 + phase * 3.0), cos(seconds * 11.0 + phase * 2.0), sin(seconds * 7.0 + phase)) * leaf * lean.y;

    // Keep the bent length close to the rest length so tops dip rather than stretch.
    offset.y -= dot(offset.xz, offset.xz) / max(2.0 * max(local.y, 0.05), 0.1);

    return offset;

}

// Dither in [0, 1) that differs per pixel and per frame, so temporal accumulation turns screen-door fades into blends.
float FadeNoise(vec2 pixel, float seconds) {

    vec2 p = pixel + vec2(47.0, 17.0) * fract(seconds * 7.0);

    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));

}

// A crown is a cloud of leaves, not a shell: at its silhouette the leaves still face every way, so no Fresnel mirror forms there.
vec3 LeafNormal(vec3 n, vec3 v) {

    return normalize(n + v * max(0.6 - dot(n, v), 0.0));

}

// A far layer fades in over the start of its band while the near layer it takes over from fades out.
float LayerFadeIn(ScatterLayer layer, float distanceToCamera) {

    return layer.params.z > 0.0 ? smoothstep(layer.params.z, layer.params.z * 1.15, distanceToCamera) : 1.0;

}

// Shares a layer keeps at its far end: of trees in a near layer, and of grass in a near and in a far layer.
const float TreeThinned = 0.4;
const float GrassThinned = 0.35;
const float FarGrassThinned = 0.5;

// Value noise in a plant's own frame, 0..1.
float LocalNoise(vec3 p) {

    vec3 cell = floor(p);
    vec3 f = p - cell;
    uvec3 base = uvec3(ivec3(cell) + ivec3(1 << 20));

    f = f * f * (3.0 - 2.0 * f);

    vec4 low = vec4(Unit(Pcg3d(base).x), Unit(Pcg3d(base + uvec3(1u, 0u, 0u)).x), Unit(Pcg3d(base + uvec3(0u, 1u, 0u)).x), Unit(Pcg3d(base + uvec3(1u, 1u, 0u)).x));
    vec4 high = vec4(Unit(Pcg3d(base + uvec3(0u, 0u, 1u)).x), Unit(Pcg3d(base + uvec3(1u, 0u, 1u)).x), Unit(Pcg3d(base + uvec3(0u, 1u, 1u)).x), Unit(Pcg3d(base + uvec3(1u)).x));
    vec4 at = mix(low, high, f.z);

    return mix(mix(at.x, at.y, f.x), mix(at.z, at.w, f.x), f.y);

}

// What a storm drove onto one side, in the world's axes as every trunk of a wood shows it.
const vec3 Driven = vec3(0.62, 0.31, -0.72);

const vec3 SnowAlbedo = vec3(0.82, 0.86, 0.92);

// 0..1 of a surface under snow. Facing is how far it looks up, or for leaves how level their spray lies, less than zero seen from below; n is its normal in the world, p a place in the plant's own frame.
float SnowOn(float snow, bool leaves, float facing, vec3 n, vec3 p) {

    if (snow <= 0.0) {

        return 0.0;

    }

    float broad = LocalNoise(p * (leaves ? 2.3 : 1.7));
    float fine = LocalNoise(p * (leaves ? 11.0 : 9.0) + 17.0);
    float ragged = 0.6 * broad + 0.4 * fine - 0.5;

    // Boughs carry it where they look up; it lies on wood and stone wherever it is not too steep, and sticks to the side it was driven at.
    float lying = leaves ? smoothstep(0.3, 0.62, facing + 0.9 * ragged) : smoothstep(0.42, 0.6, facing + 0.6 * ragged);
    float driven = leaves ? 0.0 : smoothstep(0.32, 0.48, dot(n, normalize(Driven)) * 0.55 + 1.15 * ragged);

    return clamp(max(lying, 0.92 * driven) * smoothstep(0.0, 0.6, snow), 0.0, 1.0);

}

// Trees and grass thin to a stable subset with distance, the survivors growing by the inverse root of the share kept, so the ground stays as covered by ever fewer plants: thinned without growing, the grass emptied a few tens of metres out, and filled at full density instead it took half the frame.
float DistanceThinning(uint kind, ScatterLayer layer, float distanceToCamera) {

    float range = layer.params.x;
    bool far = layer.params.z > 0.0;

    if ((kind == KindTree || kind == KindPalm) && !far) {

        return mix(1.0, TreeThinned, smoothstep(0.35 * range, range, distanceToCamera));

    }

    if (kind == KindGrass) {

        return far ? mix(1.0, FarGrassThinned, smoothstep(layer.params.z, range, distanceToCamera)) : mix(1.0, GrassThinned, smoothstep(0.25 * range, range, distanceToCamera));

    }

    return 1.0;

}

// A near layer's last stretch of range is a far layer's first, measured from its start: each keeps a stable subset there, so one hands over to the other instead of both switching at a line.
const float HandoverShare = 0.85;

float Handover(ScatterLayer layer, float distanceToCamera) {

    float leaving = 1.0 - smoothstep(HandoverShare * layer.params.x, layer.params.x, distanceToCamera);

    return layer.params.z > 0.0 ? leaving * smoothstep(layer.params.z, layer.params.z / HandoverShare, distanceToCamera) : leaving;

}

// Height, as a share of the model's, that leaf cards bend their normals away from: palms carry their crown at the top of a bare trunk.
float CrownCentre(uint kind) {

    return kind == KindPalm ? 0.88 : 0.62;

}

// Per-instance colour: brightness and a yellow-green to blue-green hue from two values drawn off one random byte, so no two neighbours match.
vec3 InstanceVariation(vec3 albedo, float random, float amount) {

    float bright = (random - 0.5) * 2.0 * amount;
    float hue = (fract(random * 61.7 + 0.31) - 0.5) * 2.0 * amount;

    return albedo * vec3(1.0 + 0.5 * hue, 1.0 + 0.08 * hue, 1.0 - 0.45 * hue) * (1.0 + 0.35 * bright);

}
