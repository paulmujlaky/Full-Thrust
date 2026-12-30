// Detail materials for terrain. Mirrors TerrainBodyUniforms in Terrain/TerrainMaterials.cs.

struct TerrainBody {

    vec4 deepWater;
    vec4 shallowWater;
    ivec4 layers0;
    ivec4 layers1;
    vec4 tileScale0;
    vec4 tileScale1;
    ivec4 macroLayers0;
    ivec4 macroLayers1;
    vec4 macroScale0;
    vec4 macroScale1;
    vec4 macroRoughnessShift0;
    vec4 macroRoughnessShift1;
    vec4 pavingInverseMean[2];
    vec4 pavingColor[2];
    vec4 canopy;
    vec4 palette[8];
    vec4 inverseMean[8];
    vec4 macroInverseMean[8];
    ivec4 groundSlots[5];
    ivec4 pavingLayers;
    ivec4 variantLayers0;
    ivec4 variantLayers1;
    vec4 variantScale0;
    vec4 variantScale1;
    vec4 variants[8];
    vec4 variantInverseMean[8];
    vec4 driftColor;
    vec4 driftInverseMean;

};

// A channel's own material, or from Channels on its variant.
const int Channels = 8;

int FineLayer(TerrainBody body, int c) {

    return c < 4 ? body.layers0[c] : c < 8 ? body.layers1[c - 4] : c < 12 ? body.variantLayers0[c - 8] : body.variantLayers1[c - 12];

}

float FineScale(TerrainBody body, int c) {

    return c < 4 ? body.tileScale0[c] : c < 8 ? body.tileScale1[c - 4] : c < 12 ? body.variantScale0[c - 8] : body.variantScale1[c - 12];

}

vec4 FinePalette(TerrainBody body, int c) {

    return c < 8 ? body.palette[c] : body.variants[c - 8];

}

vec4 FineInverseMean(TerrainBody body, int c) {

    return c < 8 ? body.inverseMean[c] : body.variantInverseMean[c - 8];

}

// The channel slot carrying a land cover's ground material, or -1.
int GroundSlot(TerrainBody body, uint cover) {

    uint c = min(cover, 19u);

    return body.groundSlots[c >> 2u][c & 3u];

}

layout(set = 1, binding = 0) uniform TerrainBodies {

    TerrainBody bodies[4];

} terrain;

// BC3: rgb albedo (sRGB), a height.
layout(set = 1, binding = 1) uniform sampler2DArray albedoMaps;

// BC3: a normal x, g normal y, r roughness, b occlusion.
layout(set = 1, binding = 2) uniform sampler2DArray surfaceMaps;

struct DetailSample {

    // Colour over the texture's mean, so it averages to one.
    vec3 albedo;

    // Height about the texture's mean.
    float height;
    vec3 normal;
    float roughness;
    float occlusion;

};

uint PatchHash(ivec2 cell, int layer) {

    uint h = uint(cell.x) * 1597334677u ^ uint(cell.y) * 3812015801u ^ uint(layer + 1) * 2798796415u;
    h = (h ^ (h >> 16u)) * 2246822519u;

    return h ^ (h >> 13u);

}

struct HexTaps {

    vec3 uv[3];
    mat2 rotation[3];
    vec3 weights;

};

// Hex-tiling (Mikkelsen 2022): each vertex of a near-equilateral lattice owns a randomly turned and shifted copy of the texture. Power-of-two spacing closes the lattice across NearDetailPeriod, and none wider than a tile, or the texture repeats within a copy.
HexTaps HexLattice(int layer, vec2 metres, float scale) {

    float spacing = clamp(exp2(floor(log2(1.0 / scale))), 1.0, NearDetailPeriod);
    float period = NearDetailPeriod / spacing;
    vec2 p = metres / spacing;
    vec2 skewed = vec2(p.x - 0.5 * p.y, p.y);
    vec2 base = floor(skewed);
    vec2 f = skewed - base;
    bool upper = f.x + f.y > 1.0;
    vec2 corners[3] = upper ? vec2[](vec2(1.0), vec2(0.0, 1.0), vec2(1.0, 0.0)) : vec2[](vec2(0.0), vec2(1.0, 0.0), vec2(0.0, 1.0));
    HexTaps taps;

    taps.weights = upper ? vec3(f.x + f.y - 1.0, 1.0 - f.x, 1.0 - f.y) : vec3(1.0 - f.x - f.y, f.x, f.y);

    for (int i = 0; i < 3; i++) {

        vec2 id = base + corners[i];
        uint h = PatchHash(ivec2(mod(vec2(2.0 * id.x + id.y, id.y), vec2(2.0 * period, period))), layer);
        float angle = float(h & 1023u) * (6.28318531 / 1024.0);
        vec2 shift = vec2((h >> 10u) & 1023u, (h >> 20u) & 1023u) / 1024.0;
        vec2 local = (p - vec2(id.x + 0.5 * id.y, id.y)) * spacing;

        taps.rotation[i] = mat2(cos(angle), sin(angle), -sin(angle), cos(angle));
        taps.uv[i] = vec3(taps.rotation[i] * (local * scale) + shift, float(layer));

    }

    return taps;

}

// Weights peaked toward the nearest vertex by sharpness, eased to nothing where a copy would add little: it is then never fetched.
vec3 HexPrior(vec3 barycentric, float sharpness) {

    vec3 w = pow(barycentric, vec3(sharpness));

    w /= w.x + w.y + w.z;

    w = max(w - 0.08, 0.0);

    return w / (w.x + w.y + w.z);

}

// The copy standing proudest wins at a seam, which hides it.
vec3 HexWeights(vec3 prior, vec3 heights, float contrast) {

    vec3 w = prior * mix(vec3(1.0), heights * 2.0, contrast);

    return w / max(w.x + w.y + w.z, 1e-6);

}

// Normal xy in the plane's own axes, roughness, occlusion; flat and neutral unless surfaced. Blur widens the filter footprint by that factor; sharpness and contrast shape the blend between copies.
void HexPlane(int layer, vec2 metres, vec2 gx, vec2 gy, float scale, float blur, float sharpness, float contrast, bool surfaced, out vec4 albedo, out vec4 surface) {

    HexTaps taps = HexLattice(layer, metres, scale);
    vec3 prior = HexPrior(taps.weights, sharpness);

    // A blurred set shows none of what a long footprint would keep, so it takes a round one and a single sample.
    if (blur > 1.0) {

        float even = sqrt(max(abs(gx.x * gy.y - gx.y * gy.x), 0.0625 * max(dot(gx, gx), dot(gy, gy))));

        gx = vec2(even, 0.0);
        gy = vec2(0.0, even);

    }

    vec4 albedos[3] = vec4[3](vec4(0.0), vec4(0.0), vec4(0.0));
    vec4 surfaces[3] = vec4[3](vec4(0.0), vec4(0.0), vec4(0.0));

    for (int i = 0; i < 3; i++) {

        if (prior[i] == 0.0) {

            continue;

        }

        vec2 dx = taps.rotation[i] * (gx * scale * blur);
        vec2 dy = taps.rotation[i] * (gy * scale * blur);
        vec4 s = surfaced ? textureGrad(surfaceMaps, taps.uv[i], dx, dy) : vec4(0.5, 0.5, 1.0, 0.5);

        albedos[i] = textureGrad(albedoMaps, taps.uv[i], dx, dy);
        surfaces[i] = vec4(transpose(taps.rotation[i]) * (s.ag * 2.0 - 1.0), s.r, s.b);

    }

    vec3 w = HexWeights(prior, vec3(albedos[0].a, albedos[1].a, albedos[2].a), contrast);

    albedo = albedos[0] * w.x + albedos[1] * w.y + albedos[2] * w.z;
    surface = surfaces[0] * w.x + surfaces[1] * w.y + surfaces[2] * w.z;

}

float HexHeight(int layer, vec2 metres, vec2 gx, vec2 gy, float scale) {

    HexTaps taps = HexLattice(layer, metres, scale);
    vec3 prior = HexPrior(taps.weights, 7.0);
    vec3 heights = vec3(0.0);

    for (int i = 0; i < 3; i++) {

        if (prior[i] == 0.0) {

            continue;

        }

        heights[i] = textureGrad(albedoMaps, taps.uv[i], taps.rotation[i] * (gx * scale), taps.rotation[i] * (gy * scale)).a;

    }

    return dot(HexWeights(prior, heights, 0.6), heights);

}

vec2 PlaneCoords(vec3 v, int axis) {

    return axis == 0 ? v.zy : axis == 1 ? v.xz : v.xy;

}

vec3 FromPlane(vec2 c, int axis) {

    return axis == 0 ? vec3(0.0, c.y, c.x) : axis == 1 ? vec3(c.x, 0.0, c.y) : vec3(c.x, c.y, 0.0);

}

int MajorAxis(vec3 n) {

    vec3 a = abs(n);

    return a.x > a.y && a.x > a.z ? 0 : a.y > a.z ? 1 : 2;

}

// Biplanar mapping (Quilez): only the two planes facing the normal most, and the second only where the normal leans toward it.
DetailSample SampleDetail(int layer, vec3 position, vec3 dx, vec3 dy, vec3 normal, float scale, float blur, float sharpness, float contrast, bool surfaced, vec4 inverseMean) {

    vec3 a = abs(normal);
    int major = MajorAxis(normal);
    int minor = a.x < a.y && a.x <= a.z ? 0 : a.y <= a.z ? 1 : 2;
    int median = 3 - major - minor;
    vec2 w = clamp((vec2(a[major], a[median]) - 0.5773) / (1.0 - 0.5773), vec2(1e-3, 0.0), vec2(1.0));

    w /= w.x + w.y;

    vec4 albedo = vec4(0.0);
    vec4 surface = vec4(0.0);
    vec3 normalOffset = vec3(0.0);

    // One call site for both planes: every inlined copy of the lattice and its six fetches costs registers across the whole shader.
    int planes = w.y > 0.02 ? 2 : 1;

    for (int k = 0; k < planes; k++) {

        int axis = k == 0 ? major : median;
        float share = k == 0 ? w.x : w.y;
        vec4 planeAlbedo;
        vec4 planeSurface;

        HexPlane(layer, PlaneCoords(position, axis), PlaneCoords(dx, axis), PlaneCoords(dy, axis), scale, blur, sharpness, contrast, surfaced, planeAlbedo, planeSurface);

        albedo += planeAlbedo * share;
        surface += planeSurface * share;
        normalOffset += FromPlane(planeSurface.xy, axis) * share;

    }

    DetailSample d;

    d.albedo = albedo.rgb * inverseMean.rgb;
    d.height = albedo.a - inverseMean.w;
    d.normal = normalOffset;
    d.roughness = surface.z;
    d.occlusion = surface.w;

    return d;

}

// Weight of a tiling level: 1 while a tile spans many pixels, 0 once it shrinks to a few.
float TileFade(float metresPerPixel, float scale) {

    return 1.0 - smoothstep(0.04, 0.15, metresPerPixel * scale);

}

// The fine set up close, carried by the macro set's broader variation, which takes over alone once the fine one fades. Fade is the material's total weight; as it falls every property returns to the plain surface's, baseRoughness for roughness: a faded material once read as roughness zero, and glossed a ring of ground at the range where it faded.
DetailSample SampleMaterial(TerrainBody body, int kind, vec3 position, vec3 dx, vec3 dy, vec3 normal, float metresPerPixel, float baseRoughness, out float fade) {

    int channel = kind & (Channels - 1);
    int layer = FineLayer(body, kind);
    float scale = FineScale(body, kind);
    int macroLayer = channel < 4 ? body.macroLayers0[channel] : body.macroLayers1[channel - 4];
    float macroScale = channel < 4 ? body.macroScale0[channel] : body.macroScale1[channel - 4];
    float near = TileFade(metresPerPixel, scale);
    float far = macroLayer >= 0 ? TileFade(metresPerPixel, macroScale) : 0.0;
    DetailSample result;

    fade = max(near, far);
    result.albedo = vec3(1.0);
    result.height = 0.0;
    result.normal = vec3(0.0);
    result.roughness = baseRoughness;
    result.occlusion = 1.0;

    // Level 0 is the macro set, level 1 the fine one; a single SampleDetail call site serves both, which keeps the shader's register footprint down.
    int first = far > 0.0 ? 0 : 1;
    int last = near > 0.0 ? 1 : 0;

    for (int level = first; level <= last; level++) {

        bool fine = level == 1;

        // Only the macro set's broad variation is wanted, blended evenly and softly: on aerial sets height follows brightness, sharp seams would outline each copy, and so would its strong cavity occlusion.
        DetailSample s = SampleDetail(fine ? layer : macroLayer, position, dx, dy, normal, fine ? scale : macroScale, fine ? 1.0 : mix(1.0, 2.5, near), fine ? 7.0 : 3.0, fine ? 0.6 : 0.0, fine || near < 0.99, fine ? FineInverseMean(body, kind) : body.macroInverseMean[channel]);

        if (!fine) {

            vec3 excess = s.albedo - 1.0;
            float shifted = clamp(s.roughness + (channel < 4 ? body.macroRoughnessShift0[channel] : body.macroRoughnessShift1[channel - 4]), 0.0, 1.0);

            // Alone, it is all there is to see.
            result.albedo = 1.0 + far * mix(0.95, 0.5, near) * excess / (1.0 + mix(0.7, 2.0, near) * abs(excess));
            result.height = s.height;
            result.normal = s.normal * far * 0.6;
            result.roughness = mix(baseRoughness, shifted, far);
            result.occlusion = mix(1.0, s.occlusion, 0.3 * far);

        } else {

            vec3 carried = s.albedo * mix(vec3(1.0), result.albedo, 0.6 * far);

            result.albedo = mix(result.albedo, carried, near);
            result.height = mix(result.height, s.height, near);
            result.normal = result.normal * (1.0 - 0.5 * near) + s.normal * near;
            result.roughness = mix(result.roughness, s.roughness, near);
            result.occlusion = mix(result.occlusion, s.occlusion, near);

        }

    }

    return result;

}

// Fade of the material's broadest level, the one that shows furthest.
float MaterialReach(TerrainBody body, int kind, float metresPerPixel) {

    int channel = kind & (Channels - 1);
    float scale = FineScale(body, kind);
    int macroLayer = channel < 4 ? body.macroLayers0[channel] : body.macroLayers1[channel - 4];
    float macroScale = channel < 4 ? body.macroScale0[channel] : body.macroScale1[channel - 4];

    return TileFade(metresPerPixel, macroLayer >= 0 ? min(scale, macroScale) : scale);

}
