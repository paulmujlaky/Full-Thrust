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

// Mirrors PadSkin.
const int PAD_MARKER = 1 << 30;

// Seconds a patch of running water is followed before it is drawn afresh; two half a cycle apart hide each other's start.
const float FLOW_CYCLE = 1.6;

// Broken water carried along at flow metres a second: x how much it foams, yzw which way its surface leans.
vec4 RunningWater(vec3 p, vec3 flow) {

    float cycle = frame.exposure.w / FLOW_CYCLE;
    vec4 water = vec4(0.0);

    for (int i = 0; i < 2; i++) {

        float phase = fract(cycle + 0.5 * float(i));
        vec3 q = p - flow * ((phase - 0.5) * FLOW_CYCLE) + float(i) * vec3(3.7, 1.3, 8.1);
        vec4 broad = texture(cloudNoise, q * 0.075);
        vec4 fine = texture(cloudNoise, q * 0.31 + (broad.gba - 0.47) * 0.3);

        // Foam gathers in patches and is drawn out into lace between them.
        float lace = 1.0 - smoothstep(0.02, 0.13, abs(fine.g - 0.48));
        float foam = broad.g * 0.55 + fine.b * 0.30 + lace * 0.15;

        water += vec4(foam, fine.gba - 0.47) * (1.0 - abs(2.0 * phase - 1.0));

    }

    return water;

}

// A launch pad after its water and fire: soot where the exhaust passed, a sheet of water running off while it flows, damp concrete after.
// Positions are the pad's, x and z across it from the mount and y up; the trench runs along z.
void ApplyPad(inout Surface s, inout SurfaceLayers layers, inout vec3 n, vec3 geometric) {

    vec3 p = vLocal.xyz + vec3(Unpack(vSkin.x, 0, 8191), Unpack(vSkin.y, 0, 8191), Unpack(vSkin.x, 13, 8191)) / 8.0 - 512.0;
    float wetness = Unpack(vSkin.z, 0, 255) / 255.0;
    float scorch = Unpack(vSkin.z, 8, 255) / 255.0;
    float runoff = Unpack(vSkin.z, 16, 255) / 255.0;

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

    // Spray reaches some way up the tower, and what falls runs out over the platform in tongues.
    float spread = max(frame.padPlace.w, 1.0);
    float reach = max(smoothstep(spread * 1.05, spread * 0.80, outside + (blotch - 0.5) * (12.0 + 0.45 * spread)), trench ? 1.0 : 0.0) * smoothstep(48.0, 30.0, p.y);
    // The platform's own outer walls stay dry.
    reach *= trench ? 1.0 : smoothstep(11.0, 11.9, p.y);

    float damp = reach * smoothstep(1.0 - wetness - 0.25, 1.0 - wetness + 0.25, 1.0 - blotch * 0.7);

    if (damp <= 0.005) {

        return;

    }

    bool level = upward > 0.6;
    float along = abs(p.z);

    // The trench runs full from the bucket outwards; the platform holds a sheet that thins away from the mount.
    float film = damp * smoothstep(0.0, 0.5, runoff) * (trench ? 1.0 : level ? smoothstep(max(52.0, spread * 0.8), 26.0, outside) * mix(smoothstep(0.62, 0.40, blotch), 1.0, runoff) : 0.8 * smoothstep(42.0, 14.0, outside));

    // Soaked concrete is about half as bright as dry, whatever the weather.
    s.albedo *= mix(1.0, mix(0.50, 0.88, s.metallic), damp);
    s.roughness = mix(s.roughness, min(s.roughness, 0.42), damp);

    float white = 0.0;

    if (film > 0.01) {

        vec3 flow = !level ? vec3(0.0, -6.0, 0.0) : trench ? vec3(0.0, 0.0, sign(p.z) * 11.0) : vec3(p.x, 0.0, p.z) / max(round, 1.0) * 3.0;
        vec4 water = RunningWater(p * (level ? vec3(1.0) : vec3(1.0, 0.25, 1.0)), flow);

        // White where the deck's fans land and where the bucket throws it out, clearer as it runs on.
        float churn = trench ? mix(1.0, 0.62, smoothstep(12.0, 46.0, along)) : level ? 0.35 + 0.60 * smoothstep(9.0, 15.0, round) * smoothstep(46.0, 28.0, round) : 0.45;
        float amount = churn * smoothstep(0.1, 0.8, runoff);

        white = film * smoothstep(0.74 - 0.42 * amount, 0.92 - 0.42 * amount, water.x) * smoothstep(0.0, 0.15, amount);
        n = normalize(mix(n, normalize(geometric + water.yzw * (trench ? 0.55 : 0.30)), film));

        // Clear water over the concrete swallows some light on the way down and back.
        s.albedo *= 1.0 - 0.35 * film;
        s.albedo = mix(s.albedo, vec3(0.74, 0.78, 0.80), white * 0.9);
        s.metallic *= 1.0 - white;
        s.roughness = mix(s.roughness, 0.55, white);

    }

    // Pools stand in the platform's hollows and along the trench's low bed, and dry last.
    float hollow = texture(cloudNoise, p * 0.0083 + 0.37).g * 0.35 + broad.r * 0.20 + broad.b * 0.23 + fine.b * 0.22;
    float line = mix(0.30, 0.50, clamp(wetness + 0.3 * runoff, 0.0, 1.0)) - 0.10 * smoothstep(20.0, 70.0, outside);
    float pool = trench ? smoothstep(0.0, 0.1, 2.3 + 0.9 * wetness - p.y) : smoothstep(line + 0.025, line - 0.03, hollow);

    pool *= (level ? damp : 0.0) * (1.0 - film);

    s.albedo *= 1.0 - 0.32 * pool;
    s.roughness = mix(s.roughness, 0.06, pool);
    n = normalize(mix(n, geometric, pool));

    float gloss = max(max(damp * 0.35, film) * (1.0 - 0.8 * white), pool);

    layers.clearCoat = max(layers.clearCoat, gloss);
    layers.clearCoatRoughness = mix(layers.clearCoatRoughness, mix(0.40, 0.06, max(film, pool)), gloss);

}

// The depth prepass cut out what is transparent and settled what is in front.
layout(early_fragment_tests) in;

void main() {

    vec4 base = material.baseColor * texture(baseColorMap, vUv);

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
        vec3 tangentNormal = UnpackNormal(texture(normalMap, vUv).xy);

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

    bool onPad = (vSkin.z & PAD_MARKER) != 0;

    if (onPad) {

        ApplyPad(s, layers, n, geometric);

    }

    if (!onPad && (vSkin.x | vSkin.y) != 0) {

        // Turned and bent apart, so the octaves never line up into one repeating pattern.
        vec4 broad = texture(cloudNoise, vLocal.xyz * vec3(0.110, 0.045, 0.110));
        vec3 bend = (broad.gba - 0.47) * 0.45;
        float runs = texture(cloudNoise, vLocal.xyz * vec3(0.20, 0.05, 0.20) + bend + 0.37).g;
        float grain = texture(cloudNoise, IceTurnA * vLocal.xyz * 0.47 + bend + 0.71).b;
        vec4 rime = texture(cloudNoise, IceTurnB * vLocal.xyz * 1.90 + bend * 2.0 + 0.17);
        vec4 crystals = texture(cloudNoise, IceTurnA * vLocal.xyz * 7.30 + (rime.gba - 0.47) * 0.30 + 0.53);
        float grit = texture(cloudNoise, IceTurnB * vLocal.xyz * 23.0 + 0.29).g;
        float pattern = smoothstep(0.36, 0.70, broad.r * 0.25 + runs * 0.40 + grain * 0.20 + rime.g * 0.10 + crystals.g * 0.05);

        // Tiles insulate the tank and never ice over; only bare steel does.
        float ice = max(TankFrost(vSkin.x, vLocal.xyz, pattern), TankFrost(vSkin.y, vLocal.xyz, pattern)) * smoothstep(0.35, 0.75, s.metallic) * mix(0.90, 1.0, smoothstep(0.3, 0.6, grain));

        // Metres the frost stands proud: a thin, nearly flat coat.
        float height = (grain * 0.005 + rime.g * 0.0018 + crystals.g * 0.0005 + grit * 0.0002) * ice;

        n = Raised(n, height);

        // Packed rime is white and dull, the ice between it clearer and glossier.
        float packed = smoothstep(0.32, 0.66, runs * 0.35 + grain * 0.20 + rime.g * 0.20 + crystals.g * 0.25);

        s.albedo = mix(s.albedo, mix(vec3(0.58, 0.65, 0.71), vec3(0.82, 0.85, 0.88), packed) * mix(0.94, 1.05, smoothstep(0.30, 0.62, crystals.b * 0.5 + grit * 0.5)), ice);
        s.roughness = mix(s.roughness, mix(0.52, 0.84, packed), ice);
        s.metallic *= 1.0 - ice;
        layers.clearCoat *= 1.0 - ice;
        layers.anisotropy *= 1.0 - ice;

    }

    if (!onPad && vSkin.z != 0) {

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
