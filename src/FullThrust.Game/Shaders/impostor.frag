#version 450

#include "common.glsl"
#include "scatter_common.glsl"
#include "scatter_push.glsl"
#include "impostor_common.glsl"

layout(location = 0) in vec3 vWorldPosition;
layout(location = 1) in vec2 vFrameUv0;
layout(location = 2) in vec2 vFrameUv1;
layout(location = 3) in vec2 vFrameUv2;
layout(location = 4) flat in ivec4 vFrames;
layout(location = 5) flat in vec3 vWeights;
layout(location = 6) flat in vec4 vTint;
layout(location = 7) flat in vec4 vShading;
layout(location = 8) flat in vec2 vFade;
layout(location = 9) flat in vec3 vBasisX;
layout(location = 12) flat in vec3 vBasisY;
layout(location = 13) flat in vec3 vBasisZ;
layout(location = 14) flat in vec4 vSphere;
layout(location = 15) flat in vec3 vViewAxis;
layout(location = 16) flat in float vSnow;

layout(location = 0) out vec4 outColor;

// The depth prepass already settled which crown covers each pixel, so hidden ones are rejected before shading.
layout(early_fragment_tests) in;

#include "impostor_surface.glsl"

// Same as ScatterAlbedo, for inputs named alike.
vec3 ImpostorAlbedo(vec3 albedo) {

    albedo = InstanceVariation(albedo, vTint.a, vShading.z);

    float luminance = dot(albedo, vec3(0.2126, 0.7152, 0.0722));
    // Without air a rock is as dark as the dust it lies in.
    if (Airless()) {

        return mix(albedo, vTint.rgb * AirlessRock * (0.6 + luminance), vShading.x);

    }

    vec3 groundHue = vTint.rgb / max(dot(vTint.rgb, vec3(0.2126, 0.7152, 0.0722)), 1e-3);

    return mix(albedo, luminance * groundHue, vShading.x);

}

void main() {

    vec4 albedo;
    vec2 dx;
    vec2 dy;

    // Only pixels the prepass covered get here; a coarse fragment asking again would drop its neighbours too.
    ImpostorCoverage(albedo, dx, dy);

    vec4 packed = ImpostorBlend(true, dx, dy) / max(albedo.a, 1e-3);
    vec3 color = albedo.rgb / max(albedo.a, 1e-3);
    mat3 basis = mat3(vBasisX, vBasisY, vBasisZ);
    vec3 n = normalize(basis * OctDecode(packed.xy * 2.0 - 1.0));

    // The baked depth puts the shaded point back inside the crown, so it shadows itself like the tree would.
    vec3 p = vWorldPosition + vViewAxis * (packed.z * 2.0 - 1.0) * vSphere.w;

    Surface s;

    s.albedo = Charred(ImpostorAlbedo(color * color), ScarSinge(vWorldPosition));

    // Too far off to tell boughs apart, so the snow on them is a share of each pixel.
    float snow = SnowOn(vSnow, vShading.y > 0.0, vShading.y > 0.0 ? 0.35 + 0.3 * dot(n, normalize(frame.cameraPosition.xyz - frame.cloudShell.xyz)) : dot(n, normalize(frame.cameraPosition.xyz - frame.cloudShell.xyz)), n, transpose(basis) * (p - vSphere.xyz));

    s.albedo = mix(s.albedo, SnowAlbedo, snow * 0.85);
    s.metallic = 0.0;
    s.roughness = 0.85;
    s.occlusion = packed.w * vShading.w * ScreenOcclusion(gl_FragCoord.xy, s.albedo);
    s.emissive = vec3(0.0);
    s.reflectance = 0.04;
    s.geometricNormal = n;
    s.relief = 0.0;
    s.regolith = Airless() ? 1.0 : 0.0;
    s.probe = 0.0;

    vec3 v = normalize(frame.cameraPosition.xyz - p);

    if (vShading.y > 0.0) {

        n = LeafNormal(n, v);

    }

    float shadow = SunShadow(p, n);
    vec3 radiance = ShadeSurface(s, p, n, v, shadow);

    vec3 l = frame.sunDirection.xyz;
    float through = pow(max(dot(-v, l), 0.0), 5.0);

    radiance += s.albedo * sqrt(s.albedo) * 2.0 * SunIlluminanceAt(p) * shadow * (0.45 * max(dot(-n, l), 0.0) + 0.9 * through) / PI * vShading.y * (1.0 - 0.8 * snow);

    outColor = SceneOutput(radiance, vWorldPosition, gl_FragCoord.xy);

}
