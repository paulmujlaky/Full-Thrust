// Rebuilds what terrain.vert would have passed down from the triangle the depth prepass saw at each pixel. Triangles a few pixels across would shade whole quads each; this way a pixel is shaded once.

layout(set = 2, binding = 0) uniform usampler2D groundIds;
layout(std430, set = 2, binding = 1) readonly buffer TerrainVertices { uint terrainVertices[]; };
layout(std430, set = 2, binding = 2) readonly buffer TerrainIndices { uint terrainIndices[]; };
layout(std430, set = 2, binding = 3) readonly buffer TerrainChunks { TerrainChunk terrainChunks[]; };

// The ground's textures, one layer a chunk slot. Written by TerrainMapBuilder.cs, which names what each holds.
layout(set = 2, binding = 4) uniform sampler2DArray groundNormals;
layout(set = 2, binding = 5) uniform sampler2DArray groundSoils;
layout(set = 2, binding = 6) uniform sampler2DArray groundCrags;
layout(set = 2, binding = 7) uniform sampler2DArray groundGrowth;
layout(set = 2, binding = 8) uniform sampler2DArray groundPaving;
layout(set = 2, binding = 9) uniform sampler2DArray groundTones;

// Mirrors TerrainVertex in FullThrust.Core/Terrain/TerrainChunkBuilder.cs.
const uint VertexWords = 22u;
const uint ChunkQuads = 32u;
const uint ChunkVertices = 1221u;

// Mirror TerrainMapBuilder.cs, and ToneReach in TerrainPalette.cs.
const float MapTexels = 128.0;
const float MapBorder = 4.0;
const float MapShoreReach = 8.0;

// TerrainMapBuilder.PavingReach.
const float MapPavingReach = 5.0;
const float MapToneReach = 2.8;

vec3 vWorldPosition;
vec3 vNormal;
vec3 vDetail;
vec2 vShore;
vec3 vUp;
vec3 vBodyNormal;
vec3 vNear;
uvec3 vCovers;
vec3 vShare;
float vAltitude;
float vMorph;

// Metres of the nearest water surface: zero for the sea.
float vWaterLevel;

// From GroundHorizon.cs: how far the land round about lets the sky light this place, and 0..1 of the rock that cliffs above shed on it.
float vOpenSky;
float vRockfall;

// Where in the chunk's textures this pixel lies, and the level of them it takes.
vec3 vPlace;
float vPlaceLevel;

// From the textures, by FetchGround. The body-fixed normal, the palette's channels, the canopy, the ground's colour over the palette's, and signed metres to the water's edge.
vec3 vMapNormal;
vec4 vWeights0;
vec4 vWeights1;
float vCanopy;
vec3 vTone;
float vAcross;

// Metres inside asphalt and concrete, as far as the textures tell.
vec2 vPaving;

// 0..1 of the sea's floor that is mud rather than sand.
float vMud;

// What a step of one pixel across and down the screen adds to the body-fixed position and the altitude, along this pixel's own triangle.
vec3 surfaceDx;
vec3 surfaceDy;
float altitudeStep;

// Pixels a fragment covers across and down, and the one it is shaded at. Where that is several they take turns, so that over a few frames a coarse tile settles to what full shading would average to.
vec2 coarse;
vec2 shadedAt;

// Zero across and down where the neighbouring fragment shows other ground, as past a ridge: differences to it are no slope.
vec2 joined;

float VertexFloat(uint i) {

    return uintBitsToFloat(terrainVertices[i]);

}

vec3 VertexVector(uint i) {

    return vec3(VertexFloat(i), VertexFloat(i + 1u), VertexFloat(i + 2u));

}

uint GroundId(ivec2 pixel) {

    return texelFetch(groundIds, min(pixel, ivec2(frame.viewport.xy) - 1), 0).r;

}

float Cross(vec2 a, vec2 b) {

    return a.x * b.y - a.y * b.x;

}

// Where a vertex stands in its chunk, 0..1 each way; the skirts hang from the edges, in the order TerrainChunkBuilder lays them.
vec2 VertexPlace(uint vertex) {

    const uint side = ChunkQuads + 1u;

    if (vertex >= side * side) {

        uint edge = vertex / side - side;
        uint k = vertex % side;

        return vec2(edge == 0u ? uvec2(k, 0u) : edge == 1u ? uvec2(k, ChunkQuads) : edge == 2u ? uvec2(0u, k) : uvec2(ChunkQuads, k)) / float(ChunkQuads);

    }

    return vec2(vertex % side, vertex / side) / float(ChunkQuads);

}

// Metres between the texels read here.
float GroundTexel() {

    return pc.morph.w * float(ChunkQuads) / MapTexels * exp2(vPlaceLevel);

}

// Reads the ground's textures under the pixel FetchTerrain found. Watered tells a body with a sea from an airless one.
void FetchGround(bool watered) {

    vec2 tilt = textureLod(groundNormals, vPlace, vPlaceLevel).rg * (255.0 / 127.0) - 128.0 / 127.0;

    tilt *= 0.4 + 0.6 * abs(tilt);

    vec3 up = normalize(pc.center.xyz + vNear - pc.detail.xyz);
    int face = pc.body.x >> 20 & 7;
    vec3 axis = face == 0 ? vec3(0.0, 0.0, -1.0) : face == 1 ? vec3(0.0, 0.0, 1.0) : face == 5 ? vec3(-1.0, 0.0, 0.0) : vec3(1.0, 0.0, 0.0);
    vec3 across = normalize(axis - up * dot(up, axis));

    vMapNormal = normalize(across * tilt.x + cross(up, across) * tilt.y + up * sqrt(max(1.0 - dot(tilt, tilt), 0.01)));

    vec2 crags = textureLod(groundCrags, vPlace, vPlaceLevel).rg;

    if (!watered) {

        vWeights0 = vec4(0.0, 0.0, max(1.0 - crags.r - crags.g, 0.0), 0.0);
        vWeights1 = vec4(0.0, 0.0, crags);
        vCanopy = 0.0;
        vTone = vec3(1.0);
        vAcross = 1e6;
        vPaving = vec2(-1e6);

        return;

    }

    vec2 soils = textureLod(groundSoils, vPlace, vPlaceLevel).rg;
    vec2 growth = textureLod(groundGrowth, vPlace, vPlaceLevel).rg;

    vCanopy = growth.r;
    vPaving = (textureLod(groundPaving, vPlace, vPlaceLevel).rg * (255.0 / 127.0) - 128.0 / 127.0) * max(MapShoreReach * pc.morph.w * float(ChunkQuads) / MapTexels, MapPavingReach);

    vec4 tone = textureLod(groundTones, vPlace, max(vPlaceLevel - 1.0, 0.0));

    vTone = exp2((tone.rgb - 0.5) * (2.0 * log2(MapToneReach)));

    // Past the reach of the textures the vertices know how far the water is.
    float edge = growth.g * (255.0 / 127.0) - 128.0 / 127.0;

    vAcross = edge * MapShoreReach * pc.morph.w * float(ChunkQuads) / MapTexels;
    vAcross = mix(vAcross, max(vAcross, vShore.y), smoothstep(0.6, 0.95, edge));

    // Under the sea the second soil is a lagoon's mud, half filtered away at the very shore, and must not reach its dry side.
    vMud = vAcross < 0.0 ? smoothstep(0.05, 0.45, soils.g) : 0.0;
    soils.g *= vWaterLevel < 0.15 ? smoothstep(0.0, GroundTexel(), vAcross) : 1.0;

    // The sand along the sea is laid here: it is often thinner than a texel. Under water there is always some.
    float beach = vWaterLevel < 0.15 && vAcross < 90.0 ? max(tone.a, smoothstep(0.0, -5.0, vAcross) * smoothstep(0.6, 0.1, vAltitude)) * smoothstep(45.0, 22.0, vAcross) * smoothstep(7.0, 4.0, vAltitude) * smoothstep(0.05, 0.02, 1.0 - dot(vMapNormal, up)) : 0.0;
    float plain = max(1.0 - soils.r - soils.g - crags.r - crags.g, 0.0);
    float kept = 1.0 - beach * (1.0 - crags.r);

    vWeights0 = vec4(plain * kept, soils * kept, 0.0);
    vWeights1 = vec4(crags.r, crags.g * kept, 0.0, 0.0);
    vWeights0.w = max(1.0 - dot(vWeights0.xyz, vec3(1.0)) - vWeights1.x - vWeights1.y, 0.0);

}

// False where neither this fragment nor its quad shows terrain.
bool FetchTerrain() {

    // Where the shading rate is coarse a fragment covers several pixels, any of which may be the only one showing terrain.
    coarse = round(abs(vec2(dFdx(gl_FragCoord.x), dFdy(gl_FragCoord.y))));

    ivec2 corner = ivec2(gl_FragCoord.xy - 0.5 * coarse + 0.25);
    ivec2 span = ivec2(coarse);
    int turn = int(frame.outputSize.w) & 3;
    ivec2 chosen = corner + ivec2(turn & 1, (turn ^ (turn >> 1)) & 1) * (span - 1);
    uint id = GroundId(chosen);

    shadedAt = vec2(chosen) + 0.5;

    for (int i = 0; i < span.x * span.y && id == 0u; i++) {

        id = GroundId(corner + ivec2(i % span.x, i / span.x));

    }

    uint across = subgroupQuadSwapHorizontal(id);
    uint down = subgroupQuadSwapVertical(id);
    uint opposite = subgroupQuadSwapDiagonal(id);

    // A fragment without terrain still runs beside one with it, on the neighbour's plane, for its derivatives.
    if (id == 0u) {

        id = across != 0u ? across : down != 0u ? down : opposite;

        if (id == 0u) {

            return false;

        }

        demote;

    }

    id--;
    pc = terrainChunks[id >> 12];

    uint firstIndex = (id & 4095u) * 3u;
    uint words[3];
    vec3 positions[3];
    vec3 morphs;
    vec3 altitudes;
    mat3x2 places;
    vec2 q[3];
    vec3 w;
    vec2 ndc = shadedAt * frame.viewport.zw * 2.0 - 1.0;

    for (int i = 0; i < 3; i++) {

        uint index = firstIndex + uint(i);
        uint vertex = (terrainIndices[index >> 1] >> ((index & 1u) * 16u)) & 0xffffu;

        words[i] = (uint(pc.body.z) + vertex) * VertexWords;
        places[i] = VertexPlace(vertex);

        vec3 position = VertexVector(words[i]);

        morphs[i] = TerrainMorph(position);
        positions[i] = position + VertexVector(words[i] + 11u) * morphs[i];

        vec3 onSphere = pc.center.xyz + position;

        altitudes[i] = (dot(onSphere, onSphere) - pc.morph.z * pc.morph.z) / (length(onSphere) + pc.morph.z);

        vec4 clip = frame.viewProjection * (pc.model * vec4(positions[i], 1.0));

        // Measured from the pixel, so the small areas below are not differences of large ones.
        q[i] = clip.xy - ndc * clip.w;
        w[i] = clip.w;

    }

    vec3 areas = vec3(Cross(q[1], q[2]), Cross(q[2], q[0]), Cross(q[0], q[1]));
    float whole = areas.x + areas.y + areas.z;
    float inverse = abs(whole) > 1e-30 ? 1.0 / whole : 0.0;
    vec3 share = areas * inverse;

    vec2 texel = 2.0 * frame.viewport.zw;
    vec3 areasDx = texel.x * vec3(w[2] * q[1].y - w[1] * q[2].y, w[0] * q[2].y - w[2] * q[0].y, w[1] * q[0].y - w[0] * q[1].y);
    vec3 areasDy = texel.y * vec3(w[1] * q[2].x - w[2] * q[1].x, w[2] * q[0].x - w[0] * q[2].x, w[0] * q[1].x - w[1] * q[0].x);

    vec3 shareDx = (areasDx - share * (areasDx.x + areasDx.y + areasDx.z)) * inverse;
    vec3 shareDy = (areasDy - share * (areasDy.x + areasDy.y + areasDy.z)) * inverse;

    // A fragment's centre may lie off its triangle, but not so far that a plane seen edge on throws it away.
    share.xy = clamp(share.xy, -2.0, 3.0);
    share.z = 1.0 - share.x - share.y;

    mat3 corners = mat3(positions[0], positions[1], positions[2]);
    vec3 position = corners * share;
    vec3 bodyNormal = vec3(0.0);

    surfaceDx = corners * shareDx;
    surfaceDy = corners * shareDy;
    altitudeStep = abs(dot(altitudes, shareDx)) + abs(dot(altitudes, shareDy));

    vShore = vec2(0.0);
    vWaterLevel = 0.0;

    vec2 horizon = vec2(0.0);

    for (int i = 0; i < 3; i++) {

        uint at = words[i];
        float morph = morphs[i];

        bodyNormal += share[i] * normalize(VertexVector(at + 3u) + VertexVector(at + 14u) * morph);
        vShore += share[i] * (vec2(VertexFloat(at + 9u), VertexFloat(at + 10u)) + vec2(VertexFloat(at + 17u), VertexFloat(at + 18u)) * morph);
        vWaterLevel += share[i] * VertexFloat(at + 21u);

        vec4 seen = unpackUnorm4x8(terrainVertices[at + 19u]);

        horizon += share[i] * mix(seen.xy, seen.zw, morph);

    }

    horizon = clamp(horizon, 0.0, 1.0);
    vOpenSky = horizon.x;
    vRockfall = horizon.y;

    vCovers = uvec3(terrainVertices[words[0] + 20u], terrainVertices[words[1] + 20u], terrainVertices[words[2] + 20u]) & 255u;
    vShare = share;
    vMorph = dot(morphs, share);
    vAltitude = dot(altitudes, share);
    vPlace = vec3((clamp(places * share, 0.0, 1.0) * MapTexels + MapBorder) / (MapTexels + 2.0 * MapBorder), float(uint(pc.body.z) / ChunkVertices));

    // Seen at a slant a pixel is long and thin, and gets what lies between its sides. By the time the parent takes over the textures have gone down a level, to match its own.
    vec2 spans = vec2(dot(surfaceDx, surfaceDx), dot(surfaceDy, surfaceDy));
    float footprint = frame.outputSize.z * sqrt(sqrt(max(min(spans.x, spans.y), 0.02 * max(spans.x, spans.y)) * max(spans.x, spans.y)));

    vPlaceLevel = max(log2(max(footprint * MapTexels / (pc.morph.w * float(ChunkQuads)), 1e-3)), vMorph);
    vPlaceLevel = clamp(vPlaceLevel, 0.0, 2.0);

    vBodyNormal = bodyNormal;
    vNormal = mat3(pc.model) * bodyNormal;
    vWorldPosition = (pc.model * vec4(position, 1.0)).xyz;
    vUp = mat3(pc.model) * normalize(pc.center.xyz + position);
    vDetail = TerrainDetailOrigin() + position;
    vNear = pc.detail.xyz + position;

    vec3 worldDx = mat3(pc.model) * surfaceDx;
    vec3 worldDy = mat3(pc.model) * surfaceDy;
    vec3 besideDx = dFdx(vWorldPosition) / coarse.x - worldDx;
    vec3 besideDy = dFdy(vWorldPosition) / coarse.y - worldDy;

    joined = vec2(lessThan(vec2(dot(besideDx, besideDx), dot(besideDy, besideDy)), 16.0 * vec2(dot(worldDx, worldDx), dot(worldDy, worldDy))));

    return true;

}
