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
    vec4 settlements;
    vec4 streets;
    vec4 imagery;
    vec4 site;
    vec4 pad;
    vec4 canopy;

    // ScatterCatalog.CanopyShares: CanopyBands latitude bands of CoverCount covers, four to a vector.
    vec4 canopyShares[41];
    vec4 palette[8];
    vec4 inverseMean[8];
    vec4 macroInverseMean[8];
    ivec4 groundSlots[5];
    vec4 trust0;
    vec4 trust1;

    // rgb: linear balance applied to imagery; w: how strongly streamed imagery re-sorts grass, dry and beach.
    vec4 balance;

    // rgb: linear haze taken off imagery before the balance.
    vec4 haze;

};

// The channel slot carrying a land cover's ground material, or -1.
int GroundSlot(TerrainBody body, uint cover) {

    uint c = min(cover, 19u);

    return body.groundSlots[c >> 2u][c & 3u];

}

float ImageryTrust(TerrainBody body, int channel) {

    return channel < 4 ? body.trust0[channel] : body.trust1[channel - 4];

}

layout(set = 1, binding = 0) uniform TerrainBodies {

    TerrainBody bodies[4];

} terrain;

// BC3: rgb albedo (sRGB), a height.
layout(set = 1, binding = 1) uniform sampler2DArray albedoMaps;

// BC3: a normal x, g normal y, r roughness, b occlusion.
layout(set = 1, binding = 2) uniform sampler2DArray surfaceMaps;

// Baked tiles, one layer per tile with a border around the node: albedo (sRGB), height normalised to [-1, 1], and TerrainCover classes.
layout(set = 1, binding = 3) uniform sampler2DArray albedoTiles;
layout(set = 1, binding = 4) uniform sampler2DArray heightTiles;
layout(set = 1, binding = 5) uniform usampler2DArray coverTiles;

// Streamed Web Mercator tiles, a toroidal window of ImageryTiles by ImageryTiles per layer, one zoom per layer. Mirrors ImageryStreamer.
layout(set = 1, binding = 6) uniform sampler2DArray imageryClipmap;

const int ImageryLevels = 6;
const float ImageryTiles = 8.0;

// Web Mercator position in whole-world units, from a body-fixed direction; y runs south.
vec2 MercatorOf(vec3 bodyUp) {

    float latitude = asin(clamp(bodyUp.y, -1.0, 1.0));
    float longitude = atan(-bodyUp.z, bodyUp.x);

    return vec2(longitude * (0.5 / PI) + 0.5, 0.5 - log(tan(0.25 * PI + 0.5 * latitude)) * (0.5 / PI));

}

// Streamed imagery from the finest level that is loaded here and not finer than a pixel, blended up from the coarser ones; a is its coverage.
vec4 StreamedImagery(vec2 mercator, vec2 mercatorDx, vec2 mercatorDy, float metresPerPixel, float latitudeCos) {

    vec4 result = vec4(0.0);

    if (abs(mercator.y - 0.5) > 0.49) {

        return result;

    }

    // Metres per texel at zoom 0; the zoom whose texel matches a pixel.
    float zoomZero = 2.0 * PI * frame.imageryParams.w * latitudeCos / 256.0;
    float sharp = log2(zoomZero / max(metresPerPixel, 1e-3));

    for (int level = ImageryLevels - 1; level >= 0; level--) {

        vec4 window = frame.imageryWindows[level];

        if (window.w < 0.5) {

            continue;

        }

        float tiles = exp2(window.z);
        vec2 tile = mercator * tiles;
        vec2 local = vec2(mod(tile.x - window.x, tiles), tile.y - window.y);

        if (any(lessThan(local, vec2(0.0))) || any(greaterThanEqual(local, vec2(ImageryTiles)))) {

            continue;

        }

        ivec2 cell = ivec2(floor(local + window.xy)) & ivec2(int(ImageryTiles) - 1);
        int slot = cell.y * int(ImageryTiles) + cell.x;
        ivec4 masks = frame.imageryMasks[level / 2];
        int word = (level & 1) == 0 ? (slot < 32 ? masks.x : masks.y) : (slot < 32 ? masks.z : masks.w);

        if ((word & (1 << (slot & 31))) == 0) {

            continue;

        }

        // Fades in towards the window's middle and where its texels are at least a pixel wide.
        vec2 edge = min(local, vec2(ImageryTiles) - local);
        float weight = clamp(min(edge.x, edge.y) - 0.5, 0.0, 1.0) * clamp(sharp + 0.75 - window.z, 0.0, 1.0);

        if (weight <= 0.0) {

            continue;

        }

        vec2 uv = mod(tile, ImageryTiles) / ImageryTiles;
        vec3 color = textureGrad(imageryClipmap, vec3(uv, float(level)), mercatorDx * tiles / ImageryTiles, mercatorDy * tiles / ImageryTiles).rgb;

        result.rgb = result.a > 0.0 ? mix(result.rgb, color, weight) : color;
        result.a = max(result.a, weight);

    }

    return result;

}

// Must match TerrainTileFormat.
const float TileInterior = 128.0;
const float TileBorder = 4.0;
const float TileSize = TileInterior + 2.0 * TileBorder;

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

// Hex-tiling (Mikkelsen 2022): each vertex of a near-equilateral lattice owns a randomly turned and shifted copy of the texture. Power-of-two spacing closes the lattice across NearDetailPeriod.
HexTaps HexLattice(int layer, vec2 metres, float scale) {

    float spacing = clamp(exp2(ceil(log2(1.0 / scale))), 1.0, NearDetailPeriod);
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

// Weights peaked toward the nearest vertex by sharpness; a copy that would add almost nothing is left out and never fetched.
vec3 HexPrior(vec3 barycentric, float sharpness) {

    vec3 w = pow(barycentric, vec3(sharpness));

    w /= w.x + w.y + w.z;

    return w * step(0.01, w);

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

    vec4 albedo;
    vec4 surface;

    HexPlane(layer, PlaneCoords(position, major), PlaneCoords(dx, major), PlaneCoords(dy, major), scale, blur, sharpness, contrast, surfaced, albedo, surface);

    vec3 normalOffset = FromPlane(surface.xy, major) * w.x;

    albedo *= w.x;
    surface *= w.x;

    if (w.y > 0.02) {

        vec4 a2;
        vec4 s2;

        HexPlane(layer, PlaneCoords(position, median), PlaneCoords(dx, median), PlaneCoords(dy, median), scale, blur, sharpness, contrast, surfaced, a2, s2);

        albedo += a2 * w.y;
        surface += s2 * w.y;
        normalOffset += FromPlane(s2.xy, median) * w.y;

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

// The fine set up close, carried by the macro set's broader variation, which takes over alone once the fine one fades. Fade is the material's total weight.
DetailSample SampleMaterial(TerrainBody body, int channel, vec3 position, vec3 dx, vec3 dy, vec3 normal, float metresPerPixel, out float fade) {

    int layer = channel < 4 ? body.layers0[channel] : body.layers1[channel - 4];
    float scale = channel < 4 ? body.tileScale0[channel] : body.tileScale1[channel - 4];
    int macroLayer = channel < 4 ? body.macroLayers0[channel] : body.macroLayers1[channel - 4];
    float macroScale = channel < 4 ? body.macroScale0[channel] : body.macroScale1[channel - 4];
    float near = TileFade(metresPerPixel, scale);
    float far = macroLayer >= 0 ? TileFade(metresPerPixel, macroScale) : 0.0;
    DetailSample result;

    fade = max(near, far);
    result.albedo = vec3(1.0);
    result.height = 0.0;
    result.normal = vec3(0.0);
    result.roughness = 0.0;
    result.occlusion = 1.0;

    if (far > 0.0) {

        // Only the macro set's broad variation is wanted, blended evenly and softly: on aerial sets height follows brightness, sharp seams would outline each copy, and so would its strong cavity occlusion.
        result = SampleDetail(macroLayer, position, dx, dy, normal, macroScale, 2.5, 3.0, 0.0, near < 0.99, body.macroInverseMean[channel]);
        vec3 excess = result.albedo - 1.0;

        result.albedo = 1.0 + 0.5 * excess / (1.0 + 2.0 * abs(excess));
        result.normal *= far * 0.6;
        result.occlusion = mix(1.0, result.occlusion, 0.3);

    }

    if (near > 0.0) {

        DetailSample fine = SampleDetail(layer, position, dx, dy, normal, scale, 1.0, 7.0, 0.6, true, body.inverseMean[channel]);
        vec3 carried = fine.albedo * mix(vec3(1.0), result.albedo, 0.6 * far);

        result.albedo = mix(result.albedo, carried, near);
        result.height = mix(result.height, fine.height, near);
        result.normal = result.normal * (1.0 - 0.5 * near) + fine.normal * near;
        result.roughness = far > 0.0 ? mix(result.roughness, fine.roughness, near) : fine.roughness;
        result.occlusion = far > 0.0 ? mix(result.occlusion, fine.occlusion, near) : fine.occlusion;

    }

    return result;

}

// Fade of the material's broadest level, the one that shows furthest.
float MaterialReach(TerrainBody body, int channel, float metresPerPixel) {

    float scale = channel < 4 ? body.tileScale0[channel] : body.tileScale1[channel - 4];
    int macroLayer = channel < 4 ? body.macroLayers0[channel] : body.macroLayers1[channel - 4];
    float macroScale = channel < 4 ? body.macroScale0[channel] : body.macroScale1[channel - 4];

    return TileFade(metresPerPixel, macroLayer >= 0 ? min(scale, macroScale) : scale);

}

// Imagery as linear albedo: gained, its haze taken off, then balanced.
vec3 CorrectImagery(TerrainBody body, vec3 color, float gain) {

    return max(color * gain - body.haze.rgb, 0.0) * body.balance.rgb;

}
