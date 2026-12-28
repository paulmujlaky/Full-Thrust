// Mirrors TerrainPush in Terrain/TerrainRenderer.cs.
struct TerrainChunk {

    mat4 model;

    // xyz: chunk centre modulo NearDetailPeriod; w: level shown plus one, or minus the canopy reach.
    vec4 detail;

    // xyz: chunk centre in the body-fixed frame; w: shadow cascade for the shadow vertex shader.
    vec4 center;

    // x: the body's slot in the terrain material uniforms, with the detail page in bits 8-19 and its cube face in bits 20-22; y: the chunk's place among those drawn; z: its first vertex; w: the chunk centre's metres above the reference sphere, as a float's bits.
    ivec4 body;

    // x, y: camera distances between which a vertex slides from its own level's surface onto its parent's; z: the body's radius in metres; w: metres between the chunk's vertices.
    vec4 morph;

};

#ifdef TERRAIN_DEFERRED

// The chunk under this pixel.
TerrainChunk pc;

#else

layout(push_constant) uniform Push {

    TerrainChunk chunk;

} push;

#define pc push.chunk

#endif

// 0 near the camera, 1 where the next coarser level takes over, so neighbouring levels always meet.
float TerrainMorph(vec3 position) {

    vec3 world = (pc.model * vec4(position, 1.0)).xyz;

    return smoothstep(pc.morph.x, pc.morph.y, distance(world, frame.cameraPosition.xyz));

}

// Must match TerrainRenderer.DetailPeriod and NearDetailPeriod.
const float DetailPeriod = 65536.0;
const float NearDetailPeriod = 4096.0;

int TerrainSlot() {

    return pc.body.x & 255;

}

// Chunk centre modulo DetailPeriod, from the near remainder and the page above it.
vec3 TerrainDetailOrigin() {

    ivec3 page = (ivec3(pc.body.x) >> ivec3(8, 12, 16)) & 15;

    return pc.detail.xyz + vec3(page) * NearDetailPeriod;

}
