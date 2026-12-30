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

// Ice on one tank, unpacked from StageSkin: patchy crust from the tank's floor up to the line the liquid reached, breaking into scattered patches towards the edge that sinks down the stage.
float TankFrost(int bits, float fade, vec3 local, float pattern) {

    float amount = clamp((Unpack(bits, 0, 4095) / 32.0 - local.y) / fade, 0.0, 1.0);

    if (amount <= 0.004) {

        return 0.0;

    }

    float line = Unpack(bits, 12, 4095) / 32.0;
    float bottom = Unpack(bits, 24, 255) / 2.0;
    float ragged = pattern - 0.5;
    float band = smoothstep(0.0, 0.8, line - local.y + ragged * 1.8) * smoothstep(0.0, 0.5, local.y - bottom + ragged * 0.7);

    // Whole over most of the tank; only near the sinking edge does it break up.
    float thinning = 1.0 - amount;
    float bare = 1.03 - 1.18 * (1.0 - thinning * sqrt(thinning));

    return band * smoothstep(bare - 0.22, bare + 0.22, pattern);

}

const mat3 IceTurnA = mat3(0.7986, 0.6018, 0.0, -0.3622, 0.4806, 0.7986, 0.4806, -0.6378, 0.6018);
const mat3 IceTurnB = mat3(0.3256, -0.9455, 0.0, 0.8269, 0.2848, 0.4848, -0.4584, -0.1578, 0.8746);

// A normal tilted by a layer standing height metres off the surface (Mikkelsen 2010), from how that changes across the screen.
vec3 Raised(vec3 n, float height) {

    vec3 dx = dFdxFine(vWorldPosition);
    vec3 dy = dFdyFine(vWorldPosition);
    vec3 r1 = cross(dy, n);
    vec3 r2 = cross(n, dx);
    float area = dot(dx, r1);
    vec3 slope = (r1 * dFdxFine(height) + r2 * dFdyFine(height)) * sign(area) / max(abs(area), 1e-9);

    // Seen edge on, one pixel can span a whole lump and the slope runs away.
    slope /= 1.0 + 0.8 * length(slope);

    return normalize(n - slope);

}

// Filtered specular (Kaplanyan 2016, as in Filament): widen the lobe by how much the normal turns within a pixel, so highlights shimmer less.
float FilteredRoughness(vec3 n, float roughness) {

    vec3 du = dFdx(n);
    vec3 dv = dFdy(n);
    float variance = 0.15 * (dot(du, du) + dot(dv, dv));
    float a = roughness * roughness;

    return sqrt(sqrt(clamp(a * a + min(2.0 * variance, 0.2), 0.0, 1.0)));

}

#include "mesh_heat.glsl"
#include "mesh_shard.glsl"
#include "scars.glsl"

// Mirrors PadSkin.
const int PAD_MARKER = 1 << 30;

// Mirrors ClothSkin.
const int CLOTH_MARKER = 1 << 29;

// Soot where exhaust passed over a launch pad.
// Positions are the pad's, x and z across it from the mount and y up; the trench runs along z.
void ApplyPad(inout Surface s) {

    vec3 p = vLocal.xyz + vec3(Unpack(vSkin.x, 0, 8191), Unpack(vSkin.y, 0, 8191), Unpack(vSkin.x, 13, 8191)) / 8.0 - 512.0;
    float scorch = Unpack(vSkin.z, 0, 255) / 255.0;

    vec4 broad = texture(cloudNoise, p * 0.021);
    vec4 fine = texture(cloudNoise, p * 0.17 + broad.gba * 0.2);
    float blotch = broad.g * 0.6 + fine.g * 0.4;
    float upward = clamp(vLocal.w, 0.0, 1.0);

    float outside = length(vec2(p.x, max(abs(p.z) - 48.0, 0.0)));
    float round = length(p.xz);
    bool trench = abs(p.x) < 8.2 && abs(p.z) < 50.0 && p.y < 20.0;

    if (scorch > 0.0) {

        float burnt = trench ? mix(1.0, 0.35, smoothstep(6.0, 48.0, abs(p.z))) : 0.0;

        burnt = max(burnt, smoothstep(17.0, 5.0, round) * smoothstep(8.0, 14.0, p.y) * smoothstep(34.0, 28.0, p.y));
        burnt = max(burnt, 0.55 * smoothstep(26.0, 8.0, outside) * smoothstep(20.0, 40.0, abs(p.z)) * upward);
        burnt *= scorch * smoothstep(0.25, 0.62, blotch + 0.25 * burnt);

        s.albedo = mix(s.albedo, vec3(0.030, 0.027, 0.024) * (0.7 + 0.6 * fine.b), clamp(burnt * 0.85, 0.0, 1.0));
        s.roughness = mix(s.roughness, 0.85, burnt * 0.7);
        s.metallic *= 1.0 - 0.7 * burnt;

    }

}

// Sheet metal torn off a hull: burnt paint outside, bare and sooty within, and embers along what still burns.
void ApplyShard(inout Surface s) {

    float burnt = Unpack(vSkin.z, 0, 255) / 255.0;
    float glow = Unpack(vSkin.z, 8, 255) / 255.0;
    vec4 broad = texture(cloudNoise, vLocal.xyz * 0.13 + float(Unpack(vSkin.z, 16, 255)) * 0.31);
    vec4 fine = texture(cloudNoise, vLocal.xyz * 0.71 + broad.gba * 0.3);

    if (!gl_FrontFacing) {

        // Stringers and frames under the skin.
        float ribs = smoothstep(0.86, 0.97, abs(sin(vLocal.y * 5.2)));

        s.albedo = mix(vec3(0.30, 0.30, 0.29), vec3(0.42, 0.42, 0.40), ribs);
        s.metallic = 0.75;
        s.roughness = 0.55;
        burnt = min(burnt + 0.2, 1.0);

    }

    float sooted = smoothstep(1.0 - burnt, 1.35 - burnt, broad.g * 0.55 + fine.g * 0.45 + 0.28);

    s.albedo = mix(s.albedo, vec3(0.024, 0.021, 0.019), sooted);
    s.roughness = mix(s.roughness, 0.92, sooted);
    s.metallic *= 1.0 - 0.85 * sooted;
    s.emissive += vec3(1.0, 0.16, 0.02) * (6.0e4 * glow * glow * smoothstep(0.56, 0.74, fine.b * 0.6 + broad.b * 0.4));

}

struct Maps {

    vec4 color;
    vec4 roughness;
    vec2 normal;
    float occlusion;

};

Maps SampleMaps(vec2 uv, vec2 dx, vec2 dy) {

    return Maps(textureGrad(baseColorMap, uv, dx, dy), textureGrad(metallicRoughnessMap, uv, dx, dy), textureGrad(normalMap, uv, dx, dy).xy, textureGrad(occlusionMap, uv, dx, dy).r);

}

// Large structures are laid with textures metres across. Neighbouring patches of one come from different places in it, so that it never shows as a tile (Quilez, texture repetition).
Maps SampleLaid() {

    vec2 dx = dFdx(vUv);
    vec2 dy = dFdy(vUv);

    if (material.flags.z < 0.5) {

        return SampleMaps(vUv, dx, dy);

    }

    float pick = texture(cloudNoise, vLocal.xyz * 0.031).g * 40.0;
    float patchId = floor(pick);
    Maps a = SampleMaps(vUv + sin(vec2(3.0, 7.0) * patchId), dx, dy);
    Maps b = SampleMaps(vUv + sin(vec2(3.0, 7.0) * (patchId + 1.0)), dx, dy);
    float share = smoothstep(0.2, 0.8, fract(pick) - 0.4 * dot(a.color.rgb - b.color.rgb, vec3(1.0)));

    // The same photograph once more, twenty times as large, is its broad stains.
    vec2 wide = vUv * 0.05;
    float stain = dot(textureGrad(baseColorMap, wide, dx * 0.05, dy * 0.05).rgb, vec3(1.0)) / max(dot(textureLod(baseColorMap, wide, 16.0).rgb, vec3(1.0)), 0.01);

    a.color.rgb *= mix(1.0, stain, 0.6);
    b.color.rgb *= mix(1.0, stain, 0.6);

    return Maps(mix(a.color, b.color, share), mix(a.roughness, b.roughness, share), mix(a.normal, b.normal, share), mix(a.occlusion, b.occlusion, share));

}

// The depth prepass cut out what is transparent and settled what is in front.
layout(early_fragment_tests) in;

void main() {

    Maps maps = SampleLaid();
    vec4 base = material.baseColor * maps.color;
    vec4 mr = maps.roughness;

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
        vec3 tangentNormal = UnpackNormal(maps.normal);

        tangentNormal.xy *= material.emissive.w;
        n = normalize(mat3(t, b, n) * tangentNormal);

    }

    Surface s;

    s.albedo = base.rgb;
    s.metallic = clamp(material.params.x * mr.b, 0.0, 1.0);
    s.roughness = clamp(material.params.y * mr.g, 0.0, 1.0);
    s.occlusion = 1.0 + material.params.z * (maps.occlusion - 1.0);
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

    bool onPad = (vSkin.z & PAD_MARKER) != 0;

    if (onPad) {

        ApplyPad(s);

        if (ScarCount() > 0) {

            float burnt = ScarBurn(vWorldPosition);

            s.albedo = mix(s.albedo, vec3(0.022, 0.019, 0.017), burnt * 0.92);
            s.roughness = mix(s.roughness, 0.9, burnt);
            s.metallic *= 1.0 - 0.8 * burnt;

        }

    }

    bool onShard = (vSkin.z & SHARD_MARKER) != 0 && !onPad;

    if (onShard) {

        // Bent, so it no longer faces the way it was built to.
        vec3 facing = normalize(cross(dFdx(vWorldPosition), dFdy(vWorldPosition)));

        facing = dot(facing, geometric) < 0.0 ? -facing : facing;
        n = normalize(mix(n, facing, 0.65));
        geometric = facing;
        ApplyShard(s);
        layers.clearCoat = 0.0;

    }

    bool onHull = (vSkin.z & (PAD_MARKER | CLOTH_MARKER | SHARD_MARKER)) == 0;

    if (onHull && (vSkin.x | vSkin.y) != 0) {

        // Turned and bent apart, so the octaves never line up into one repeating pattern.
        vec4 broad = texture(cloudNoise, vLocal.xyz * vec3(0.110, 0.045, 0.110));
        vec3 bend = (broad.gba - 0.47) * 0.45;
        float runs = texture(cloudNoise, vLocal.xyz * vec3(0.20, 0.05, 0.20) + bend + 0.37).g;
        float grain = texture(cloudNoise, IceTurnA * vLocal.xyz * 0.47 + bend + 0.71).b;
        vec4 rime = texture(cloudNoise, IceTurnB * vLocal.xyz * 1.90 + bend * 2.0 + 0.17);
        vec4 crystals = texture(cloudNoise, IceTurnA * vLocal.xyz * 7.30 + (rime.gba - 0.47) * 0.30 + 0.53);
        float grit = texture(cloudNoise, IceTurnB * vLocal.xyz * 23.0 + 0.29).g;
        float pattern = smoothstep(0.36, 0.70, broad.r * 0.25 + runs * 0.40 + grain * 0.20 + rime.g * 0.10 + crystals.g * 0.05);

        // Tiles insulate the tank and never ice over; only bare steel does, and paint with nothing under it but a tank.
        float painted = material.wear.w;
        float fade = max(Unpack(vSkin.z, 16, 255) / 2.0, 0.5);
        float ice = max(TankFrost(vSkin.x, fade, vLocal.xyz, pattern), TankFrost(vSkin.y, fade, vLocal.xyz, pattern)) * max(smoothstep(0.35, 0.75, s.metallic), painted) * mix(0.90, 1.0, smoothstep(0.3, 0.6, grain));

        // Metres the frost stands proud: a thin, nearly flat coat.
        float height = (grain * 0.005 + rime.g * 0.0018 + crystals.g * 0.0005 + grit * 0.0002) * ice * (1.0 + 1.5 * painted);

        n = Raised(n, height);

        // Packed rime is white and dull, the ice between it clearer and glossier.
        float packed = smoothstep(0.32, 0.66, runs * 0.35 + grain * 0.20 + rime.g * 0.20 + crystals.g * 0.25);

        // White ice on white paint shows by its shaded hollows.
        s.albedo = mix(s.albedo, mix(mix(vec3(0.58, 0.65, 0.71), vec3(0.50, 0.56, 0.62), painted), vec3(0.82, 0.85, 0.88), packed) * mix(0.94, 1.05, smoothstep(0.30, 0.62, crystals.b * 0.5 + grit * 0.5)), ice);
        s.roughness = mix(s.roughness, mix(0.52, 0.84, packed), ice);
        s.metallic *= 1.0 - ice;
        layers.clearCoat *= 1.0 - ice;
        layers.anisotropy *= 1.0 - ice;

    }

    if (onHull && (vSkin.z & 0xffff) != 0) {

        ApplyHeat(s, heatSkins.items[(vSkin.z & 0xffff) - 1], geometric);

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

    outColor = SceneOutput(ShadeSurfaceLayered(s, layers, vWorldPosition, n, v, SunShadow(vWorldPosition, geometric)), vWorldPosition, gl_FragCoord.xy);

}
