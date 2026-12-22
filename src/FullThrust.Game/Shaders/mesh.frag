#version 450

#include "common.glsl"

layout(location = 0) in vec3 vWorldPosition;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec4 vTangent;
layout(location = 3) in vec2 vUv;

// xyz where on the model, w how far its surface faces up the model's axis.
layout(location = 4) in vec4 vLocal;
layout(location = 5) flat in ivec3 vSkin;

#include "mesh_material.glsl"
layout(set = 1, binding = 2) uniform sampler2D metallicRoughnessMap;
layout(set = 1, binding = 3) uniform sampler2D normalMap;
layout(set = 1, binding = 4) uniform sampler2D occlusionMap;
layout(set = 1, binding = 5) uniform sampler2D emissiveMap;

layout(location = 0) out vec4 outColor;

float WearHash(vec2 cell) {

    return fract(sin(dot(cell, vec2(127.1, 311.7))) * 43758.5453);

}

// Value noise that repeats across whole texture tiles, so wear meets itself where a part's skin wraps around.
float WearNoise(vec2 uv, float frequency) {

    vec2 p = uv * frequency;
    vec2 cell = floor(p);
    vec2 f = p - cell;
    vec2 u = f * f * (3.0 - 2.0 * f);
    vec2 next = cell + 1.0;

    cell.x = mod(cell.x, frequency);
    next.x = mod(next.x, frequency);

    float a = WearHash(cell);
    float b = WearHash(vec2(next.x, cell.y));
    float c = WearHash(vec2(cell.x, next.y));
    float d = WearHash(next);

    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);

}

float Unpack(int bits, int shift, int mask) {

    return float((bits >> shift) & mask);

}

// Mirrors Vessel.FrostFade.
const float FROST_FADE = 14.0;

// Ice on one tank, unpacked from StageSkin: patchy crust from the tank's floor up to the line the liquid reached, breaking into scattered patches towards the edge that sinks down the stage.
float TankFrost(int bits, vec3 local, float pattern) {

    float amount = clamp((Unpack(bits, 0, 4095) / 32.0 - local.y) / FROST_FADE, 0.0, 1.0);

    if (amount <= 0.004) {

        return 0.0;

    }

    float line = Unpack(bits, 12, 4095) / 32.0;
    float bottom = Unpack(bits, 24, 255) / 2.0;
    float ragged = pattern - 0.5;
    float band = smoothstep(0.0, 0.8, line - local.y + ragged * 1.8) * smoothstep(0.0, 0.5, local.y - bottom + ragged * 0.7);
    float bare = 1.03 - 1.02 * amount;

    return band * smoothstep(bare - 0.22, bare + 0.22, pattern);

}

// Filtered specular (Kaplanyan 2016, as in Filament): widen the lobe by how much the normal turns within a pixel, so highlights shimmer less.
float FilteredRoughness(vec3 n, float roughness) {

    vec3 du = dFdx(n);
    vec3 dv = dFdy(n);
    float variance = 0.15 * (dot(du, du) + dot(dv, dv));
    float a = roughness * roughness;

    return sqrt(sqrt(clamp(a * a + min(2.0 * variance, 0.2), 0.0, 1.0)));

}

void main() {

    vec4 base = material.baseColor * texture(baseColorMap, vUv);

    if (material.flags.x > 0.5 && base.a < material.params.w) {

        discard;

    }

    vec4 mr = texture(metallicRoughnessMap, vUv);

    vec3 n = normalize(vNormal);

    if (!gl_FrontFacing) {

        n = -n;

    }

    vec3 geometric = n;

    // Tangent-space normal map; degenerate tangents fall back to the interpolated normal.
    vec3 t = vTangent.xyz - n * dot(n, vTangent.xyz);
    bool tangent = dot(t, t) > 1e-8;

    if (tangent) {

        t = normalize(t);

        vec3 b = cross(n, t) * (vTangent.w < 0.0 ? -1.0 : 1.0);
        vec3 tangentNormal = texture(normalMap, vUv).xyz * 2.0 - 1.0;

        tangentNormal.xy *= material.emissive.w;
        n = normalize(mat3(t, b, n) * tangentNormal);

    }

    Surface s;

    s.albedo = base.rgb;
    s.metallic = clamp(material.params.x * mr.b, 0.0, 1.0);
    s.roughness = clamp(material.params.y * mr.g, 0.0, 1.0);
    s.occlusion = 1.0 + material.params.z * (texture(occlusionMap, vUv).r - 1.0);
    s.emissive = material.emissive.rgb * texture(emissiveMap, vUv).rgb;
    s.reflectance = 0.04;

    SurfaceLayers layers = SurfaceLayers(material.layers.x, material.layers.y, tangent ? material.layers.z : 0.0, t);

    // Soot settles in blotches, grime runs down the part in streaks, frost crusts over in patches; each dulls what lies beneath.
    float soot = material.layers.w;
    float weathering = material.wear.x;
    float frost = material.wear.y;

    if (soot + weathering + frost > 0.0) {

        float blotch = WearNoise(vUv, 6.0) * 0.65 + WearNoise(vUv, 23.0) * 0.35;
        float streak = WearNoise(vec2(vUv.x, vUv.y * 0.15), 31.0);

        float sooted = clamp(soot * (0.5 + blotch), 0.0, 1.0);
        float grimed = clamp(weathering * (0.3 + 1.2 * streak * blotch), 0.0, 1.0);
        float frosted = smoothstep(0.88 - frost, 1.02 - frost, blotch) * step(0.001, frost);

        s.albedo = mix(s.albedo, s.albedo * vec3(0.66, 0.6, 0.52), grimed);
        s.roughness = mix(s.roughness, max(s.roughness, 0.62), grimed);
        s.albedo = mix(s.albedo, vec3(0.028, 0.025, 0.022), sooted);
        s.roughness = mix(s.roughness, 0.88, sooted);
        s.metallic *= 1.0 - sooted;
        s.albedo = mix(s.albedo, vec3(0.8, 0.83, 0.86), frosted);
        s.roughness = mix(s.roughness, 0.78, frosted);
        s.metallic *= 1.0 - frosted;

        float dull = max(max(sooted, frosted), grimed * 0.5);

        layers.clearCoat *= 1.0 - dull;
        layers.anisotropy *= 1.0 - dull;

    }

    if ((vSkin.x | vSkin.y) != 0) {

        float broad = texture(cloudNoise, vLocal.xyz * vec3(0.110, 0.045, 0.110)).r;
        float runs = texture(cloudNoise, vLocal.xyz * vec3(0.20, 0.05, 0.20) + 0.37).g;
        float grain = texture(cloudNoise, vLocal.xyz * vec3(0.55, 0.40, 0.55) + 0.71).b;
        float pattern = smoothstep(0.36, 0.70, broad * 0.25 + runs * 0.45 + grain * 0.30);

        // Tiles insulate the tank and never ice over; only bare steel does.
        float ice = max(TankFrost(vSkin.x, vLocal.xyz, pattern), TankFrost(vSkin.y, vLocal.xyz, pattern)) * smoothstep(0.35, 0.75, s.metallic) * mix(0.80, 1.0, smoothstep(0.3, 0.6, grain));

        s.albedo = mix(s.albedo, vec3(0.80, 0.84, 0.88) * mix(0.70, 1.0, smoothstep(0.30, 0.75, runs * 0.6 + grain * 0.4)), ice);
        s.roughness = mix(s.roughness, 0.80, ice);
        s.metallic *= 1.0 - ice;
        layers.clearCoat *= 1.0 - ice;
        layers.anisotropy *= 1.0 - ice;

    }

    if (vSkin.z != 0) {

        float top = Unpack(vSkin.z, 16, 4095) / 32.0;
        float fore = Unpack(vSkin.z, 0, 255) / 255.0 * smoothstep(top - 7.0, top - 4.0, vLocal.y) * (0.35 + 0.65 * clamp(vLocal.w, 0.0, 1.0));
        float aft = Unpack(vSkin.z, 8, 255) / 255.0 * smoothstep(4.0, 0.5, vLocal.y) * (0.35 + 0.65 * clamp(-vLocal.w, 0.0, 1.0));
        float heat = (fore + aft) * (0.65 + 0.70 * texture(cloudNoise, vLocal.xyz * 0.21).r);

        // Steel shows dull red first and orange as it gets hotter.
        s.emissive += mix(vec3(1.0, 0.10, 0.015), vec3(1.0, 0.36, 0.08), clamp(heat, 0.0, 1.0)) * (4.0e4 * heat * heat * heat);

    }

    // Rain wets upward-facing surfaces on spacecraft and structures with a thin clear-coat film.
    float rainWet = WeatherWetness();

    if (rainWet > 0.02 && AtmosphereEnabled()) {

        vec3 planetUp = normalize(PlanetRelative(vWorldPosition));
        float upward = smoothstep(-0.1, 0.45, dot(geometric, planetUp));
        float wet = rainWet * upward;

        s.albedo = mix(s.albedo, WeatherWetAlbedo(s.albedo, 0.45 * (1.0 - s.metallic)), wet);
        s.roughness = mix(s.roughness, WeatherWetRoughness(s.roughness), wet);
        layers.clearCoat = max(layers.clearCoat, wet * 0.65);
        layers.clearCoatRoughness = mix(layers.clearCoatRoughness, 0.08, wet * 0.65);

    }

    s.roughness = FilteredRoughness(n, s.roughness);
    layers.clearCoatRoughness = FilteredRoughness(geometric, layers.clearCoatRoughness);

    vec3 v = normalize(frame.cameraPosition.xyz - vWorldPosition);

    s.geometricNormal = geometric;
    s.relief = 0.0;
    s.regolith = 0.0;
    s.probe = 1.0;

    s.occlusion *= ScreenOcclusion(gl_FragCoord.xy, s.albedo);
    s.albedo *= CascadeTint(vWorldPosition);

    outColor = SceneOutput(ShadeSurfaceLayered(s, layers, vWorldPosition, n, v, SunShadow(vWorldPosition, geometric)), vWorldPosition, gl_FragCoord.xy);

}
