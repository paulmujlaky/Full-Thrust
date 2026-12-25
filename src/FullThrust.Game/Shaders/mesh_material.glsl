// Mirrors MaterialUniforms in the model library.
layout(set = 1, binding = 0) uniform Material {

    vec4 baseColor;
    vec4 emissive;
    vec4 params;
    vec4 flags;

    // Authored finish: x clear coat, y its roughness, z anisotropy, w soot; and x weathering, y frost, z hexagonal tiles across the texture.
    vec4 layers;
    vec4 wear;

} material;

layout(set = 1, binding = 1) uniform sampler2D baseColorMap;
