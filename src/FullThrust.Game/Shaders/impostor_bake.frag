#version 450

#extension GL_EXT_nonuniform_qualifier : require

#define SCATTER_BAKE
#include "scatter_common.glsl"

layout(location = 0) in vec3 vPosition;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in uint vMaterial;
layout(location = 4) in float vOcclusion;

layout(location = 0) out vec4 outAlbedo;
layout(location = 1) out vec4 outNormal;

layout(push_constant) uniform Push {

    mat4 viewProjection;
    vec4 axis;
    vec4 center;
    ivec4 kind;

} pc;

void main() {

    ScatterMaterial material = materials[vMaterial];
    vec4 base = material.baseColor * texture(scatterTextures[nonuniformEXT(material.textures.x)], vUv);

    // Frames are small, so leaves sample deep mips; the boost keeps crowns as full as the near model draws them.
    ivec2 bound = textureSize(scatterTextures[nonuniformEXT(material.textures.x)], 0);
    float level = textureQueryLod(scatterTextures[nonuniformEXT(material.textures.x)], vUv).x + float((material.textures.w >> 8) - findMSB(max(bound.x, bound.y)));

    if ((material.textures.w & 1) != 0 && base.a * (1.0 + max(level, 0.0) * 0.45) < material.params.z) {

        discard;

    }

    // The bake projection keeps y up to match the atlas, which mirrors the winding.
    // Foliage normals already point out of the crown, whichever side of a card is seen.
    bool foliage = (material.textures.w & 2) != 0;
    vec3 n = normalize(foliage || !gl_FrontFacing ? vNormal : -vNormal);

    float depth = dot(vPosition - pc.center.xyz, pc.axis.xyz) / pc.axis.w;

    // Square-root encoding keeps dark foliage from banding in eight bits.
    outAlbedo = vec4(sqrt(clamp(base.rgb, 0.0, 1.0)), 1.0);
    outNormal = vec4(OctEncode(n) * 0.5 + 0.5, clamp(depth * 0.5 + 0.5, 0.0, 1.0), vOcclusion);

}
