#version 450
#extension GL_KHR_shader_subgroup_quad : require
#extension GL_EXT_demote_to_helper_invocation : require
#define CLOUD_HIDDEN_QUAD
#define TERRAIN_DEFERRED

#include "common.glsl"
#include "terrain_push.glsl"
#include "terrain_surface.glsl"
#include "terrain_materials.glsl"
#include "ocean.glsl"
#include "swash.glsl"
#include "scars.glsl"

layout(location = 0) out vec4 outColor;

// Integer avalanche (lowbias32); sine hashes lose precision and show grid artefacts at large cell indices.
uint Scramble(uint x) {

    x ^= x >> 16u;
    x *= 0x7feb352du;
    x ^= x >> 15u;
    x *= 0x846ca68bu;

    return x ^ (x >> 16u);

}

float HashUnit(uint h) {

    return float(h >> 8u) / 16777215.0;

}

// Value noise with an integer period that divides DetailPeriod, so it tiles seamlessly. The lattice is hashed axis by axis, z then y then x, so the eight corners share fourteen cheap scrambles instead of eight full 3D hashes: this noise runs some twenty times a pixel.
float ValueNoise(vec3 p, float period) {

    vec3 i = floor(p);
    vec3 f = p - i;
    vec3 u = f * f * (3.0 - 2.0 * f);
    uvec3 a = uvec3(ivec3(mod(i, vec3(period))));
    uvec3 b = uvec3(ivec3(mod(i + 1.0, vec3(period))));

    uint z0 = Scramble(a.z + 0x9e3779b9u);
    uint z1 = Scramble(b.z + 0x9e3779b9u);
    uint y00 = Scramble(a.y + z0);
    uint y10 = Scramble(b.y + z0);
    uint y01 = Scramble(a.y + z1);
    uint y11 = Scramble(b.y + z1);

    float n000 = HashUnit(Scramble(a.x + y00));
    float n100 = HashUnit(Scramble(b.x + y00));
    float n010 = HashUnit(Scramble(a.x + y10));
    float n110 = HashUnit(Scramble(b.x + y10));
    float n001 = HashUnit(Scramble(a.x + y01));
    float n101 = HashUnit(Scramble(b.x + y01));
    float n011 = HashUnit(Scramble(a.x + y11));
    float n111 = HashUnit(Scramble(b.x + y11));

    return mix(mix(mix(n000, n100, u.x), mix(n010, n110, u.x), u.y), mix(mix(n001, n101, u.x), mix(n011, n111, u.x), u.y), u.z);

}

// Every octave turns the lattice another way: planes lined up across octaves print as a grid on the ground. The turns are whole numbers, three times life size, so the noise still closes across DetailPeriod.
float TurnedNoise(vec3 p, float wavelength, float offset, int turn) {

    float cells = max(round(DetailPeriod / (3.0 * wavelength)), 1.0);

    p.x = (turn & 1) != 0 ? -p.x : p.x;
    p.y = (turn & 2) != 0 ? -p.y : p.y;
    p = vec3(p.x + 2.0 * (p.y + p.z), 2.0 * (p.x - p.z) + p.y, 2.0 * (p.x - p.y) + p.z);

    return ValueNoise(p * (cells / DetailPeriod) + offset, cells);

}

// Value noise over the body-fixed detail position at a wavelength in metres, settling to its mean once a pixel spans a quarter to a half of it, where it would only shimmer.
float DetailNoise(float wavelength, float offset, float metresPerPixel) {

    float fade = smoothstep(0.25 * wavelength, 0.5 * wavelength, metresPerPixel);

    return fade >= 1.0 ? 0.5 : mix(TurnedNoise(vDetail, wavelength, offset, int(offset) >> 1), 0.5, fade);

}

#include "ground_weather.glsl"

// Ground variation below the mesh resolution, from 128 m down to 4 m where detail textures take over; octaves fade under a pixel. x: soft variation about zero; y: the same octaves creased into ridges, in metres, each as steep as the last, which is what broken rock looks like at any range.
vec2 Detail(vec3 p) {

    float footprint = length(abs(surfaceDx) + abs(surfaceDy)) * frame.outputSize.z;
    vec2 sum = vec2(0.0);
    float amplitude = 0.5;
    float scale = 1.0 / 128.0;

    for (int octave = 0; octave < 6; octave++) {

        float fade = 1.0 - smoothstep(0.25, 0.5, footprint * scale);

        // Octaves only get finer, so once one is below a pixel the rest are too.
        if (fade <= 0.0) {

            break;

        }

        float noise = TurnedNoise(p, 1.0 / scale, 0.0, octave) - 0.5;

        sum += vec2(noise * amplitude, (0.25 - abs(noise)) / scale) * fade;
        amplitude *= 0.75;
        scale *= 2.0;

    }

    return sum;

}

// Radiance per lux from the few ice crystals in a pixel that happen to mirror the sun: each grain of a lattice a pixel or two wide faces its own way.
float SnowGlints(vec3 position, vec3 bodyNormal, vec3 n, vec3 v, float metresPerPixel) {

    float shown = 1.0 - smoothstep(0.01, 0.05, metresPerPixel);

    if (shown <= 0.0) {

        return 0.0;

    }

    float size = max(exp2(ceil(log2(metresPerPixel * 1.5))), 0.002);
    vec2 cell = floor(PlaneCoords(position, MajorAxis(bodyNormal)) / size);
    uint h = Scramble(uint(int(cell.x)) + Scramble(uint(int(cell.y)) + 0x51ed27u));
    vec3 facet = normalize(n + (vec3(HashUnit(h), HashUnit(Scramble(h + 1u)), HashUnit(Scramble(h + 2u))) - 0.5) * 1.1);
    float mirrored = dot(facet, normalize(v + frame.sunDirection.xyz));

    return smoothstep(0.9975, 0.9995, mirrored) * 1.6 * shown;

}

// Relief between what the mesh carries and what Detail adds, in metres per unit of slope: x smooth variation, y ridged alpine creases for distant mountains and valleys.
vec2 Relief(vec3 p, float spacing, float metresPerPixel) {

    vec2 sum = vec2(0.0);
    float wavelength = 4096.0;

    for (int octave = 0; octave < 5; octave++) {

        float carried = (1.0 - smoothstep(3.0, 6.0, wavelength / spacing)) * (1.0 - smoothstep(0.25, 0.5, metresPerPixel / wavelength));

        if (carried > 0.0) {

            float n = TurnedNoise(p, wavelength, 7.0 * float(octave), octave) - 0.5;

            sum += vec2(n, 0.25 - abs(n)) * (wavelength * carried);

        }

        wavelength *= 0.5;

    }

    return sum;

}

const int Picks = 3;

// Metres across the slabs that aprons are cast in.
const float SlabSize = 6.1;

// Metres past which no blade's screen-space shadow reaches the ground.
const float TurfShadeReach = 80.0;

// Metres over which the undergrowth scattered under trees gives out.
const vec2 UndergrowthReach = vec2(50.0, 240.0);

// Metres above the sea past which no wash is looked for.
const float WashCeiling = 6.0;

// Metres between a chunk's vertices past which it, or the parent it slides onto, ducks under the sea along the shore: half TerrainChunkBuilder.CoarseShore.
const float CoarseShore = 14.0;

// The sea floor: the beach's own sand soaked dark under the water, silt past the depth the waves stir, seagrass on the flats between, and dark mud in lagoons.
const int BeachChannel = 3;
const float PlainRoughness = 0.92;
const float SoakedSand = 0.6;
const vec3 SeaSilt = vec3(0.16, 0.15, 0.12);
const vec3 SeaGrass = vec3(0.035, 0.06, 0.03);
const vec3 LagoonMud = vec3(0.075, 0.08, 0.055);

// The floor's albedo depth metres down, and its shading normal in render space.
vec3 SeaFloor(TerrainBody body, float depth, vec3 dx, vec3 dy, float metresPerPixel, out vec3 floorNormal) {

    vec3 bodyNormal = normalize(vBodyNormal);
    vec3 grain = vec3(1.0);
    vec3 relief = vec3(0.0);

    if (body.layers0[BeachChannel] >= 0) {

        float fade;
        DetailSample sand = SampleMaterial(body, BeachChannel, vNear, dx, dy, bodyNormal, metresPerPixel, PlainRoughness, fade);

        grain = mix(vec3(1.0), sand.albedo, fade);
        relief = sand.normal * fade;

    }

    floorNormal = normalize(mat3(pc.model) * normalize(vMapNormal + relief));

    vec3 bed = body.palette[BeachChannel].rgb * grain * SoakedSand;

    // Meadows wander over kilometres, and the finer octave breaks their edges.
    float meadow = smoothstep(0.58, 0.75, DetailNoise(1024.0, 13.0, metresPerPixel) * 0.7 + DetailNoise(256.0, 29.0, metresPerPixel) * 0.3) * smoothstep(1.5, 3.0, depth) * (1.0 - smoothstep(12.0, 20.0, depth));

    bed = mix(bed, SeaSilt, smoothstep(4.0, 30.0, depth));
    bed = mix(bed, LagoonMud * grain, vMud);

    return mix(bed, SeaGrass, meadow * 0.6);

}

// The sea on the beach: a thin sheet running up the sand and draining, the foam it carries and strands, and the sand it leaves wet.
void ApplySwash(inout Surface s, inout vec3 n, float height, float tilt, float forest, float metresPerPixel) {

    vec2 plane = WavePlane(vWorldPosition);
    vec4 bed = ShoreBed(plane);

    if (abs(bed.z) > 200.0) {

        return;

    }

    vec3 up = normalize(vUp);
    ShoreLie lie = ShoreLieAt(plane);
    float slope = clamp(lie.slope, 0.02, 0.14);
    float swell = ShoreSwell(OceanWind(OceanBodyDirection(up))) * smoothstep(0.02, 0.5, bed.w) * lie.gains.x;
    float runUp = max(ShoreRunUp(swell, slope), 0.05);
    float open = (1.0 - smoothstep(0.2, 0.4, tilt)) * (1.0 - forest) * smoothstep(0.0, 0.2, swell);

    // Flat ground would wash over all at once, and far inland, so distance from the sea counts as height too.
    height = max(height, max(-bed.z, 0.0) * max(slope, 0.035));

    if (height > 1.5 * runUp || open <= 0.0) {

        return;

    }

    vec2 absolute = AnchoredPlane(plane);
    vec2 inland = lie.run / max(length(lie.run), 1e-4);
    float time = frame.exposure.w;
    float froth;
    float lace;
    float chunks;

    SampleFoamTexture(AnchoredPlane(vec2(0.0)), plane, inland, time, metresPerPixel, froth, lace, chunks);

    Swash wash = SwashAt(absolute, lie.lead.x, height, slope * metresPerPixel, metresPerPixel, runUp, time, froth, lace);
    float sheet = smoothstep(0.0, 0.012 + slope * metresPerPixel, wash.over) * open;
    float damp = max(wash.wet, 0.6 * (1.0 - smoothstep(0.7 * runUp, 1.3 * runUp, height))) * open;
    float foam = wash.foam * open;

    // Water fills the pores of the sand, which then swallows more of the light; the sheet over it is a mirror.
    s.albedo *= 1.0 - 0.45 * damp;
    s.albedo = mix(s.albedo, s.albedo * vec3(0.72, 0.8, 0.82), sheet);
    s.roughness = mix(mix(s.roughness, 0.4, damp), 0.07 + 0.1 * abs(wash.flow), sheet);
    s.reflectance = mix(s.reflectance, 0.02, max(sheet, 0.5 * damp));
    n = normalize(mix(n, up, max(0.85 * sheet, 0.3 * damp)));

    s.albedo = mix(s.albedo, vec3(0.82, 0.85, 0.86) * mix(0.8, 1.05, chunks), foam);
    s.roughness = mix(s.roughness, 0.7, foam);

}

// Roads and aprons over whatever ground there is: their edges are measured, so they stay sharp however near. Returns how much of the pixel they cover, and leaves their relief in normalOffset.
float LayPaving(TerrainBody body, inout Surface s, inout vec3 normalOffset, vec3 bodyUp, vec3 detailDx, vec3 detailDy, vec3 bodyNormal, float metresPerPixel) {

    float ragged = (DetailNoise(2.5, 61.0, metresPerPixel) - 0.5) * 0.7 + (DetailNoise(0.6, 67.0, metresPerPixel) - 0.5) * 0.25;
    float soft = max(metresPerPixel, 0.05);
    vec2 share = clamp((vPaving + ragged * vec2(1.0, 0.4)) / soft + 0.5, 0.0, 1.0);

    // Roads run over aprons.
    share.y *= 1.0 - share.x;

    float laid = share.x + share.y;
    float stain = DetailNoise(38.0, 71.0, metresPerPixel) - 0.5;
    float blotch = DetailNoise(9.0, 73.0, metresPerPixel) - 0.5;

    // Sand and soil wash over the last of it, and wear the verge.
    float within = max(vPaving.x, vPaving.y);
    float verge = smoothstep(-3.0 + 3.0 * blotch, -0.2, within) * (1.0 - laid);
    float swept = laid * smoothstep(1.3 + 2.0 * blotch, 0.0, within) * 0.5;
    vec3 soil = body.palette[1].rgb * vec3(0.68, 0.74, 0.95);

    s.albedo = mix(s.albedo, soil, 0.55 * verge);

    if (laid <= 0.0) {

        return 0.0;

    }

    int kind = share.x > share.y ? 0 : 1;
    vec4 made = body.pavingColor[kind];
    vec3 albedo = made.rgb;
    float roughness = 0.88;
    float occlusion = 1.0;
    float near = TileFade(metresPerPixel, made.w);

    normalOffset = vec3(0.0);

    if (near > 0.0) {

        DetailSample d = SampleDetail(body.pavingLayers[kind], vNear, detailDx, detailDy, bodyNormal, made.w, 1.0, 7.0, 0.3, true, body.pavingInverseMean[kind]);

        albedo *= mix(vec3(1.0), d.albedo, near);
        normalOffset = d.normal * near;
        roughness = mix(roughness, max(d.roughness, 0.6), near);
        occlusion = mix(1.0, d.occlusion, near);

    }

    if (kind == 1) {

        // Cast in slabs, square to the compass, each a little paler or darker than the next.
        vec3 east = normalize(cross(vec3(0.0, 1.0, 0.0), bodyUp));
        vec2 place = vec2(dot(vNear, east), dot(vNear, cross(bodyUp, east))) / SlabSize;
        vec2 slab = floor(place);
        vec2 gap = (0.5 - abs(place - slab - 0.5)) * SlabSize;
        float shown = 1.0 - smoothstep(0.3, 1.2, metresPerPixel);
        float joint = 1.0 - smoothstep(0.012, 0.012 + soft, min(gap.x, gap.y));
        float tone = HashUnit(Scramble(uint(int(slab.x)) * 73856093u ^ uint(int(slab.y)) * 19349663u)) - 0.5;

        albedo *= 1.0 + shown * (0.13 * tone - 0.6 * joint * min(0.03 / soft, 1.0));

    }

    // Rain leaves tide marks and tyres and spills darken it, over metres and over tens of them.
    albedo *= exp2(0.6 * stain + 0.6 * blotch);
    albedo = mix(albedo, soil, swept);

    s.albedo = mix(s.albedo, albedo, laid);
    s.roughness = mix(s.roughness, roughness, laid);
    s.occlusion = mix(s.occlusion, occlusion, laid);
    s.relief *= 1.0 - laid;

    return laid;

}

// Open grass from above, each size until it is under a pixel: x how thick it stands and y how dry, both about zero. Tone alone: blades scatter light every way, and clumps with slopes of their own look like boulders under a low sun.
vec2 Sward(float metresPerPixel) {

    float fine = DetailNoise(0.45, 13.0, metresPerPixel) * 0.45 + DetailNoise(1.1, 31.0, metresPerPixel) * 0.55;
    float broad = DetailNoise(2.7, 33.0, metresPerPixel) * 0.55 + DetailNoise(6.5, 35.0, metresPerPixel) * 0.45;
    float dry = DetailNoise(1.6, 21.0, metresPerPixel) * 0.4 + DetailNoise(4.1, 23.0, metresPerPixel) * 0.35 + DetailNoise(17.0, 25.0, metresPerPixel) * 0.25;

    return vec2(1.1 * (fine - 0.5) + 0.9 * (broad - 0.5), dry - 0.5);

}

void main() {

    if (!FetchTerrain()) {

        discard;

    }

    TerrainBody body = terrain.bodies[TerrainSlot()];

    // Drawn by terrain_regolith.frag.
    if (body.deepWater.w < -1.5) {

        discard;

    }

    bool ocean = body.deepWater.w > 0.5;

    FetchGround(ocean);

    // The textures say where the water ends, to a fraction of their texels.
    bool wet = ocean && vAcross < 0.0;
    float shore = max(vShore.x, 0.0);

    // Coarse chunks duck under the sea along its shore, and their chords sag below it, so alpha tells ocean.frag whether the ground is dry or its true depth.
    float terrainSpacing = pc.morph.w * (1.0 + vMorph);
    float terrainSag = terrainSpacing * terrainSpacing / (4.0 * max(pc.morph.z, 1.0));
    bool sagged = ocean && pc.morph.w > CoarseShore;

    // Beside the shore the bed falls as EarthGround.SeaBed lays it; past the textures' reach the mesh is the floor.
    float away = max(-vAcross, 0.0);
    float floorDepth = sagged ? max(mix(0.15 + 0.028 * away, -vAltitude, smoothstep(0.5, 0.95, away / (MapShoreReach * pc.morph.w * 0.25))), 1e-4) : max(-vAltitude, 0.0);

    // Coarse orbital triangles sag kilometres below the sphere, which piles clamped sea-level haze into every quad centre.
    vec3 bodyCenter = (pc.model * vec4(-pc.center.xyz, 1.0)).xyz;
    vec3 spherePos = bodyCenter + normalize(vUp) * (pc.morph.z + vAltitude);
    vec3 shadePos = mix(vWorldPosition, spherePos, smoothstep(0.5, 5.0, terrainSag));

    // A lake's mesh is its level surface, over its own bed; under the sea the mesh is the floor.
    bool lake = wet && vWaterLevel > 0.15;

    // Ground behind cloud the composite will all but blot out is finished as haze alone, before any of its noise or texturing. The whole 2x2 quad decides together, so the derivatives below stay whole wherever it runs on.
    if (CloudHiddenQuad(TerrainSlot(), vWorldPosition)) {

        outColor = SceneOutput(vec3(0.0), shadePos, shadedAt);

        if (sagged) {

            outColor.a = wet && !lake ? -min(floorDepth, 60000.0) : DryGround;

        }

        return;

    }

    vec3 n = normalize(mat3(pc.model) * vMapNormal);
    vec3 v = normalize(frame.cameraPosition.xyz - vWorldPosition);

    // Derivatives are taken here, in uniform control flow, for the texture fetches inside branches below.
    vec3 detailDx = surfaceDx;
    vec3 detailDy = surfaceDy;
    float metresPerPixel = length(abs(detailDx) + abs(detailDy)) * frame.outputSize.z;

    // What a tile is sampled at: ground seen along itself is foreshortened one way only, which the filter allows for.
    vec2 spans = vec2(length(detailDx), length(detailDy));
    float texelPixel = frame.outputSize.z * sqrt(max(min(spans.x, spans.y), 0.08 * max(spans.x, spans.y)) * max(spans.x, spans.y));
    vec3 bodyUp = normalize(transpose(mat3(pc.model)) * normalize(vUp));

    // Relief the textures are too coarse to carry, as a height whose screen slope tilts the shading normal.
    vec2 variation = Detail(vDetail);
    float d = variation.x;
    vec2 reliefSlope = vec2(dFdx(d), dFdy(d)) * joined / coarse;
    vec2 ruggedSlope = vec2(dFdx(variation.y), dFdy(variation.y)) * joined / coarse;
    vec2 broad = Relief(vDetail, GroundTexel(), metresPerPixel);
    vec2 broadSlope = vec2(dFdx(broad.x), dFdy(broad.x)) * joined / coarse;
    vec2 broadCreaseSlope = vec2(dFdx(broad.y), dFdy(broad.y)) * joined / coarse;
    vec3 worldDx = mat3(pc.model) * surfaceDx;
    vec3 worldDy = mat3(pc.model) * surfaceDy;

    // A lake's ripples, filtered over the pixel: the derivatives are taken here, where every pixel still runs.
    vec2 lakePlane = WavePlane(vWorldPosition);
    vec2 lakeDx = WavePlane(worldDx);
    vec2 lakeDy = WavePlane(worldDy);

    // Under the sea the ground is its floor, lit as if no water stood over it and finished like any ground, haze and all: the sea drawn over it takes the haze back out to dim the floor through the water, and floor it never covers shows as hazed ground rather than a dark hole.
    if (wet && !lake) {

        // No light comes back up through this much water, so the bed is not worth lighting.
        if (floorDepth > SeaFloorSeen) {

            outColor = SceneOutput(vec3(0.0), shadePos, shadedAt);

            if (sagged) {

                outColor.a = -min(floorDepth, 60000.0);

            }

            return;

        }

        vec3 floorNormal;
        vec3 bed = SeaFloor(body, floorDepth, detailDx, detailDy, metresPerPixel, floorNormal);
        float shadow = SunShadow(shadePos, normalize(vNormal));

        outColor = SceneOutput(BedLight(bed, shadePos, floorNormal, shadow, vOpenSky * ScreenOcclusion(shadedAt, bed)), shadePos, shadedAt);

        if (sagged) {

            outColor.a = -floorDepth;

        }

        return;

    }

    // A lake is shaded here as water over its muddy bed, its depth the metres its bed lies below the surface.
    if (lake) {

        vec3 lakeUp = normalize(vUp);
        float lakeDepth = max(min(away * 0.09 + 0.05, 2.5 + sqrt(away) * 0.5), -vShore.x);
        vec3 radiance = ShadeLake(lakePlane, lakeDx, lakeDy, lakeDepth, mix(body.palette[1].rgb, vec3(0.07, 0.055, 0.035), 0.8), shadePos, lakeUp, v);

        outColor = SceneOutput(radiance, shadePos, shadedAt);

        if (sagged) {

            outColor.a = DryGround;

        }

        return;

    }

    float weights[8] = float[](vWeights0.x, vWeights0.y, vWeights0.z, vWeights0.w, vWeights1.x, vWeights1.y, vWeights1.z, vWeights1.w);
    int layers[8] = int[](body.layers0.x, body.layers0.y, body.layers0.z, body.layers0.w, body.layers1.x, body.layers1.y, body.layers1.z, body.layers1.w);

    // Ground patchiness about zero, from kilometres down to a few metres: the drier the ground runs, the higher. Only the fine part moves borders, so whole fields never change material.
    float fine = (DetailNoise(110.0, 19.0, metresPerPixel) - 0.5) * 0.25 + (DetailNoise(27.0, 23.0, metresPerPixel) - 0.5) * 0.2 + (DetailNoise(6.5, 29.0, metresPerPixel) - 0.5) * 0.15;
    float sweep = (DetailNoise(1600.0, 3.0, metresPerPixel) - 0.5) * 0.5;
    float patchy = fine + sweep + (DetailNoise(420.0, 11.0, metresPerPixel) - 0.5) * 0.35;
    bool weathered = body.deepWater.w > -0.5;

    // Sand and gravel plains lie even: from the air nothing between a stone and a kilometre stands out on them.
    float calm = weathered ? smoothstep(0.5, 0.8, vWeights0.y + vWeights0.w) * (1.0 - smoothstep(0.03, 0.1, 1.0 - dot(vMapNormal, bodyUp))) * mix(0.35, 1.0, smoothstep(0.3, 2.0, metresPerPixel)) : 0.0;

    vec3 geometric = normalize(vNormal);
    vec3 bodyNormal = normalize(vBodyNormal);
    float tilt = 1.0 - dot(vMapNormal, bodyUp);
    float steep = smoothstep(0.12, 0.38, tilt);

    float woods = dot(vShare, vec3(lessThanEqual(vCovers - 9u, uvec3(2u))));

    // Roots and leaves hold a bank underfoot that from afar stands for a cliff.
    float held = 0.11 * woods * (1.0 - smoothstep(0.3, 2.0, metresPerPixel));

    // Trees cannot hold onto steep rocky cliffs; shedding canopy by slope lets exposed mountain rock and strata break through naturally.
    float slopeShed = 1.0 - smoothstep(0.075, 0.20, tilt + 0.04 * patchy - held);
    float forestShare = clamp(vCanopy, 0.0, 1.0) * slopeShed;

    // The nearest corner's cover, by a wandering measure: triangle edges would show as a saw's.
    vec3 claim = vShare + 2.5 * vec3(fine, d, -fine - d);
    int claimant = claim.x > claim.y && claim.x > claim.z ? 0 : claim.y > claim.z ? 1 : 2;
    int groundSlot = GroundSlot(body, vCovers[claimant]);

    if (groundSlot >= 0 && forestShare > 0.0) {

        float patches = DetailNoise(24.0, 41.0, metresPerPixel) * 0.65 + DetailNoise(6.0, 5.0, metresPerPixel) * 0.35;

        // Woods hand over to grass where each has half the ground: by then the litter has thinned out in tongues, or the change of cover would show as a line.
        float share = forestShare + 0.8 * forestShare * (1.0 - forestShare) * (1.5 * d + fine + patches - 0.5);
        float ragged = smoothstep(0.45, 0.8, share);

        // Grass and undergrowth come up through the litter in patches; snow lies on it.
        float laid = ragged * mix(0.25, 1.0, smoothstep(0.4, 0.56, patches + 0.25 * d + 0.35 * (forestShare - 0.75))) * (1.0 - smoothstep(0.15, 0.6, weights[5]));

        for (int c = 0; c < 8; c++) {

            weights[c] *= 1.0 - laid;

        }

        weights[groundSlot] += laid;

    }

    float mottled = 0.0;

    for (int c = 0; c < 8; c++) {

        mottled += weights[c];

    }

    for (int c = 0; c < 8; c++) {

        weights[c] /= max(mottled, 1e-4);

    }

    // Only grass has it, and close by its own blades say more.
    vec2 sward = weathered && weights[0] > 0.02 && metresPerPixel < 8.0 ? Sward(metresPerPixel) * mix(0.35, 1.0, smoothstep(0.004, 0.04, metresPerPixel)) : vec2(0.0);

    float scree = 0.0;

    if (weathered) {

        // Bare soil shows through thin grass where the ground runs driest.
        if (layers[1] >= 0) {

            float bare = smoothstep(0.12, 0.2, fine + 0.6 * d - 0.35 * sward.x) * 0.5 * weights[0];

            weights[0] -= bare;
            weights[1] += bare;

        }

        // Rock shed from the crags lies as scree on the slopes below them, never punching through deep snowfields.
        if (layers[2] >= 0) {

            float buried = 0.5 * smoothstep(0.6, 1.0, vRockfall) * (1.0 - forestShare);
            float alpine = clamp((weights[2] + weights[4]) * 1.35 + buried, 0.0, 1.0) * (1.0 - smoothstep(0.25, 0.75, weights[5]));

            // Nothing is added where GroundHorizon.Unknown leaves the rockfall open.
            scree = alpine * smoothstep(0.06, 0.15, tilt) * (1.0 - smoothstep(0.24, 0.36, tilt)) * smoothstep(0.0, 0.22, fine + d + 0.4 * vRockfall - 0.15);

            for (int c = 0; c < 8; c++) {

                weights[c] *= 1.0 - scree;

            }

            weights[2] += scree;

        }

        // The cold decides where snow may lie, but it slides off slopes past about forty degrees, drifts into hollows and melts first from slopes facing the sun.
        if (layers[4] >= 0 && layers[5] >= 0 && weights[5] > 0.0) {

            vec3 pole = vec3(0.0, 1.0, 0.0) - bodyUp * bodyUp.y;
            float sunward = -sign(bodyUp.y) * dot(vMapNormal, pole) * inversesqrt(max(dot(pole, pole), 1e-6));
            float lying = 1.25 * weights[5] - 0.6 * sunward - 0.45 * d - 0.45 * fine + 0.4 * patchy;
            // Near by its melting edge is a line; from afar the patches run together.
            float margin = mix(0.06, 0.28, smoothstep(0.05, 1.5, metresPerPixel));
            float snow = smoothstep(0.5 - margin, 0.5 + margin, lying) * (1.0 - smoothstep(0.15, 0.38, tilt - 0.08 * fine - 0.05 * d));
            float rest = 1.0 - weights[5];

            // Ground that was all snow has rock under it, or in woods their floor.
            float underneath = smoothstep(0.02, 0.15, rest);
            float keep = underneath * (1.0 - snow) / max(rest, 1e-3);

            for (int c = 0; c < 8; c++) {

                weights[c] *= keep;

            }

            float revealed = (1.0 - snow) * (1.0 - underneath);
            float litter = groundSlot >= 0 ? woods * slopeShed : 0.0;

            weights[4] += revealed * (1.0 - litter);
            weights[max(groundSlot, 0)] += revealed * litter;
            weights[5] = snow;

        }

        // Borders between materials wander with the noise instead of following the smooth ramp between vertices; each channel leans on its own mix of the two fields.
        float wandered = 0.0;

        for (int c = 0; c < 8; c++) {

            float angle = 2.4 * float(c);
            float wander = c == 5 ? 1.4 : 3.5 * (1.0 - 0.9 * calm);

            weights[c] *= exp2(wander * (cos(angle) * fine + sin(angle) * d));
            wandered += weights[c];

        }

        for (int c = 0; c < 8; c++) {

            weights[c] /= max(wandered, 1e-4);

        }

    }

    // Rock and broken ground stand metres proud; turf, sand and snow lie nearly smooth.
    float rocky = clamp(max(weights[4] * 1.5 + weights[2] * 0.65 + weights[1] * 0.3 + weights[6] * 0.4 + weights[7] * 0.6, steep), 0.0, 1.0);
    float reliefMetres = mix(0.35, 2.8, rocky) * (1.0 - 0.8 * forestShare) * (1.0 - 0.5 * weights[5]) * (1.0 - 0.7 * calm);
    vec3 r1 = cross(worldDy, geometric);
    vec3 r2 = cross(geometric, worldDx);
    float area = dot(worldDx, r1);
    float broadMetres = (0.03 + 0.16 * rocky) * (1.0 - 0.5 * forestShare);
    // Any sloping open ground is broken, not only what the palette calls rock: level fields stay smooth.
    float broken = max(rocky, smoothstep(0.03, 0.18, tilt)) * (1.0 - 0.75 * forestShare);
    float broadBroken = max(rocky, smoothstep(0.02, 0.14, tilt)) * (1.0 - 0.65 * forestShare) * (1.0 - 0.45 * weights[5]);
    vec2 creases = ruggedSlope * (0.24 * broken) * (1.0 - 0.7 * calm) + broadCreaseSlope * (0.24 * broadBroken);
    vec2 slopes = reliefSlope * reliefMetres + creases + broadSlope * broadMetres;
    float tangentScale = sign(area) / max(abs(area), 1e-9);
    vec3 reliefGradient = (r1 * slopes.x + r2 * slopes.y) * tangentScale;

    // Soft-clamp screen-derivative normal perturbation so steep grazing cliff faces never amplify 2x2 quad blocks.
    reliefGradient /= 1.0 + length(reliefGradient) * 1.25;

    // Where the ground stands steep the soil and snow slide off and leave crag, extending rocky hillsides to mid-range slopes without spotting snowfields.
    float crag = layers[4] >= 0 && weathered ? smoothstep(0.095, 0.30, tilt + 0.055 * fine + 0.03 * patchy - held) * (1.0 - 0.55 * forestShare) * (1.0 - 0.65 * weights[5]) : 0.0;
    // What the ground looks like too far off for its materials.
    vec3 macro = vec3(0.0);

    for (int c = 0; c < 8; c++) {

        weights[c] = weights[c] * (1.0 - crag) + (c == 4 ? crag : 0.0);

    }

    // Where a channel's variant takes its place. Flat dry ground cracks as clay where water has stood on it, rock in dry country is sandstone, wind packs old snow into crust, and most meadow is ranker than turf.
    float arid = weathered ? 1.0 - smoothstep(0.24, 0.42, textureLod(surfaceClimate, bodyUp, 0.0).a) : 0.0;
    float level = 1.0 - smoothstep(0.004, 0.035, tilt);
    float playa = DetailNoise(150.0, 53.0, metresPerPixel) * 0.5 + DetailNoise(33.0, 59.0, metresPerPixel) * 0.32 + DetailNoise(7.0, 63.0, metresPerPixel) * 0.18;
    float crust = DetailNoise(41.0, 79.0, metresPerPixel) * 0.6 + DetailNoise(9.0, 83.0, metresPerPixel) * 0.4;
    float mossy = DetailNoise(19.0, 89.0, metresPerPixel) * 0.6 + DetailNoise(4.0, 113.0, metresPerPixel) * 0.4;
    float shares[Channels] = float[](smoothstep(0.3, 0.46, crust), level * smoothstep(0.32, 0.46, playa) * mix(0.25, 1.0, arid), arid * 0.8, 0.0, arid, smoothstep(0.42, 0.62, crust), smoothstep(0.42, 0.6, mossy), smoothstep(0.5, 0.66, mossy));
    float parts[2 * Channels];

    // Iron in soil that never leaches out rusts, and rotted leaves blacken it in woods.
    vec3 sunburnt = mix(mix(vec3(1.0), vec3(0.36, 0.31, 0.27), woods), vec3(1.06, 0.8, 0.64), arid);

    for (int c = 0; c < Channels; c++) {

        float share = weathered && FineLayer(body, c + Channels) >= 0 ? shares[c] : 0.0;

        parts[c] = weights[c] * (1.0 - share);
        parts[c + Channels] = weights[c] * share;
        macro += FinePalette(body, c).rgb * parts[c] * (c == 1 ? sunburnt : vec3(1.0)) + body.variants[c].rgb * parts[c + Channels];

    }

    float baseRoughness = PlainRoughness - 0.4 * weights[5];

    // The heaviest channels that have a detail material; the rest keep the palette colour.
    int pick[Picks] = int[](-1, -1, -1);
    float pickWeight[Picks] = float[](0.0, 0.0, 0.0);

    for (int c = 0; c < 2 * Channels; c++) {

        // Against other channels the two halves of one stand together, or where they meet a third would win along the line.
        float w = min(2.0 * parts[c], weights[c & (Channels - 1)]);

        if (FineLayer(body, c) < 0 || w < 0.04 || w <= pickWeight[Picks - 1]) {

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

    vec3 albedo = vec3(0.0);
    vec3 normalOffset = vec3(0.0);
    float roughness = 0.0;
    float occlusion = 0.0;
    float covered = 0.0;
    float fade = 0.0;
    float parallaxShadow = 1.0;

    // How proud of its mean the ground stands here, 0..1 of its relief.
    float stand = 0.0;

    // Any pick whose broadest level still shows keeps detail on; gating on the heaviest alone cut the others off in a ring around the camera.
    float visible = 0.0;

    for (int i = 0; i < Picks; i++) {

        visible = pick[i] >= 0 ? max(visible, MaterialReach(body, pick[i], texelPixel)) : visible;

    }

    if (visible > 0.0) {

        vec3 position = vNear;
        vec3 toCamera = transpose(mat3(pc.model)) * v;
        int first = pick[0];
        float firstScale = FineScale(body, first);
        int firstLayer = FineLayer(body, first);
        float viewCosine = max(dot(toCamera, bodyNormal), 0.05);

        // Parallax occlusion on the heaviest material, where its relief would shift by more than about a pixel.
        float reliefDepth = FinePalette(body, first).w;
        float parallaxPixels = reliefDepth * sqrt(1.0 - viewCosine * viewCosine) / viewCosine / metresPerPixel;
        float strength = TileFade(metresPerPixel, firstScale) * smoothstep(0.5, 2.0, parallaxPixels);

        if (strength > 0.0) {

            int axis = MajorAxis(bodyNormal);
            vec2 gx = PlaneCoords(detailDx, axis);
            vec2 gy = PlaneCoords(detailDy, axis);
            vec2 start = PlaneCoords(vNear, axis);
            vec2 perDepth = -PlaneCoords(toCamera, axis) / viewCosine;
            float mean = FineInverseMean(body, first).w;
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

        fade = visible;

        DetailSample samples[Picks];
        float heightWeight[Picks];
        float top = 0.0;

        for (int i = 0; i < Picks; i++) {

            heightWeight[i] = 0.0;

            if (pick[i] < 0) {

                continue;

            }

            covered += parts[pick[i]];

            float scale = FineScale(body, pick[i]);

            // Heights sharpen transitions at the fine level only, so the broad copies never print.
            float contrast = 0.45 * TileFade(texelPixel, scale);

            // At its proudest, a lighter material has to come within the blend's band of what already stands, or it is not worth sampling.
            if (pickWeight[i] + contrast < top - 0.35) {

                pick[i] = -1;

                continue;

            }

            float materialFade;

            samples[i] = SampleMaterial(body, pick[i], position, detailDx, detailDy, bodyNormal, texelPixel, baseRoughness, materialFade);

            float breakup = (DetailNoise(32.0, float(pick[i]) * 17.0, metresPerPixel) - 0.5) * 0.5 + (DetailNoise(7.0, float(pick[i]) * 17.0 + 5.0, metresPerPixel) - 0.5) * 0.3;

            heightWeight[i] = pickWeight[i] + samples[i].height * contrast + breakup * contrast;
            top = max(top, heightWeight[i]);

        }

        float total = 0.0;

        // Height blending: the material standing proud of the others wins near a transition, over a band wide enough that the two still mingle.
        for (int i = 0; i < Picks; i++) {

            heightWeight[i] = pick[i] < 0 ? 0.0 : max(heightWeight[i] - top + 0.35, 0.0);
            total += heightWeight[i];

        }

        for (int i = 0; i < Picks; i++) {

            if (heightWeight[i] <= 0.0) {

                continue;

            }

            float w = heightWeight[i] / total;

            // The texture's variation about its mean, over the palette colour: detail averages back to the plain colours at a distance.
            // Little light finds its way back out of a crack in the clay.
            float open = pick[i] == 1 + Channels ? mix(0.4, 1.0, smoothstep(-0.32, -0.08, samples[i].height)) : 1.0;

            // Litter and sward are deeper than their pictures: what lies between the leaves is in the dark.
            if (pick[i] == Channels || (pick[i] & (Channels - 1)) >= 6) {

                samples[i].albedo *= pow(max(samples[i].albedo, vec3(0.05)), vec3(0.15)) * mix(0.2, 1.1, samples[i].occlusion) * mix(0.55, 1.15, smoothstep(-0.3, 0.2, samples[i].height));

            }

            albedo += w * open * FinePalette(body, pick[i]).rgb * samples[i].albedo * (pick[i] == 1 ? sunburnt : vec3(1.0));
            stand += w * samples[i].height;
            normalOffset += w * samples[i].normal;
            roughness += w * samples[i].roughness;
            occlusion += w * samples[i].occlusion;

        }

    }

    float detail = fade * clamp(covered, 0.0, 1.0);

    // Sand blown over dry ground lies in tongues, and fills the cracks before it covers the plates between them.
    if (weathered && body.pavingLayers.z >= 0 && arid > 0.0) {

        float blown = DetailNoise(70.0, 97.0, metresPerPixel) * 0.45 + DetailNoise(17.0, 101.0, metresPerPixel) * 0.35 + DetailNoise(4.5, 103.0, metresPerPixel) * 0.2;
        float deep = smoothstep(0.44, 0.66, blown + 0.25 * d) * arid * (1.0 - smoothstep(0.03, 0.12, tilt)) * clamp(weights[1] + 0.6 * weights[2], 0.0, 1.0) * (1.0 - forestShare);
        float drift = smoothstep(0.0, 0.3, 1.25 * deep - (0.5 + stand * detail) * 0.8);

        if (drift > 0.0) {

            vec2 plane = PlaneCoords(vNear, MajorAxis(bodyNormal));
            vec2 planeDx = PlaneCoords(detailDx, MajorAxis(bodyNormal));
            vec2 planeDy = PlaneCoords(detailDy, MajorAxis(bodyNormal));
            float scale = body.driftColor.w;
            vec3 at = vec3(plane * scale, float(body.pavingLayers.z));
            vec4 packed = textureGrad(surfaceMaps, at, planeDx * scale, planeDy * scale);
            float near = TileFade(texelPixel, scale);
            vec3 grains = mix(vec3(1.0), textureGrad(albedoMaps, at, planeDx * scale, planeDy * scale).rgb * body.driftInverseMean.rgb, near);

            // Wind ripples run across it, wavering, a hand's breadth apart.
            float waver = DetailNoise(2.6, 107.0, metresPerPixel) * 9.0 + DetailNoise(0.9, 109.0, metresPerPixel) * 2.0;
            float phase = dot(plane, vec2(0.83, 0.56)) * 42.0 + waver;
            float shown = 1.0 - smoothstep(0.02, 0.06, metresPerPixel);
            vec3 ripple = FromPlane(vec2(0.83, 0.56) * cos(phase) * 0.16 * shown, MajorAxis(bodyNormal));

            albedo = mix(mix(macro, albedo, detail), body.driftColor.rgb * grains, drift);
            macro = albedo;
            normalOffset = mix(normalOffset * detail, FromPlane(packed.ag * 2.0 - 1.0, MajorAxis(bodyNormal)) * near * 0.7 + ripple, drift);
            roughness = mix(mix(baseRoughness, roughness, detail), 0.93, drift);
            occlusion = mix(mix(1.0, occlusion, detail), 1.0, drift);
            parallaxShadow = mix(parallaxShadow, 1.0, drift);
            detail = 1.0;

        }

    }

    Surface s;

    s.albedo = mix(macro, albedo, detail);
    s.metallic = 0.0;
    s.roughness = mix(baseRoughness, roughness, detail);
    s.occlusion = mix(1.0, occlusion, detail);
    s.emissive = vec3(0.0);
    s.reflectance = 0.04;
    s.geometricNormal = normalize(vNormal);

    // Grass, stones and soil hide the ground from a light skimming in below about ten degrees.
    s.relief = 0.18;

    // Airless dust scatters light back the way it came, which flattens the disc and brightens it at full phase.
    s.regolith = body.deepWater.w < -0.5 ? 1.0 : 0.0;
    s.probe = 0.0;

    if (detail > 0.0) {

        n = normalize(mat3(pc.model) * normalize(vMapNormal + normalOffset * detail));

    }

    n = normalize(n - reliefGradient);

    s.albedo *= 1.0 + 0.6 * (1.0 - 0.9 * calm) * d;
    s.roughness = clamp(s.roughness + 0.1 * d, 0.3, 1.0);

    if (weathered) {

        // Grass yellows where the ground runs dry and grows dark and lush in the hollows.
        s.albedo *= exp2(weights[0] * (vec3(1.4, 0.8, 0.1) * patchy + vec3(0.4, -0.1, 0.3) * d));

        // Grass stands dark and rank or bleached to straw, over thatch that it shades.
        s.albedo *= exp2(weights[0] * (vec3(1.5, 0.8, 0.5) * sward.y + vec3(0.25, 0.45, 0.2) * sward.x));
        s.occlusion *= 1.0 - weights[0] * clamp(-0.9 * sward.x, 0.0, 0.5);

        // Dry basins and highland valleys vary between pale scree, ochre dust and darker vegetated draws so distant valleys never read as flat clay.
        float basinMottle = patchy * 0.75 + fine * 0.65;

        if (calm > 0.0) {

            basinMottle = mix(basinMottle, 1.3 * sweep + 0.9 * (DetailNoise(5200.0, 47.0, metresPerPixel) - 0.5), calm);

        }

        float ridgeTone = clamp(broad.y / max(GroundTexel() * 6.0, 40.0), -0.5, 0.5);

        s.albedo *= exp2(weights[1] * (vec3(0.55, 0.42, 0.25) * basinMottle + vec3(-0.35, -0.22, -0.1) * ridgeTone));
        s.albedo *= exp2(weights[2] * (vec3(-0.35, 0.15, -0.25) * basinMottle + vec3(0.45, 0.4, 0.35) * (ridgeTone + 0.5 * d)));

        // Weathered rock is stained and lichened in patches; scree is paler, fresher stone.
        s.albedo *= exp2(weights[4] * (1.0 * patchy - 0.6 * d));
        s.albedo *= mix(vec3(1.0), vec3(1.15, 1.22, 1.35), scree);

        // Wind packs, scours and dirties a snowfield, so even a distant one is not a flat sheet.
        s.albedo *= 1.0 + weights[5] * (0.25 * patchy + 0.15 * d);

        // Bedding: bands of harder and softer rock at fixed heights, folded over kilometres; each set settles to its mean once a band is under a pixel.
        float rockBed = clamp(weights[4] + 0.55 * weights[2] * smoothstep(0.05, 0.18, tilt), 0.0, 1.0);

        if (rockBed > 0.01) {

            float bedded = vAltitude + (DetailNoise(2400.0, 31.0, metresPerPixel) - 0.5) * 400.0 + (DetailNoise(500.0, 37.0, metresPerPixel) - 0.5) * 60.0;
            float bands = 0.0;
            float thickness = 90.0;
            float strength = 0.5;

            for (int k = 0; k < 3; k++) {

                float bed = smoothstep(0.25, 0.75, ValueNoise(vec3(bedded / thickness, 3.7 * float(k), 0.5), DetailPeriod)) - 0.5;

                bands += bed * strength * (1.0 - smoothstep(0.25 * thickness, 0.6 * thickness, altitudeStep));
                thickness *= 0.31;
                strength *= 0.7;

            }

            // Scree, soil and lichen hide most of it.
            float bare = smoothstep(0.4, 0.75, DetailNoise(1100.0, 43.0, metresPerPixel));

            s.albedo *= exp2((0.3 + 0.7 * bare) * rockBed * bands);

        }

    }

    // The ground's own colour, as satellites see it round here; over forest they see the crowns, never the litter.
    s.albedo *= mix(vTone, vec3(1.0), clamp(weights[5] + weights[6] + weights[7] + smoothstep(0.0, 0.3, forestShare), 0.0, 1.0));

    // Forest takes the colour its crowns and shade average to: partly under the scatter trees, so the ground between them matches the forest beyond, then fully past their reach. Close by it stays litter, while undergrowth is still drawn on it.
    float canopyReach = body.canopy.w > 0.0 ? -pc.detail.w : 0.0;
    float canopyDistance = length(frame.cameraPosition.xyz - vWorldPosition);
    float beyond = canopyReach > 0.0 ? max(smoothstep(0.3 * canopyReach, canopyReach, canopyDistance), 0.75 * smoothstep(UndergrowthReach.x, UndergrowthReach.y, canopyDistance)) : 1.0;

    if (body.canopy.w > 0.0 && forestShare > 0.0) {

        float canopy = forestShare * beyond;

        // Crown-sized lumps, lit on top and dark between, until they shrink below a pixel.
        float lumps = DetailNoise(8.0, 0.0, metresPerPixel) * 0.6 + DetailNoise(4.0, 7.0, metresPerPixel) * 0.4;
        float resolved = 1.0 - smoothstep(3.0, 12.0, metresPerPixel);
        float shading = mix(1.0, 0.45 + 1.1 * smoothstep(0.3, 0.75, lumps), resolved);

        vec3 canopyTint = mix(body.canopy.rgb * vTone * exp2(patchy * vec3(0.35, 0.22, -0.15)), vec3(0.3, 0.33, 0.37), 0.55 * weights[5]);

        s.albedo = mix(s.albedo, canopyTint * shading, canopy);
        s.roughness = mix(s.roughness, 0.9, canopy);

        // Crowns shade the gaps between them, which a flat surface cannot.
        s.occlusion *= mix(1.0, mix(0.5, 0.7, beyond), forestShare);

    }

    float paved = weathered && max(vPaving.x, vPaving.y) > -4.0 ? LayPaving(body, s, normalOffset, bodyUp, detailDx, detailDy, bodyNormal, metresPerPixel) : 0.0;

    if (paved > 0.0) {

        n = normalize(mix(n, normalize(mat3(pc.model) * normalize(vMapNormal + normalOffset)), paved));

    }

    if (ocean && shore < WashCeiling && vShore.y < 120.0) {

        ApplySwash(s, n, shore, tilt, forestShare, metresPerPixel);

    }

    if (weathered) {

        ApplyGroundWeather(s, n, vDetail, normalize(vUp), bodyUp, mat3(pc.model), tilt, d, patchy, shore, forestShare, weights[5], weights[3], weights[4], metresPerPixel);

    }

    if (ScarCount() > 0) {

        float burnt = ScarBurn(vWorldPosition);
        float dried = ScarSinge(vWorldPosition);

        s.albedo = mix(s.albedo, dot(s.albedo, vec3(0.3, 0.6, 0.1)) * vec3(0.92, 0.66, 0.42), 0.7 * dried);
        s.albedo = mix(s.albedo, vec3(0.020, 0.018, 0.016) + s.albedo * 0.08, burnt * 0.93);
        s.roughness = mix(s.roughness, 0.95, burnt);

    }

    // From far off ground holds no mirror: leaves, grains and stones scatter every glint a smooth distant surface would throw.
    s.roughness = mix(s.roughness, max(s.roughness, 0.92), smoothstep(0.5, 6.0, metresPerPixel));

    // Specular anti-aliasing: normals that vary within a pixel widen its highlight instead of sparkling.
    vec3 normalChange = abs(dFdx(n)) * joined.x / coarse.x + abs(dFdy(n)) * joined.y / coarse.y;

    s.roughness = sqrt(clamp(s.roughness * s.roughness + min(dot(normalChange, normalChange) * 2.0, 0.4), 0.0, 1.0));

    // Turf on level ground is one surface with its tufts, which shade it only by the maps: screen-space shadows of every blade would blacken it.
    float lawn = weathered ? smoothstep(0.4, 0.7, weights[0]) * (1.0 - forestShare) * (1.0 - paved) : 0.0;

    s.occlusion *= vOpenSky * mix(ScreenOcclusion(shadedAt, s.albedo), 1.0, 0.6 * lawn);

    vec3 shadeView = normalize(frame.cameraPosition.xyz - shadePos);
    float shadow = lawn > 0.5 && distance(vWorldPosition, frame.cameraPosition.xyz) < TurfShadeReach ? CascadeSunShadow(shadePos, normalize(vNormal)) : SunShadow(shadePos, normalize(vNormal));

    shadow *= parallaxShadow;
    vec3 radiance = ShadeSurface(s, shadePos, n, shadeView, shadow);

    if (weights[5] > 0.3 && shadow > 0.0) {

        radiance += SnowGlints(vNear, bodyNormal, n, shadeView, metresPerPixel) * smoothstep(0.3, 0.8, weights[5]) * (1.0 - forestShare * beyond) * shadow * SunIlluminanceAt(shadePos);

    }

    outColor = SceneOutput(radiance, shadePos, shadedAt);

    if (sagged) {

        outColor.a = DryGround;

    }

}
