#version 450

#extension GL_EXT_nonuniform_qualifier : require

#include "common.glsl"
#include "scatter_common.glsl"
#include "scatter_push.glsl"

layout(location = 0) in vec3 vWorldPosition;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec4 vTangent;
layout(location = 3) in vec2 vUv;
layout(location = 4) flat in uint vMaterial;
layout(location = 5) in float vOcclusion;
layout(location = 6) flat in vec4 vTint;
layout(location = 7) flat in vec4 vShading;
layout(location = 8) flat in vec2 vFade;
layout(location = 9) flat in vec3 vUp;

layout(location = 0) out vec4 outColor;

// The depth prepass already settled which leaf covers each pixel, so hidden ones are rejected before shading.
layout(early_fragment_tests) in;

#include "scatter_surface.glsl"

void main() {

    ScatterMaterial material = materials[vMaterial];
    vec4 base;

    // Only pixels the prepass covered get here; a coarse fragment asking again would drop its neighbours too.
    ScatterCoverage(material, base);

    // Foliage normals already point out of the crown, whichever side of a card is seen.
    vec3 geometric = normalize(gl_FrontFacing || (material.textures.w & 2) != 0 ? vNormal : -vNormal);
    vec3 n = geometric;

    if (material.textures.y >= 0) {

        vec3 t = vTangent.xyz - n * dot(n, vTangent.xyz);

        if (dot(t, t) > 1e-8) {

            t = normalize(t);

            vec3 b = cross(n, t) * (vTangent.w < 0.0 ? -1.0 : 1.0);
            vec3 tangentNormal = UnpackNormal(texture(scatterTextures[nonuniformEXT(material.textures.y)], vUv).xy);

            tangentNormal.xy *= material.params.w;
            n = normalize(mat3(t, b, n) * tangentNormal);

        }

    }

    float sward = Sward(uint(vShading.w), vShading.x);

    n = normalize(mix(n, vUp, 0.85 * sward));

    Surface s;

    s.albedo = Charred(ScatterAlbedo(base.rgb, material, distance(vWorldPosition, frame.cameraPosition.xyz)), ScarSinge(vWorldPosition));
    s.metallic = material.params.x;
    s.roughness = material.params.y;

    if (material.textures.z >= 0) {

        vec4 mr = texture(scatterTextures[nonuniformEXT(material.textures.z)], vUv);

        s.metallic *= mr.b;
        s.roughness *= mr.g;

    }

    s.occlusion = mix(vOcclusion * ScreenOcclusion(gl_FragCoord.xy, s.albedo), 1.0, 0.6 * sward);
    s.emissive = vec3(0.0);
    // Rounded crown normals turn grazing at silhouettes; leaves there scatter light rather than mirror the sky.
    bool leaves = (material.textures.w & 2) != 0;

    s.reflectance = leaves ? 0.02 : 0.04;
    s.roughness = leaves ? max(s.roughness, 0.85) : s.roughness;
    s.geometricNormal = geometric;
    s.relief = 0.0;

    // Without air the rocks wear the same dust as the ground.
    s.regolith = Airless() ? 1.0 : 0.0;
    s.albedo *= Airless() ? AirlessRock : 1.0;
    s.probe = 0.0;

    vec3 v = normalize(frame.cameraPosition.xyz - vWorldPosition);

    if (leaves && sward == 0.0) {

        n = LeafNormal(n, v);

    }

    // Cards light from whichever side faces the sun, so the shadow test uses the lit side too.
    vec3 shadowNormal = (material.textures.w & 2) != 0 && dot(geometric, frame.sunDirection.xyz) < 0.0 ? -geometric : geometric;
    
    // Contact shadows of blade on blade would turn a lawn black.
    float shadow = sward > 0.4 ? CascadeSunShadow(vWorldPosition, vUp) : SunShadow(vWorldPosition, shadowNormal);
    vec3 radiance = ShadeSurface(s, vWorldPosition, n, v, shadow);

    if ((material.textures.w & 2) != 0) {

        radiance += FoliageTransmission(s.albedo, n, v, shadow, vWorldPosition) * vShading.y;

    }

    outColor = SceneOutput(radiance, vWorldPosition, gl_FragCoord.xy);

}
