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
layout(location = 12) in vec3 vLocal;
layout(location = 13) in vec3 vLocalNormal;
layout(location = 14) flat in float vSnow;
layout(location = 15) flat in vec3 vAxisX;
layout(location = 16) flat in vec3 vAxisZ;

layout(location = 0) out vec4 outColor;

// The depth prepass already settled which leaf covers each pixel, so hidden ones are rejected before shading.
layout(early_fragment_tests) in;

#include "scatter_surface.glsl"
#include "strata.glsl"

void main() {

    ScatterMaterial material = materials[vMaterial];
    vec4 base;

    // Only pixels the prepass covered get here; a coarse fragment asking again would drop its neighbours too.
    ScatterCoverage(material, base);

    vec3 spray = normalize(cross(dFdx(vWorldPosition), dFdy(vWorldPosition)) + vec3(1e-9));

    bool strata = (material.textures.w & 4) != 0;

    // Foliage normals already point out of the crown, whichever side of a card is seen.
    vec3 geometric = normalize(gl_FrontFacing || (material.textures.w & 2) != 0 ? vNormal : -vNormal);
    vec3 n = geometric;

    if (material.textures.y >= 0 && !strata) {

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

    if (strata) {

        Bedded rock = StrataSurface(material);

        s.albedo = Charred(rock.albedo, ScarSinge(vWorldPosition));
        s.roughness = rock.roughness;
        n = normalize(geometric + rock.relief);

    } else if (material.textures.z >= 0) {

        vec4 mr = texture(scatterTextures[nonuniformEXT(material.textures.z)], vUv);

        s.metallic *= mr.b;
        s.roughness *= mr.g;

    }

    bool leaves = (material.textures.w & 2) != 0;
    vec3 zenith = normalize(frame.cameraPosition.xyz - frame.cloudShell.xyz);
    float facing = dot(n, zenith);

    if (leaves) {

        // The card's own plane, whichever way its normals were bent; snow on a spray hides under it from below.
        facing = abs(dot(spray, zenith)) * mix(0.35, 1.0, smoothstep(-0.25, 0.25, dot(normalize(frame.cameraPosition.xyz - vWorldPosition), zenith))) + 0.12;

    } else {

        // Long triangles of simplified trunks carry the normals of branch stubs down the bark.
        facing = min(facing, abs(dot(spray, zenith)) + 0.15);

    }

    float snow = SnowOn(vSnow, leaves, facing, n, vLocal);

    // Leaves are thin: what lies on them shows some of the leaf through.
    s.albedo = mix(s.albedo, SnowAlbedo, snow * (leaves ? 0.88 : 0.97));
    s.roughness = mix(s.roughness, 0.75, snow);
    s.metallic *= 1.0 - snow;
    n = normalize(mix(n, geometric, 0.7 * snow));

    bool blades = uint(vShading.w) == KindGrass;

    s.occlusion = mix(vOcclusion * ScreenOcclusion(gl_FragCoord.xy, s.albedo), 1.0, blades ? 0.6 : 0.0);
    s.emissive = vec3(0.0);
    // Rounded crown normals turn grazing at silhouettes; leaves there scatter light rather than mirror the sky.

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

    // Contact shadows of blade on blade would turn grass black.
    float shadow = blades ? CascadeSunShadow(vWorldPosition, vUp) : SunShadow(vWorldPosition, shadowNormal);
    vec3 radiance = ShadeSurface(s, vWorldPosition, n, v, shadow);

    if ((material.textures.w & 2) != 0) {

        radiance += FoliageTransmission(s.albedo, n, v, shadow, vWorldPosition) * vShading.y * (1.0 - 0.8 * snow);

    }

    outColor = SceneOutput(radiance, vWorldPosition, gl_FragCoord.xy);

}
