#version 450

#include "common.glsl"
#include "terrain_push.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in uint inColor;
layout(location = 3) in uint inMaterials0;
layout(location = 4) in uint inMaterials1;
layout(location = 5) in vec2 inShore;
layout(location = 6) in vec3 inMorphPosition;
layout(location = 7) in vec3 inMorphNormal;
layout(location = 8) in vec2 inMorphShore;
layout(location = 9) in float inCanopy;
layout(location = 10) in uint inCover;
layout(location = 11) in uint inMorphColor;
layout(location = 12) in uint inMorphMaterials0;
layout(location = 13) in uint inMorphMaterials1;
layout(location = 14) in float inMorphCanopy;

layout(location = 0) out vec3 vWorldPosition;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec4 vSurface;
layout(location = 3) out vec3 vDetail;
layout(location = 4) out vec2 vShore;
layout(location = 5) out vec3 vUp;
layout(location = 6) out vec3 vBodyNormal;
layout(location = 7) out vec4 vWeights0;
layout(location = 8) out vec4 vWeights1;
layout(location = 9) out float vCanopy;
layout(location = 10) out vec4 vClip;
layout(location = 11) out vec4 vPreviousClip;

// Body-fixed metres modulo NearDetailPeriod, precise enough for millimetre detail textures.
layout(location = 12) out vec3 vNear;

layout(location = 13) flat out uint vCover;

// Metres above the body's reference radius, good to a fraction of a metre: enough to tell a lake's level surface from the sea floor.
layout(location = 14) out float vAltitude;

layout(location = 15) out float vMorph;

// The depth prepass runs this shader too, and the opaque pass must reproduce its depth exactly.
invariant gl_Position;

void main() {

    float morph = TerrainMorph(inPosition);
    vec2 shore = inShore + inMorphShore * morph;
    vec3 position = inPosition + inMorphPosition * morph;
    vec3 normal = normalize(inNormal + inMorphNormal * morph);

    vec4 world = pc.model * vec4(position, 1.0);

    gl_Position = frame.viewProjection * world;

    vWorldPosition = world.xyz;
    vNormal = mat3(pc.model) * normal;
    vSurface = mix(unpackUnorm4x8(inColor), unpackUnorm4x8(inMorphColor), morph);
    vDetail = TerrainDetailOrigin() + position;
    vNear = pc.detail.xyz + position;
    vShore = shore;
    vBodyNormal = normal;
    vWeights0 = mix(unpackUnorm4x8(inMaterials0), unpackUnorm4x8(inMorphMaterials0), morph);
    vWeights1 = mix(unpackUnorm4x8(inMaterials1), unpackUnorm4x8(inMorphMaterials1), morph);
    vCanopy = mix(inCanopy, inMorphCanopy, morph);
    vCover = inCover;
    vMorph = morph;

    // Radial direction from the body centre: water is flat however the ground under it slopes.
    vec3 fromCentre = pc.center.xyz + position;

    vUp = mat3(pc.model) * normalize(fromCentre);

    // Compute altitude from the un-morphed sphere vertex so parent-chord sag never oscillates between even and odd vertices.
    vec3 onSphere = pc.center.xyz + inPosition;
    float radius = pc.morph.z;
    float r = length(onSphere);

    vAltitude = (dot(onSphere, onSphere) - radius * radius) / (r + radius);

    vClip = frame.unjitteredViewProjection * world;
    vPreviousClip = frame.previousViewProjection * vec4(PreviousTerrainPosition(TerrainSlot(), world.xyz), 1.0);

}
