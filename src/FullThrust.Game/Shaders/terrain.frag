#version 450

#include "common.glsl"
#include "terrain_push.glsl"
#include "terrain_materials.glsl"
#include "ocean.glsl"

layout(location = 0) in vec3 vWorldPosition;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec4 vSurface;
layout(location = 3) in vec3 vDetail;
layout(location = 4) in float vHeight;
layout(location = 5) in vec3 vUp;
layout(location = 6) in vec3 vBodyNormal;
layout(location = 7) in vec4 vWeights0;
layout(location = 8) in vec4 vWeights1;
layout(location = 9) in vec2 vTileUv;
layout(location = 12) in vec3 vNear;

layout(location = 0) out vec4 outColor;

// PCG-style integer hash; sine hashes lose precision and show grid artefacts at large cell indices.
float Hash(vec3 cell, float period) {

    uvec3 v = uvec3(ivec3(mod(cell, vec3(period))));

    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;

    return float(v.x & 0xFFFFFFu) / 16777215.0;

}

// Value noise with an integer period that divides DetailPeriod, so it tiles seamlessly.
float ValueNoise(vec3 p, float period) {

    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);

    float n000 = Hash(i, period);
    float n100 = Hash(i + vec3(1, 0, 0), period);
    float n010 = Hash(i + vec3(0, 1, 0), period);
    float n110 = Hash(i + vec3(1, 1, 0), period);
    float n001 = Hash(i + vec3(0, 0, 1), period);
    float n101 = Hash(i + vec3(1, 0, 1), period);
    float n011 = Hash(i + vec3(0, 1, 1), period);
    float n111 = Hash(i + vec3(1, 1, 1), period);

    return mix(mix(mix(n000, n100, u.x), mix(n010, n110, u.x), u.y), mix(mix(n001, n101, u.x), mix(n011, n111, u.x), u.y), u.z);

}

// Ground variation below the mesh resolution, from 128 m down to 4 m where detail textures take over; octaves fade under a pixel.
float Detail(vec3 p) {

    float footprint = length(fwidth(p));
    float sum = 0.0;
    float amplitude = 0.5;
    float scale = 1.0 / 128.0;

    for (int octave = 0; octave < 6; octave++) {

        float fade = 1.0 - smoothstep(0.3, 1.0, footprint * scale);

        // Octaves only get finer, so once one is below a pixel the rest are too.
        if (fade <= 0.0) {

            break;

        }

        sum += (ValueNoise(p * scale, DetailPeriod * scale) - 0.5) * amplitude * fade;
        amplitude *= 0.75;
        scale *= 2.0;

    }

    return sum;

}

vec3 SrgbToLinear(vec3 c) {

    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c));

}

// Turns the city lattice against the town lattice, so their cells never line up into rows.
const mat3 Tilt = mat3(0.36, 0.48, -0.8, -0.8, 0.6, 0.0, 0.48, 0.64, 0.6);

// PCG4D (Jarzynski and Olano 2020): jitter and a lottery value for one lattice cell.
vec4 CellRandom(vec3 cell, uint seed) {

    uvec4 v = uvec4(uvec3(ivec3(cell)), seed);

    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.w;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v.w += v.y * v.z;
    v ^= v >> 16u;
    v.x += v.y * v.w;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v.w += v.y * v.z;

    return vec4(v & 0xFFFFFFu) / 16777215.0;

}

// Mean light of Places per unit of chance: the integral of one place's profile over the rank-size law.
const float PlacesMean = 0.010;

// Roads out of each place: their lit width in metres, brightness against a village core, and how many leave it.
const float RoadWidth = 30.0;
const float RoadLight = 0.2;
const int Roads = 3;

// The place lighting a pixel most: its lattice random values, the pixel's offset from it in the tangent plane in cells, and its glow there.
struct Nearest {

    vec4 random;
    vec2 offset;
    float glow;

};

// Places on a jittered lattice, q in cells on a sphere spanned locally by east and north: sizes follow a rank-size law, so most are villages and only a few grow large.
float Places(vec3 q, vec3 east, vec3 north, float footprint, float roadWidth, float chance, float warp, float ragged, uint seed, inout Nearest nearest) {

    vec3 base = floor(q - 0.5);
    float sphere = length(q);
    float light = 0.0;
    float width = max(roadWidth, footprint);

    for (int i = 0; i < 8; i++) {

        vec3 cell = base + vec3(i & 1, (i >> 1) & 1, i >> 2);
        vec4 r = CellRandom(cell, seed);
        vec3 centre = normalize(cell + r.xyz) * sphere;

        // A place drops onto the surface and belongs to the cell it lands in, so every cell the surface crosses can hold one.
        if (r.w >= chance || floor(centre) != cell) {

            continue;

        }

        // Zipf's law: the share of places larger than a size falls as one over that size.
        float size = 0.03 / max(r.w / chance, 0.03);
        float radius = 0.3 * sqrt(size);

        // Kept within half a cell even when warped, so the eight nearest cells hold every place that reaches this pixel.
        float spread = min(sqrt(radius * radius + footprint * footprint), 0.3);
        float t = distance(q, centre) * (0.6 + 0.8 * warp) / spread;

        // A dense core inside a dimmer sprawl whose edge frays into fingers and gaps.
        float profile = 0.55 * exp(-8.0 * t * t) + 0.45 * (1.0 - smoothstep(0.35, 0.75, t + (ragged - 0.5) * 0.9));

        float glow = (0.3 + 0.7 * size) * radius * radius / (spread * spread) * profile * 2.0;

        // Roads leave along hashed headings, lit for a stretch towards the neighbours; they end within half a cell, so the search still finds them.
        vec3 offset = q - centre;
        vec2 level = vec2(dot(offset, east), dot(offset, north));
        float roads = 0.0;

        for (int k = 0; k < Roads; k++) {

            // Each road gets its own heading, length and traffic, so no place wears a regular star.
            float heading = 6.2831853 * fract(r.x * 7.31 + float(k) * (0.27 + 0.2 * r.z));
            float end = 0.2 + 0.25 * fract(r.y * 5.3 + float(k) * 0.618);
            float traffic = 0.5 + fract(r.z * 9.1 + float(k) * 0.41);
            vec2 along = vec2(cos(heading), sin(heading));
            float reach = dot(level, along);
            float across = level.x * along.y - level.y * along.x;

            roads += traffic * exp(-across * across / (width * width)) * smoothstep(radius * 0.4, radius, reach) * (1.0 - smoothstep(end * 0.6, end, reach));

        }

        glow += roads * RoadLight * (0.4 + 0.6 * sqrt(size)) * roadWidth / width;
        light += glow;

        if (glow > nearest.glow) {

            nearest.random = r;
            nearest.offset = level;
            nearest.glow = glow;

        }

    }

    // Once places shrink below a pixel their light averages out rather than sparkling.
    return mix(light, chance * PlacesMean, smoothstep(0.2, 0.37, footprint));

}

// Street grid of the place lighting this pixel most, turned to its own heading: lit streets between blocks that are dark or bright, averaging one.
float Streets(Nearest place, float metresPerCell, vec4 streets, float metresPerPixel, uint seed) {

    float block = streets.y * (0.75 + 0.5 * place.random.z);
    float fade = smoothstep(block * 0.2, block * 0.6, metresPerPixel);

    if (fade >= 1.0 || place.glow <= 0.0) {

        return 1.0;

    }

    float angle = 1.5707963 * place.random.y;
    vec2 local = mat2(cos(angle), sin(angle), -sin(angle), cos(angle)) * place.offset * metresPerCell / block;
    float edge = min(0.5 - abs(fract(local.x) - 0.5), 0.5 - abs(fract(local.y) - 0.5)) * block;
    float soft = max(metresPerPixel, 1.0) * 0.5;
    float street = 1.0 - smoothstep(streets.z * 0.5 - soft, streets.z * 0.5 + soft, edge);

    // Parks and yards stay dark, busy blocks glow; the streets take the rest so the whole still averages one.
    float lot = 0.6 * CellRandom(vec3(floor(local), 0.0), seed + 104729u).x;
    float share = 2.0 * streets.z / block;
    float lamps = (1.0 - 0.3 * (1.0 - share)) / share;

    return mix(mix(lot, lamps, street), 1.0, fade);

}

// Mean light of Farms per unit of chance.
const float FarmsMean = 2.5e-4;

// Lone farmsteads on a lattice of their own, q in cells: one yard light each, spread over the pixel and averaged out from afar.
float Farms(vec3 q, float footprint, float chance, uint seed) {

    if (footprint > 0.37) {

        return chance * FarmsMean;

    }

    vec3 base = floor(q - 0.5);
    float sphere = length(q);
    float light = 0.0;

    for (int i = 0; i < 8; i++) {

        vec3 cell = base + vec3(i & 1, (i >> 1) & 1, i >> 2);
        vec4 r = CellRandom(cell, seed);
        vec3 centre = normalize(cell + r.xyz) * sphere;

        if (r.w >= chance || floor(centre) != cell) {

            continue;

        }

        float radius = 0.025;
        float spread = min(sqrt(radius * radius + footprint * footprint), 0.4);
        float t = distance(q, centre) / spread;

        light += radius * radius / (spread * spread) * exp(-4.0 * t * t) * (0.25 + 0.5 * r.w / chance);

    }

    return mix(light, chance * FarmsMean, smoothstep(0.2, 0.37, footprint));

}

// Night-side city lights in cd/m2: settled regions from untiled noise, villages and towns on one lattice, cities on a coarser tilted one.
vec3 CityLights(vec3 direction, vec3 detail, float height, float metresPerPixel, float radiansPerPixel, vec4 settlements, vec4 streets, float luminance) {

    // Towns favour wet lowlands and coasts, and shun ice, bare rock and the high deserts.
    float habitable = clamp(vWeights0.x + 0.3 * vWeights0.y + 0.8 * vWeights0.w - vWeights1.y - 0.5 * vWeights1.x, 0.0, 1.0);
    float lowland = exp(-max(height, 0.0) / 900.0);
    float temperate = 1.0 - smoothstep(0.82, 0.92, abs(direction.y));
    float livable = habitable * lowland * temperate;

    if (livable <= 0.0) {

        return vec3(0.0);

    }

    vec3 d = direction * 3.0;
    float region = ValueNoise(d, DetailPeriod) * 0.5 + ValueNoise(Tilt * d * 2.7, DetailPeriod) * 0.3 + ValueNoise(d * 7.9 + 31.0, DetailPeriod) * 0.2;

    // The fbm's spread is about 0.1, so this threshold leaves roughly the settled share above it.
    float threshold = 0.5 + (0.5 - settlements.z) * 0.26;
    float settled = smoothstep(threshold - 0.06, threshold + 0.06, region) * livable;

    if (settled <= 0.0) {

        return vec3(0.0);

    }

    uint seed = uint(settlements.w);
    vec3 towns = direction * settlements.x;
    vec3 cities = Tilt * direction * settlements.y;

    float townWarp = ValueNoise(towns * 1.7, DetailPeriod) * 0.6 + ValueNoise(towns * 6.3 + 11.0, DetailPeriod) * 0.4;
    float cityWarp = ValueNoise(cities * 2.3, DetailPeriod) * 0.5 + ValueNoise(cities * 7.1 + 17.0, DetailPeriod) * 0.3 + ValueNoise(cities * 23.0 + 3.0, DetailPeriod) * 0.2;

    // Frayed edges down to a couple of hundred metres, settling to their mean once a pixel spans them.
    float ragged = 0.5;

    if (metresPerPixel < 1200.0) {

        ragged = mix(ValueNoise(towns * 19.0, DetailPeriod) * 0.6 + ValueNoise(towns * 47.0 + 7.0, DetailPeriod) * 0.4, 0.5, smoothstep(150.0, 1200.0, metresPerPixel));

    }

    // Places crowd into corridors a few hundred kilometres long, leaving thin country between them.
    float crowding = settled * (0.3 + 1.4 * ValueNoise(Tilt * direction * 24.0 + 5.0, DetailPeriod));

    // The tangent plane here; the city lattice sees it through the same tilt as its cells.
    vec3 east = normalize(cross(vec3(0.0, 1.0, 0.0), direction));
    vec3 north = cross(direction, east);

    Nearest town = Nearest(vec4(0.0), vec2(0.0), 0.0);
    Nearest city = Nearest(vec4(0.0), vec2(0.0), 0.0);

    float townLight = Places(towns, east, north, radiansPerPixel * settlements.x, RoadWidth * settlements.x / streets.x, min(0.7 * crowding, 1.0), townWarp, ragged, seed, town);
    float cityLight = 2.5 * Places(cities, Tilt * east, Tilt * north, radiansPerPixel * settlements.y, RoadWidth * settlements.y / streets.x, 0.5 * crowding, cityWarp, ragged, seed + 7919u, city);

    city.glow *= 2.5;

    float grid = city.glow > town.glow ? Streets(city, streets.x / settlements.y, streets, metresPerPixel, seed) : Streets(town, streets.x / settlements.x, streets, metresPerPixel, seed);
    float districts = mix(0.3 + 1.4 * texture(cloudNoise, detail * (1.0 / 16384.0) + vec3(0.23, 0.91, 0.57)).b, 1.0, smoothstep(300.0, 2500.0, metresPerPixel));
    float farms = Farms(direction * streets.w, radiansPerPixel * streets.w, min(0.6 * crowding, 1.0), seed + 15485863u);

    float density = (townLight + cityLight) * grid * districts + farms;
    vec3 sodium = vec3(1.0, 0.62, 0.3);

    return mix(sodium, vec3(1.0, 0.9, 0.75), smoothstep(0.4, 1.2, density)) * density * luminance;

}

const int Picks = 3;

// Tile height in metres along the tile's u and v over a central difference of the given half width in texels.
vec2 TileSlope(vec3 coord, float halfWidth, float metresPerUnit) {

    float e = halfWidth / TileSize;
    float du = textureLod(heightTiles, coord + vec3(e, 0.0, 0.0), 0.0).r - textureLod(heightTiles, coord - vec3(e, 0.0, 0.0), 0.0).r;
    float dv = textureLod(heightTiles, coord + vec3(0.0, e, 0.0), 0.0).r - textureLod(heightTiles, coord - vec3(0.0, e, 0.0), 0.0).r;

    return vec2(du, dv) * (metresPerUnit / (2.0 * e));

}

// Relief the mesh is too coarse to carry: the tile's slope at its own texel minus its slope across one mesh quad, applied as a surface gradient (Mikkelsen 2020).
vec3 TileRelief(vec3 normal, vec3 coord, int levels, float metresPerUnit, vec3 dpdx, vec3 dpdy) {

    // A chunk spans the tile's 128 texels with 32 quads at the tile's own level, and half as many texels per quad for each level deeper.
    float quad = exp2(2.0 - float(levels));
    vec2 slope = TileSlope(coord, 0.5, metresPerUnit) - TileSlope(coord, 0.5 * quad, metresPerUnit);

    vec2 uvdx = dFdx(coord.xy);
    vec2 uvdy = dFdy(coord.xy);
    vec3 r1 = cross(dpdy, normal);
    vec3 r2 = cross(normal, dpdx);
    float det = dot(dpdx, r1);

    if (abs(det) < 1e-12) {

        return normal;

    }

    vec3 gradU = (r1 * uvdx.x + r2 * uvdy.x) / det;
    vec3 gradV = (r1 * uvdx.y + r2 * uvdy.y) / det;

    return normalize(normal - slope.x * gradU - slope.y * gradV);

}

// Must match TerrainWater.LakeDepth and ShelfDepth.
const float LakeDepth = 4.0;
const float ShelfDepth = 1.5;

// Blue light lost per metre of water, down and back up; the other channels follow as powers of the blue transmittance.
const vec3 WaterAbsorption = vec3(0.9, 0.16, 0.08);

// What the cover tiles say about water around a pixel, from the same 3x3 quadratic B-spline as TerrainWater on the CPU.
struct TileWater {

    float water;
    float sea;
    float level;

    // Filtered over the texels rather than taken from one depth, so bank edges fade instead of outlining.
    float transmittance;
    float depth;

};

vec3 QuadraticWeights(float f) {

    return vec3(0.5 * (0.5 - f) * (0.5 - f), 0.75 - f * f, 0.5 * (0.5 + f) * (0.5 + f));

}

TileWater SampleTileWater(vec3 coord, float heightScale) {

    vec2 t = coord.xy * TileSize - 0.5;
    vec2 nearest = floor(t + 0.5);
    vec3 wx = QuadraticWeights(t.x - nearest.x);
    vec3 wy = QuadraticWeights(t.y - nearest.y);
    ivec2 base = ivec2(nearest) - 1;
    int layer = int(coord.z);

    TileWater result = TileWater(0.0, 0.0, 0.0, 0.0, 0.0);
    float lakeHeight = 0.0;

    for (int j = 0; j < 3; j++) {

        for (int i = 0; i < 3; i++) {

            float w = wx[i] * wy[j];
            ivec3 texel = ivec3(base + ivec2(i, j), layer);
            uint c = texelFetch(coverTiles, texel, 0).r;

            if (c == 1u || c == 2u) {

                float h = texelFetch(heightTiles, texel, 0).r * heightScale;
                float depth = c == 1u ? max(-h, ShelfDepth) : LakeDepth;

                result.water += w;
                result.sea += c == 1u ? w : 0.0;
                lakeHeight += c == 2u ? w * h : 0.0;
                result.transmittance += w * exp(-WaterAbsorption.b * depth);
                result.depth += w * min(depth, 300.0);

            } else {

                result.transmittance += w;

            }

        }

    }

    result.level = result.water > 0.0 ? lakeHeight / result.water : 0.0;

    return result;

}

// Cubic B-spline of the tile heights from four bilinear taps, matching the CPU mesh's own filter.
float SplineHeight(vec3 coord, float heightScale) {

    vec2 t = coord.xy * TileSize - 0.5;
    vec2 i = floor(t);
    vec2 f = t - i;
    vec2 s = 1.0 - f;
    vec2 w0 = s * s * s / 6.0;
    vec2 w1 = (4.0 + 3.0 * f * f * f - 6.0 * f * f) / 6.0;
    vec2 w2 = (1.0 + 3.0 * f + 3.0 * f * f - 3.0 * f * f * f) / 6.0;
    vec2 w3 = f * f * f / 6.0;
    vec2 g0 = w0 + w1;
    vec2 g1 = w2 + w3;
    vec2 p0 = (i - 0.5 + w1 / g0) / TileSize;
    vec2 p1 = (i + 1.5 + w3 / g1) / TileSize;

    float a = textureLod(heightTiles, vec3(p0.x, p0.y, coord.z), 0.0).r;
    float b = textureLod(heightTiles, vec3(p1.x, p0.y, coord.z), 0.0).r;
    float c = textureLod(heightTiles, vec3(p0.x, p1.y, coord.z), 0.0).r;
    float d = textureLod(heightTiles, vec3(p1.x, p1.y, coord.z), 0.0).r;

    return (g0.y * (g0.x * a + g1.x * b) + g1.y * (g0.x * c + g1.x * d)) * heightScale;

}

// Texels from the nearest land within three, as a smooth minimum over round texels, so surf lines bend with the coast instead of stepping with the texels.
float ShoreDistance(vec3 coord) {

    vec2 t = coord.xy * TileSize - 0.5;
    ivec2 centre = ivec2(floor(t + 0.5));
    int layer = int(coord.z);
    float near = 0.0;

    for (int j = -3; j <= 3; j++) {

        for (int i = -3; i <= 3; i++) {

            ivec2 texel = centre + ivec2(i, j);
            uint c = texelFetch(coverTiles, ivec3(texel, layer), 0).r;

            if (c != 1u && c != 2u) {

                near += exp(-4.0 * length(t - vec2(texel)));

            }

        }

    }

    return near > 0.0 ? max(-log(near) / 4.0 - 0.5, 0.0) : 1e3;

}

// The deepest bed some reach in texels around, in metres: an open coast shelves away into deep water, a lagoon stays shallow.
float OpenWaterNearby(vec3 coord, float heightScale, float reach) {

    float e = reach / TileSize;
    float a = textureLod(heightTiles, coord + vec3(e, 0.0, 0.0), 0.0).r;
    float b = textureLod(heightTiles, coord - vec3(e, 0.0, 0.0), 0.0).r;
    float c = textureLod(heightTiles, coord + vec3(0.0, e, 0.0), 0.0).r;
    float d = textureLod(heightTiles, coord - vec3(0.0, e, 0.0), 0.0).r;

    return min(min(a, b), min(c, d)) * heightScale;

}

float Smoother(float t) {

    return t * t * t * (t * (t * 6.0 - 15.0) + 10.0);

}

// Must match TerrainWater.DuneHeight and Dune.
const float DuneHeight = 2.5;

float Dune(float inland, float sea) {

    return DuneHeight * sea * smoothstep(0.12, 0.38, inland) * (1.0 - smoothstep(0.5, 0.9, inland));

}

// Signed metres above the water, shaped exactly as TerrainWater.Shape shapes the mesh.
float ShapedShore(float height, TileWater tw) {

    float relative = height - tw.level;
    float t = clamp(2.0 * (tw.water - 0.5), -1.0, 1.0);

    if (t >= 0.0) {

        float ease = Smoother(t);
        float sea = clamp(tw.sea / tw.water, 0.0, 1.0);

        return -max(mix(LakeDepth * ease, max(-relative, 0.0) * ease, sea), ShelfDepth * t);

    }

    float sea = clamp(tw.sea / max(tw.water, 1e-4), 0.0, 1.0);

    return Smoother(-t) * max(relative, 0.0) + smoothstep(0.8, 1.0, -t) * min(relative, 0.0) + Dune(-t, sea);

}

// Must match ScatterCatalog.CanopyBands and TerrainCovers.Count.
const int CanopyBands = 9;
const uint CoverCount = 18u;

// Share of the ground scatter trees crown, from the four nearest cover texels, between the bands either side of this latitude.
float CanopyShare(uvec4 classes, vec4 weights, vec3 bodyUp) {

    float latitude = degrees(asin(clamp(abs(bodyUp.y), 0.0, 1.0)));
    float band = clamp(latitude / (90.0 / float(CanopyBands)) - 0.5, 0.0, float(CanopyBands - 1));
    uint low = uint(band);
    uint high = min(low + 1u, uint(CanopyBands - 1));
    float share = 0.0;

    for (int i = 0; i < 4; i++) {

        uint c = min(classes[i], CoverCount - 1u);
        uint a = low * CoverCount + c;
        uint b = high * CoverCount + c;
        float lowShare = terrain.bodies[TerrainSlot()].canopyShares[a >> 2u][a & 3u];
        float highShare = terrain.bodies[TerrainSlot()].canopyShares[b >> 2u][b & 3u];

        share += weights[i] * mix(lowShare, highShare, fract(band));

    }

    return share;

}

void main() {

    TerrainBody body = terrain.bodies[TerrainSlot()];

    vec3 n = normalize(vNormal);
    vec3 v = normalize(frame.cameraPosition.xyz - vWorldPosition);

    vec3 macro = SrgbToLinear(vSurface.rgb);
    // Derivatives are taken here, in uniform control flow, for the texture fetches inside branches below.
    vec3 detailDx = dFdx(vDetail);
    vec3 detailDy = dFdy(vDetail);
    float metresPerPixel = length(abs(detailDx) + abs(detailDy));
    vec3 bodyUp = normalize(transpose(mat3(pc.model)) * normalize(vUp));
    float radiansPerPixel = length(fwidth(bodyUp));
    bool ocean = body.deepWater.w > 0.5;
    bool streamed = TerrainSlot() == int(frame.imageryParams.z);
    vec2 mercator = MercatorOf(bodyUp);
    vec2 mercatorDx = dFdx(mercator);
    vec2 mercatorDy = dFdy(mercator);

    // Across the antimeridian the longitude wraps; the true step is the short way round.
    mercatorDx.x -= round(mercatorDx.x);
    mercatorDy.x -= round(mercatorDy.x);

    // Baked imagery, relief and land cover, where the body has tiles; the push constants are uniform, so this branch is too.
    int tileLayer = pc.body.y;
    int tileLevels = pc.body.z;
    float tileTexel = intBitsToFloat(pc.body.w);
    vec3 tileCoord = vec3(vTileUv, float(max(tileLayer, 0)));
    float imagery = 0.0;
    float fineImagery = 0.0;
    float forestShare = 0.0;
    vec3 imageryTone = vec3(0.0);
    float groundShare[8] = float[](0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0);
    TileWater tileWater = TileWater(0.0, 0.0, 0.0, 1.0, 0.0);

    if (tileLayer >= 0) {

        imagery = 1.0;

        vec3 image = CorrectImagery(body, texture(albedoTiles, tileCoord).rgb, body.imagery.x);
        float luma = dot(image, vec3(0.2126, 0.7152, 0.0722));

        image = max(mix(vec3(luma), image, body.imagery.y), 0.0);

        // Greyscale imagery, such as the Moon's, keeps the palette's hue at the imagery's brightness.
        vec3 hued = macro * (luma / max(dot(macro, vec3(0.2126, 0.7152, 0.0722)), 1e-4));

        macro = mix(image, hued, body.imagery.w);

        // Streamed imagery, some ten metres a texel, over the baked few hundred where it has loaded.
        if (streamed) {

            vec4 fine = StreamedImagery(mercator, mercatorDx, mercatorDy, metresPerPixel, sqrt(max(1.0 - bodyUp.y * bodyUp.y, 0.0)));

            if (fine.a > 0.0) {

                vec3 tone = CorrectImagery(body, fine.rgb, frame.imageryParams.x);
                float fineLuma = dot(tone, vec3(0.2126, 0.7152, 0.0722));

                macro = mix(macro, max(mix(vec3(fineLuma), tone, frame.imageryParams.y), 0.0), fine.a);
                fineImagery = fine.a;
                imageryTone = tone;

            }

        }

        uvec4 classes = textureGather(coverTiles, tileCoord, 0);
        vec2 f = fract(vTileUv * TileSize - 0.5);
        vec4 w = vec4((1.0 - f.x) * f.y, f.x * f.y, f.x * (1.0 - f.y), (1.0 - f.x) * (1.0 - f.y));

        forestShare = CanopyShare(classes, w, bodyUp);

        for (int i = 0; i < 4; i++) {

            int slot = GroundSlot(body, classes[i]);

            if (slot >= 0) {

                groundShare[slot] += w[i];

            }

        }

        if (ocean) {

            tileWater = SampleTileWater(tileCoord, body.imagery.z);

            // The graded apron is dry land whatever the cover data says.
            if (body.site.w > 0.0) {

                float apron = smoothstep(0.8 * body.site.w, body.site.w, length(bodyUp - body.site.xyz) * body.streets.x);

                tileWater.water *= apron;
                tileWater.sea *= apron;

            }

        }

    }

    // Signed metres above the water: per pixel from the tiles near water, shaped as the mesh is, so the shoreline is smooth between texels; else from the vertices.
    float shore = vHeight;

    if (tileWater.water > 0.0) {

        shore = ShapedShore(SplineHeight(tileCoord, body.imagery.z), tileWater);
        shore = shore < 0.0 ? min(shore, -0.01) : max(shore, 0.01);

    }

    bool lake = tileWater.water - tileWater.sea > tileWater.sea && shore < 0.0;

    float weights[8] = float[](vWeights0.x, vWeights0.y, vWeights0.z, vWeights0.w, vWeights1.x, vWeights1.y, vWeights1.z, vWeights1.w);
    int layers[8] = int[](body.layers0.x, body.layers0.y, body.layers0.z, body.layers0.w, body.layers1.x, body.layers1.y, body.layers1.z, body.layers1.w);

    // The imagery tells grass from bare soil and sand finer than the land cover does: its greenness and brightness re-sort those three.
    float regrade = body.balance.w * fineImagery;

    // The graded apron is laid to mown grass, which the imagery of the real hardstand would turn to sand.
    if (body.site.w > 0.0) {

        regrade *= mix(0.3, 1.0, smoothstep(0.8 * body.site.w, body.site.w, length(bodyUp - body.site.xyz) * body.streets.x));

    }

    if (regrade > 0.0) {

        float open = weights[0] + weights[1] + weights[3];
        float greenness = (2.0 * imageryTone.g - imageryTone.r - imageryTone.b) / max(imageryTone.r + imageryTone.g + imageryTone.b, 1e-4);

        // The strip the waves wash is beach whatever the imagery, whose shallows bleed teal onto it.
        float grass = smoothstep(0.08, 0.22, greenness) * (ocean ? smoothstep(0.4, 1.5, shore) : 1.0);
        float sand = (1.0 - grass) * smoothstep(0.14, 0.26, dot(imageryTone, vec3(0.2126, 0.7152, 0.0722)));

        weights[0] = mix(weights[0], open * grass, regrade);
        weights[1] = mix(weights[1], open * (1.0 - grass - sand), regrade);
        weights[3] = mix(weights[3], open * sand, regrade);

    }

    // Land cover lays its own ground, such as forest litter, over whatever the channels hold there, leaving patches of them showing through.
    float patches = ValueNoise(vDetail * (1.0 / 24.0) + 41.0, DetailPeriod / 24.0) * 0.65 + ValueNoise(vDetail * (1.0 / 6.0) + 5.0, DetailPeriod / 6.0) * 0.35;
    float laid = mix(0.4, 1.0, smoothstep(0.35, 0.6, patches));
    float groundTotal = 0.0;

    for (int c = 0; c < 8; c++) {

        groundShare[c] *= laid;
        groundTotal += groundShare[c];

    }

    for (int c = 0; c < 8; c++) {

        weights[c] = weights[c] * (1.0 - groundTotal) + groundShare[c];

    }

    // The heaviest channels that have a detail material; the rest keep the palette colour.
    int pick[Picks] = int[](-1, -1, -1);
    float pickWeight[Picks] = float[](0.0, 0.0, 0.0);

    for (int c = 0; c < 8; c++) {

        float w = weights[c];

        if (layers[c] < 0 || w < 0.04 || w <= pickWeight[Picks - 1]) {

            continue;

        }

        int slot = Picks - 1;

        while (slot > 0 && w > pickWeight[slot - 1]) {

            pick[slot] = pick[slot - 1];
            pickWeight[slot] = pickWeight[slot - 1];
            slot--;

        }

        pick[slot] = c;
        pickWeight[slot] = w;

    }

    vec3 bodyNormal = normalize(vBodyNormal);

    // Tile relief fades as the chunk outgrows the tile and once a texel shrinks below a pixel, where it would only sparkle.
    float relief = tileLayer >= 0 && tileLevels <= 1 ? (tileLevels == 0 ? 1.0 : 0.7) * (1.0 - smoothstep(0.75, 2.0, metresPerPixel / tileTexel)) : 0.0;

    // Shores are reshaped to meet the water, so the raw tile's sea-floor step would print there as blocky ledges.
    relief *= 1.0 - smoothstep(0.0, 0.2, tileWater.water);

    if (relief > 0.0) {

        bodyNormal = normalize(mix(bodyNormal, TileRelief(bodyNormal, tileCoord, tileLevels, body.imagery.z, detailDx, detailDy), relief));
        n = normalize(mat3(pc.model) * bodyNormal);

    }

    vec3 albedo = vec3(0.0);
    vec3 normalOffset = vec3(0.0);
    float roughness = 0.0;
    float occlusion = 0.0;
    float covered = 0.0;
    float fade = 0.0;
    float parallaxShadow = 1.0;

    // Any pick whose broadest level still shows keeps detail on; gating on the heaviest alone cut the others off in a ring around the camera.
    float visible = 0.0;

    for (int i = 0; i < Picks; i++) {

        visible = pick[i] >= 0 ? max(visible, MaterialReach(body, pick[i], metresPerPixel)) : visible;

    }

    if (visible > 0.0) {

        vec3 position = vNear;
        vec3 toCamera = transpose(mat3(pc.model)) * v;
        int first = pick[0];
        float firstScale = first < 4 ? body.tileScale0[first] : body.tileScale1[first - 4];
        int firstLayer = first < 4 ? body.layers0[first] : body.layers1[first - 4];
        float viewCosine = max(dot(toCamera, bodyNormal), 0.05);

        // Parallax occlusion on the heaviest material, where its relief would shift by more than about a pixel.
        float reliefDepth = body.palette[first].w;
        float parallaxPixels = reliefDepth * sqrt(1.0 - viewCosine * viewCosine) / viewCosine / metresPerPixel;
        float strength = TileFade(metresPerPixel, firstScale) * smoothstep(0.5, 2.0, parallaxPixels);

        if (strength > 0.0) {

            int axis = MajorAxis(bodyNormal);
            vec2 gx = PlaneCoords(detailDx, axis);
            vec2 gy = PlaneCoords(detailDy, axis);
            vec2 start = PlaneCoords(vNear, axis);
            vec2 perDepth = -PlaneCoords(toCamera, axis) / viewCosine;
            float mean = body.inverseMean[first].w;
            float depth = reliefDepth * strength;
            int steps = int(clamp(parallaxPixels, 4.0, 12.0));
            float stride = depth / float(steps);

            // The mesh sits at the material's mean height; the ray enters at the relief's top and stops at its floor.
            float ray = (mean - 1.0) * depth;
            float gap = -1e-4;
            float hit = mean * depth;

            for (int k = 1; k <= steps; k++) {

                float next = ray + stride;
                float h = HexHeight(firstLayer, start + perDepth * next, gx, gy, firstScale);
                float nextGap = next - (mean - h) * depth;

                if (nextGap >= 0.0) {

                    hit = mix(ray, next, gap / (gap - nextGap));

                    break;

                }

                ray = next;
                gap = nextGap;

            }

            vec2 landed = start + perDepth * hit;
            float landedHeight = mean - hit / max(depth, 1e-6);
            vec3 toSun = transpose(mat3(pc.model)) * frame.sunDirection.xyz;
            float sunCosine = dot(toSun, bodyNormal);

            position += FromPlane(landed - start, axis);

            // Self-shadowing: relief standing between the landing point and the sun, nearer obstacles counting more.
            if (sunCosine > 0.0 && landedHeight < 0.98) {

                vec2 perRise = PlaneCoords(toSun, axis) / max(sunCosine, 0.05);
                float blocked = 0.0;

                for (int k = 1; k <= 4; k++) {

                    float rise = (1.0 - landedHeight) * depth * float(k) / 4.0;
                    float h = HexHeight(firstLayer, landed + perRise * rise, gx, gy, firstScale);

                    blocked = max(blocked, (h - landedHeight - rise / depth) * (1.0 - float(k) / 5.0));

                }

                parallaxShadow = 1.0 - clamp(blocked * 5.0, 0.0, 1.0) * strength;

            }

        }

        DetailSample samples[Picks];
        float heightWeight[Picks];
        float top = 0.0;

        for (int i = 0; i < Picks; i++) {

            heightWeight[i] = 0.0;

            if (pick[i] < 0) {

                continue;

            }

            float materialFade;
            float scale = pick[i] < 4 ? body.tileScale0[pick[i]] : body.tileScale1[pick[i] - 4];

            samples[i] = SampleMaterial(body, pick[i], position, detailDx, detailDy, bodyNormal, metresPerPixel, materialFade);
            fade = max(fade, materialFade);

            // Heights sharpen transitions at the fine level only, so the broad copies never print.
            float contrast = 0.45 * TileFade(metresPerPixel, scale);
            float breakup = (ValueNoise(vDetail * (1.0 / 32.0) + float(pick[i]) * 17.0, DetailPeriod / 32.0) - 0.5) * 0.5;

            heightWeight[i] = pickWeight[i] + samples[i].height * contrast + breakup * contrast;
            top = max(top, heightWeight[i]);
            covered += pickWeight[i];

        }

        float total = 0.0;
        vec3 expected = vec3(0.0);
        float trusted = 0.0;

        // Only materials that take the imagery's colour say what colour it is expected to be.
        for (int i = 0; i < Picks; i++) {

            float weight = pick[i] < 0 ? 0.0 : pickWeight[i] * ImageryTrust(body, pick[i]);

            expected += pick[i] < 0 ? vec3(0.0) : body.palette[pick[i]].rgb * weight;
            trusted += weight;

        }

        vec3 toImagery = trusted > 1e-4 ? clamp(macro / max(expected / trusted, vec3(1e-3)), vec3(0.05), vec3(20.0)) : vec3(1.0);

        // Height blending: the material standing proud of the others wins near a transition.
        for (int i = 0; i < Picks; i++) {

            heightWeight[i] = pick[i] < 0 ? 0.0 : max(heightWeight[i] - top + 0.25, 0.0);
            total += heightWeight[i];

        }

        for (int i = 0; i < Picks; i++) {

            if (heightWeight[i] <= 0.0) {

                continue;

            }

            float w = heightWeight[i] / total;
            vec3 ratio = samples[i].albedo;
            float trust = ImageryTrust(body, pick[i]);

            // The texture's brightness over the palette hue with some of its own colour, pulled in log terms towards the imagery as far as the material trusts it.
            vec3 own = body.palette[pick[i]].rgb * mix(vec3(dot(ratio, vec3(0.2126, 0.7152, 0.0722))), ratio, mix(1.0, 0.4, trust));

            albedo += w * own * pow(toImagery, vec3(trust));
            normalOffset += w * samples[i].normal;
            roughness += w * samples[i].roughness;
            occlusion += w * samples[i].occlusion;

        }

    }

    // Within the scatter's reach, ground covers keep their own colour after their texture fades, so gaps between trees show floor, not the crowns the imagery photographed.
    float canopyReach = body.canopy.w > 0.0 && pc.detail.w <= 0.0 ? -pc.detail.w : 0.0;
    float beyond = canopyReach > 0.0 ? smoothstep(0.3 * canopyReach, canopyReach, length(frame.cameraPosition.xyz - vWorldPosition)) : 1.0;
    vec3 groundColor = vec3(0.0);
    float groundOwn = 0.0;

    for (int c = 0; c < 8; c++) {

        float own = groundShare[c] * (1.0 - ImageryTrust(body, c));

        groundColor += own * body.palette[c].rgb;
        groundOwn += own;

    }

    if (groundOwn > 0.0) {

        macro = mix(macro, groundColor / groundOwn, groundOwn * (1.0 - beyond));

    }

    float detail = fade * clamp(covered, 0.0, 1.0);

    Surface s;

    s.albedo = mix(macro, albedo, detail);

    // Bright imagery, glare off roofs or bare limestone, would turn bare ground to snow: soil and dry sand rarely reflect more than a quarter.
    float lit = dot(s.albedo, vec3(0.2126, 0.7152, 0.0722));

    if (lit > 0.2) {

        s.albedo *= mix(1.0, (0.2 + 0.35 * (lit - 0.2)) / lit, 1.0 - clamp(weights[5], 0.0, 1.0));

    }

    s.metallic = 0.0;
    s.roughness = mix(vSurface.a, roughness, detail);
    s.occlusion = mix(1.0, occlusion, detail);
    s.emissive = vec3(0.0);
    s.reflectance = 0.04;
    s.geometricNormal = normalize(vNormal);

    // Grass, stones and soil hide the ground from a light skimming in below about ten degrees.
    s.relief = 0.18;

    // Airless dust scatters light back the way it came, which flattens the disc and brightens it at full phase.
    s.regolith = body.deepWater.w < -0.5 ? 1.0 : 0.0;

    if (detail > 0.0) {

        n = normalize(mat3(pc.model) * normalize(bodyNormal + normalOffset * detail));

    }

    float d = Detail(vDetail);

    s.albedo *= 1.0 + 0.6 * d;
    s.roughness = clamp(s.roughness + 0.1 * d, 0.3, 1.0);

    // Imagery a few hundred metres per texel leaves the ground between its texels and the detail textures flat; broad lighter and darker patches fill that gap.
    if (imagery > 0.0) {

        float patches = ValueNoise(vDetail * (1.0 / 256.0), DetailPeriod / 256.0) * 0.6 + ValueNoise(vDetail * (1.0 / 64.0) + 11.0, DetailPeriod / 64.0) * 0.4 - 0.5;
        float coarse = smoothstep(30.0, 250.0, tileTexel) * (1.0 - smoothstep(16.0, 64.0, metresPerPixel)) * (1.0 - fineImagery);

        s.albedo *= exp2(patches * 0.6 * coarse);

    }

    float time = frame.exposure.w;

    // Body-fixed kilometres bridge the gap between the vertex biomes and metre-scale detail.
    vec3 regional = bodyUp * (body.streets.x / 52000.0);
    vec3 distortion = texture(cloudNoise, regional * 0.09).gba - 0.5;
    float geology = ValueNoise(regional + distortion * 1.7, DetailPeriod) - 0.5;
    float localTone = ValueNoise(regional * 4.7 + distortion * 2.3, DetailPeriod) - 0.5;
    localTone *= 1.0 - smoothstep(1400.0, 6000.0, metresPerPixel);
    float cover = geology + 0.52 * localTone;

    // Real imagery already carries the regional variation this invents.
    cover *= 1.0 - imagery;
    s.albedo *= exp2(cover * vec3(0.85, 0.72, 0.6));
    s.albedo *= mix(vec3(1.0), exp2(cover * vec3(0.6, -0.12, -0.45)), vWeights0.x);

    // Forest cover takes the colour its crowns and shade average to: partly under the scatter trees, so the ground between them matches the forest beyond, then fully past their reach.
    if (canopyReach > 0.0 && forestShare > 0.0) {

        float canopy = forestShare * beyond;

        // Crown-sized lumps, lit on top and dark between, until they shrink below a pixel.
        float lumps = ValueNoise(vDetail * 0.125, DetailPeriod * 0.125) * 0.6 + ValueNoise(vDetail * 0.25 + 7.0, DetailPeriod * 0.25) * 0.4;
        float resolved = 1.0 - smoothstep(3.0, 12.0, metresPerPixel);
        float shading = mix(1.0, 0.45 + 1.1 * smoothstep(0.3, 0.75, lumps), resolved);

        // Streamed imagery already has the crowns' colour; it lacks only their relief.
        s.albedo = mix(s.albedo, body.canopy.rgb * shading, canopy * (1.0 - fineImagery));
        s.albedo *= mix(1.0, shading, canopy * fineImagery);
        s.roughness = mix(s.roughness, 0.9, canopy);

        // Crowns shade the gaps between them, which a flat surface cannot.
        s.occlusion *= mix(1.0, 0.5, canopy);

    }

    // Traffic, blast and runoff wear the ground round the paved slab to gravel and dirt, so the slab does not meet lawn along a ruled edge.
    if (body.pad.w > 0.0) {

        vec3 offset = (bodyUp - body.site.xyz) * body.streets.x;
        vec2 local = vec2(dot(offset, body.pad.xyz), dot(offset, cross(body.site.xyz, body.pad.xyz)));
        float outside = max(abs(local.x), abs(local.y)) - body.pad.w;

        if (outside < 40.0) {

            float ragged = ValueNoise(vDetail * 0.125, DetailPeriod * 0.125) * 0.65 + ValueNoise(vDetail * 0.5 + 3.0, DetailPeriod * 0.5) * 0.35;
            float worn = 1.0 - smoothstep(0.0, 6.0 + 22.0 * ragged, outside + 4.0 * ragged);
            vec3 gravel = vec3(0.2, 0.18, 0.145) * (0.7 + 0.6 * ragged);

            // Grime washed off the slab darkens its first metres.
            gravel *= mix(0.6, 1.0, smoothstep(0.0, 3.0, outside));

            s.albedo = mix(s.albedo, gravel, 0.9 * worn);
            s.roughness = mix(s.roughness, 0.95, worn);

        }

    }

    // Wet ground just above the waterline is darker and glossier, unless trees stand on it; with cover data, only within a texel of mapped water, since low ground inland is dry.
    if (ocean && shore >= 0.0 && shore < 0.8) {

        float wet = (1.0 - smoothstep(0.0, 0.8, shore)) * (1.0 - forestShare) * (tileLayer >= 0 ? smoothstep(0.0, 0.25, tileWater.water) : 1.0);

        s.albedo *= 1.0 - 0.45 * wet;
        s.roughness = mix(s.roughness, 0.4, wet);

    }


    // The shoreline follows the signed height, so coasts are smooth between vertices and texels; lakes are the same water, calmer.
    if (ocean && shore < 0.0) {

        float depth = -shore;
        float column = depth;
        mat3 toWorld = mat3(pc.model);
        vec3 up = normalize(vUp);

        // The bed shows through the shallows, absorbed red first, under light scattered back by the water column.
        vec3 transmittance = exp(-depth * WaterAbsorption);

        // Filtered over the cover texels, so banks and drop-offs fade over a texel or two instead of outlining; the shaped depth still clears the water at the waterline.
        if (tileWater.water > 0.0) {

            transmittance = max(transmittance, pow(vec3(tileWater.transmittance), WaterAbsorption / WaterAbsorption.b));
            column = tileWater.depth / tileWater.water;

        }

        vec3 scattering = mix(body.shallowWater.rgb, body.deepWater.rgb, smoothstep(0.0, 250.0, column));

        // Body-frame metres from the floating origin, small enough in floats for centimetre ripples.
        vec3 fromOrigin = transpose(toWorld) * vWorldPosition;
        vec2 plane = vec2(dot(fromOrigin, frame.waves[0].xyz), dot(fromOrigin, frame.waves[1].xyz));

        // At grazing angles the footprint's long axis would drop ripples that still read across the view.
        float waveFootprint = sqrt(length(detailDx) * length(detailDy));
        vec2 planeDx = vec2(dot(detailDx, frame.waves[0].xyz), dot(detailDx, frame.waves[1].xyz));
        vec2 planeDy = vec2(dot(detailDy, frame.waves[0].xyz), dot(detailDy, frame.waves[1].xyz));
        OceanSurface water = Ocean(plane, planeDx, planeDy, vDetail, transpose(toWorld) * up, time, waveFootprint, lake ? LakeFetch : 1.0);

        // Whitecaps need open water under them.
        float foam = water.foam * smoothstep(1.0, 12.0, column);

        // Only the open sea raises surf: lakes and sheltered lagoons lap their shores quietly. Only tiles fine enough that a few texels span the surf zone can place it.
        float seaShare = tileWater.water > 0.0 ? clamp(tileWater.sea / tileWater.water, 0.0, 1.0) : 0.0;

        if (seaShare > 0.0 && tileTexel < 90.0) {

            float offshore = ShoreDistance(tileCoord) * tileTexel;

            if (offshore < 160.0) {

                float exposure = smoothstep(-4.0, -9.0, OpenWaterNearby(tileCoord, body.imagery.z, clamp(1000.0 / tileTexel, 3.0, 60.0)));
                vec2 surf = SurfFoam(offshore, depth, exposure, vDetail, time, water.wind, waveFootprint) * seaShare;

                foam = max(foam, surf.x);

                // Breakers stir sand into the shallows.
                scattering = mix(scattering, vec3(0.05, 0.06, 0.045), 0.5 * surf.y);

            }

        }

        // Sunlight entering the back of a steep crest leaves its face as a green glow.
        float through = pow(max(dot(v, -frame.sunDirection.xyz), 0.0), 3.0) * max(dot(up, frame.sunDirection.xyz), 0.0);

        scattering *= 1.0 + (0.6 + 5.0 * through) * water.crest;

        // Light scattered up through the water shows most where the crests stand thin above the troughs, and most of all with the sun behind them.
        scattering *= mix(0.7, 1.4, 0.5 + 0.5 * water.swell) + 1.5 * through * max(water.swell, 0.0);

        s.albedo = mix(s.albedo * transmittance + scattering * (1.0 - transmittance), vec3(0.8), foam);
        s.metallic = 0.0;
        s.roughness = mix(water.roughness, 0.8, foam);
        s.occlusion = 1.0;
        s.reflectance = 0.02;
        s.relief = 0.0;
        n = normalize(toWorld * water.normal);

    }

    // Lights come on as the sun sinks through civil twilight at this spot.
    if (body.shallowWater.w > 0.0 && shore > 0.0) {

        vec3 up = normalize(vUp);
        float night = 1.0 - smoothstep(-0.1, 0.03, dot(up, frame.sunDirection.xyz));

        if (night > 0.0) {

            s.emissive += CityLights(bodyUp, vDetail, shore, metresPerPixel, radiansPerPixel, body.settlements, body.streets, body.shallowWater.w) * night;

        }

    }

    if (pc.detail.w > 0.0) {

        float level = pc.detail.w - 1.0;

        s.albedo = 0.5 + 0.5 * cos(6.2831 * (level / 7.0 + vec3(0.0, 0.33, 0.67)));

    }

    // Specular anti-aliasing: normals that vary within a pixel widen its highlight instead of sparkling.
    vec3 normalChange = fwidth(n);

    s.roughness = sqrt(clamp(s.roughness * s.roughness + min(dot(normalChange, normalChange) * 2.0, 0.4), 0.0, 1.0));

    s.occlusion *= ScreenOcclusion(gl_FragCoord.xy, s.albedo);
    s.albedo *= CascadeTint(vWorldPosition);

    outColor = SceneOutput(ShadeSurface(s, vWorldPosition, n, v, SunShadow(vWorldPosition, normalize(vNormal)) * parallaxShadow), vWorldPosition, gl_FragCoord.xy);
    outColor = AnimatedShading(outColor, ocean && shore < 0.0 ? 1.0 : 0.0);

}
