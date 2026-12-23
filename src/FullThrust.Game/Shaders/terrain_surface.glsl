// Rebuilds what terrain.vert would have passed down from the triangle the depth prepass saw at each pixel. Triangles a few pixels across would shade whole quads each; this way a pixel is shaded once.

layout(set = 2, binding = 0) uniform usampler2D groundIds;
layout(std430, set = 2, binding = 1) readonly buffer TerrainVertices { uint terrainVertices[]; };
layout(std430, set = 2, binding = 2) readonly buffer TerrainIndices { uint terrainIndices[]; };
layout(std430, set = 2, binding = 3) readonly buffer TerrainChunks { TerrainChunk terrainChunks[]; };

// Mirrors TerrainVertex in FullThrust.Core/Terrain/TerrainChunkBuilder.cs.
const uint VertexWords = 25u;

vec3 vWorldPosition;
vec3 vNormal;
vec4 vSurface;
vec3 vDetail;
vec2 vShore;
vec3 vUp;
vec3 vBodyNormal;
vec4 vWeights0;
vec4 vWeights1;
float vCanopy;
vec3 vNear;
uint vCover;
float vAltitude;
float vMorph;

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
    vec2 q[3];
    vec3 w;
    vec2 ndc = shadedAt * frame.viewport.zw * 2.0 - 1.0;

    for (int i = 0; i < 3; i++) {

        uint index = firstIndex + uint(i);
        uint vertex = (terrainIndices[index >> 1] >> ((index & 1u) * 16u)) & 0xffffu;

        words[i] = (uint(pc.body.z) + vertex) * VertexWords;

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

    vSurface = vec4(0.0);
    vWeights0 = vec4(0.0);
    vWeights1 = vec4(0.0);
    vShore = vec2(0.0);
    vCanopy = 0.0;

    for (int i = 0; i < 3; i++) {

        uint at = words[i];
        float morph = morphs[i];

        bodyNormal += share[i] * normalize(VertexVector(at + 3u) + VertexVector(at + 14u) * morph);
        vSurface += share[i] * mix(unpackUnorm4x8(terrainVertices[at + 6u]), unpackUnorm4x8(terrainVertices[at + 21u]), morph);
        vWeights0 += share[i] * mix(unpackUnorm4x8(terrainVertices[at + 7u]), unpackUnorm4x8(terrainVertices[at + 22u]), morph);
        vWeights1 += share[i] * mix(unpackUnorm4x8(terrainVertices[at + 8u]), unpackUnorm4x8(terrainVertices[at + 23u]), morph);
        vShore += share[i] * (vec2(VertexFloat(at + 9u), VertexFloat(at + 10u)) + vec2(VertexFloat(at + 17u), VertexFloat(at + 18u)) * morph);
        vCanopy += share[i] * mix(VertexFloat(at + 19u), VertexFloat(at + 24u), morph);

    }

    vCover = terrainVertices[words[0] + 20u];
    vMorph = dot(morphs, share);
    vAltitude = dot(altitudes, share);
    vSurface = clamp(vSurface, 0.0, 1.0);
    vWeights0 = max(vWeights0, 0.0);
    vWeights1 = max(vWeights1, 0.0);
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
