#version 450

#include "common.glsl"
#include "terrain_push.glsl"
#include "terrain_materials.glsl"

layout(location = 0) in vec3 vWorldPosition;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec4 vSurface;
layout(location = 3) in vec3 vDetail;
layout(location = 4) in vec2 vShore;
layout(location = 5) in vec3 vUp;
layout(location = 6) in vec3 vBodyNormal;
layout(location = 7) in vec4 vWeights0;
layout(location = 8) in vec4 vWeights1;
layout(location = 9) in float vCanopy;
layout(location = 12) in vec3 vNear;
layout(location = 13) flat in uint vCover;
layout(location = 14) in float vAltitude;
layout(location = 15) in float vMorph;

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

// Value noise over the body-fixed detail position at a wavelength in metres, settling to its mean once a pixel spans a quarter to a half of it, where it would only shimmer.
float DetailNoise(float wavelength, float offset, float metresPerPixel) {

    float fade = smoothstep(0.25 * wavelength, 0.5 * wavelength, metresPerPixel);

    return fade >= 1.0 ? 0.5 : mix(ValueNoise(vDetail / wavelength + offset, DetailPeriod / wavelength), 0.5, fade);

}

// Ground variation below the mesh resolution, from 128 m down to 4 m where detail textures take over; octaves fade under a pixel. x: soft variation about zero; y: the same octaves creased into ridges, in metres, each as steep as the last, which is what broken rock looks like at any range.
vec2 Detail(vec3 p) {

    float footprint = length(fwidth(p));
    vec2 sum = vec2(0.0);
    float amplitude = 0.5;
    float scale = 1.0 / 128.0;

    for (int octave = 0; octave < 6; octave++) {

        float fade = 1.0 - smoothstep(0.25, 0.5, footprint * scale);

        // Octaves only get finer, so once one is below a pixel the rest are too.
        if (fade <= 0.0) {

            break;

        }

        float noise = ValueNoise(p * scale, DetailPeriod * scale) - 0.5;

        sum += vec2(noise * amplitude, (0.25 - abs(noise)) / scale) * fade;
        amplitude *= 0.75;
        scale *= 2.0;

    }

    return sum;

}

// Relief between what the mesh carries and what Detail adds, in metres per unit of slope: a chunk's vertices drop everything shorter than a few of their spacings, and towards its far edge a few of its parent's.
float Relief(vec3 p, float spacing, float metresPerPixel) {

    float sum = 0.0;
    float wavelength = 4096.0;

    for (int octave = 0; octave < 5; octave++) {

        float carried = (1.0 - smoothstep(3.0, 6.0, wavelength / spacing)) * (1.0 - smoothstep(0.25, 0.5, metresPerPixel / wavelength));

        if (carried > 0.0) {

            sum += (ValueNoise(p / wavelength + 7.0 * float(octave), DetailPeriod / wavelength) - 0.5) * wavelength * carried;

        }

        wavelength *= 0.5;

    }

    return sum;

}

vec3 SrgbToLinear(vec3 c) {

    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c));

}

const int Picks = 3;

// The swash zone: metres above the water the waves run up, and metres across the ground from its edge they reach.
const float SwashHeight = 0.6;
const float SwashReach = 25.0;

// Only the last backwash's film, this high and this far up, still shines; the rest of the swash zone is damp and matte.
const float FilmHeight = 0.12;
const float FilmReach = 6.0;

// The sea floor: the beach's own sand soaked dark under the water, silt past the depth the waves stir, and seagrass on the flats between.
const int BeachChannel = 3;
const float SoakedSand = 0.6;
const vec3 SeaSilt = vec3(0.16, 0.15, 0.12);
const vec3 SeaGrass = vec3(0.035, 0.06, 0.03);

// The floor's albedo depth metres down, and its shading normal in render space.
vec3 SeaFloor(TerrainBody body, float depth, vec3 dx, vec3 dy, float metresPerPixel, out vec3 floorNormal) {

    vec3 bodyNormal = normalize(vBodyNormal);
    vec3 grain = vec3(1.0);
    vec3 relief = vec3(0.0);

    if (body.layers0[BeachChannel] >= 0) {

        float fade;
        DetailSample sand = SampleMaterial(body, BeachChannel, vNear, dx, dy, bodyNormal, metresPerPixel, vSurface.a, fade);

        grain = mix(vec3(1.0), sand.albedo, fade);
        relief = sand.normal * fade;

    }

    floorNormal = normalize(mat3(pc.model) * normalize(bodyNormal + relief));

    vec3 bed = body.palette[BeachChannel].rgb * grain * SoakedSand;

    // Meadows wander over kilometres, and the finer octave breaks their edges.
    float meadow = smoothstep(0.58, 0.75, DetailNoise(1024.0, 13.0, metresPerPixel) * 0.7 + DetailNoise(256.0, 29.0, metresPerPixel) * 0.3) * smoothstep(1.5, 3.0, depth) * (1.0 - smoothstep(12.0, 20.0, depth));

    bed = mix(bed, SeaSilt, smoothstep(4.0, 30.0, depth));

    return mix(bed, SeaGrass, meadow * 0.6);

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
    bool ocean = body.deepWater.w > 0.5;

    // Relief the mesh is too coarse to carry, as a height whose screen slope tilts the shading normal.
    vec2 variation = Detail(vDetail);
    float d = variation.x;
    vec2 reliefSlope = vec2(dFdx(d), dFdy(d));
    vec2 ruggedSlope = vec2(dFdx(variation.y), dFdy(variation.y));
    float broad = Relief(vDetail, pc.morph.w * (1.0 + vMorph), metresPerPixel);
    vec2 broadSlope = vec2(dFdx(broad), dFdy(broad));
    vec3 worldDx = dFdx(vWorldPosition);
    vec3 worldDy = dFdy(vWorldPosition);

    // Signed metres above the nearest water, from the vertices: the builder keeps it exact where the shore crosses them, so the waterline is smooth between them.
    float shore = vShore.x;

    // A lake's mesh is its level surface, standing above the sea and over its own bed; under the sea the mesh is the floor, where shore and altitude agree. Lagoons lie lower than any fixed height, and the faces joining a lake to the sea carry the lake's depth down to the sea: read as floor above the waves, both showed as black notches along the coast.
    bool lake = ocean && shore < 0.0 && vAltitude > 0.0 && vAltitude - shore > LakeRise;

    // Under the sea the ground is its floor, lit here as if no water stood over it and left without haze, for the water passes to dim through the column above; a pixel they leave undrawn still shows the wet bed, never a hole.
    if (ocean && shore < 0.0 && !lake) {

        // The sea stands over the floor by the mesh's own depth: where a face runs up to a lake, shore holds the lake's.
        float floorDepth = max(min(-shore, -vAltitude), 0.0);

        // No light comes back up through this much water, so the bed is not worth lighting.
        if (floorDepth > SeaFloorSeen) {

            outColor = vec4(0.0, 0.0, 0.0, SeaFloorMark);

            return;

        }

        vec3 floorNormal;
        vec3 bed = SeaFloor(body, floorDepth, detailDx, detailDy, metresPerPixel, floorNormal);
        float shadow = SunShadow(vWorldPosition, normalize(vNormal));

        outColor = vec4(Expose(BedLight(bed, vWorldPosition, floorNormal, shadow, ScreenOcclusion(gl_FragCoord.xy, bed))), SeaFloorMark);

        return;

    }

    // A lake's surface is left to the water pass, with its muddy bed and depth.
    if (lake) {

        outColor = vec4(mix(macro, vec3(0.07, 0.055, 0.035), 0.8), LakeMark + LakeMarkSpan * min(-shore / LakeMarkDepth, 1.0));

        return;

    }

    float weights[8] = float[](vWeights0.x, vWeights0.y, vWeights0.z, vWeights0.w, vWeights1.x, vWeights1.y, vWeights1.z, vWeights1.w);
    int layers[8] = int[](body.layers0.x, body.layers0.y, body.layers0.z, body.layers0.w, body.layers1.x, body.layers1.y, body.layers1.z, body.layers1.w);

    // Under forest the floor is the cover's own ground, such as litter, with patches of the channels showing through.
    float forestShare = clamp(vCanopy, 0.0, 1.0);
    int groundSlot = GroundSlot(body, vCover);

    if (groundSlot >= 0 && forestShare > 0.0) {

        float patches = DetailNoise(24.0, 41.0, metresPerPixel) * 0.65 + DetailNoise(6.0, 5.0, metresPerPixel) * 0.35;
        float laid = forestShare * mix(0.4, 1.0, smoothstep(0.35, 0.6, patches));

        for (int c = 0; c < 8; c++) {

            weights[c] *= 1.0 - laid;

        }

        weights[groundSlot] += laid;

    }

    float mottled = 0.0;

    for (int c = 0; c < 8; c++) {

        mottled += weights[c];

    }

    // Rock and broken ground stand metres proud; turf and sand lie nearly smooth.
    vec3 geometric = normalize(vNormal);
    float steep = smoothstep(0.2, 0.55, 1.0 - dot(geometric, normalize(vUp)));
    float rocky = clamp(max((weights[4] * 1.5 + weights[2] * 0.5 + weights[1] * 0.2 + weights[6] * 0.4 + weights[7] * 0.6) / max(mottled, 1e-4), steep), 0.0, 1.0);
    float reliefMetres = mix(0.35, 3.5, rocky) * (1.0 - 0.8 * forestShare);
    vec3 r1 = cross(worldDy, geometric);
    vec3 r2 = cross(geometric, worldDx);
    float area = dot(worldDx, r1);
    float broadMetres = (0.015 + 0.1 * rocky) * (1.0 - 0.5 * forestShare);
    // Any sloping open ground is broken, not only what the palette calls rock: level fields stay smooth.
    float broken = max(rocky, smoothstep(0.03, 0.2, 1.0 - dot(geometric, normalize(vUp)))) * (1.0 - 0.8 * forestShare);
    vec2 creases = ruggedSlope * (0.3 * broken);
    vec2 slopes = reliefSlope * reliefMetres + creases + broadSlope * broadMetres;
    float tangentScale = sign(area) / max(abs(area), 1e-9);
    vec3 reliefGradient = (r1 * slopes.x + r2 * slopes.y) * tangentScale;

    // Where the ground stands steep the soil and snow slide off and leave crag. The slope is the mesh's own: the shading relief would lay the rock down in blotches.
    float crag = layers[4] >= 0 && body.deepWater.w > -0.5 ? smoothstep(0.2, 0.6, 1.0 - dot(geometric, normalize(vUp)) + 0.15 * d) * (1.0 - 0.7 * forestShare) : 0.0;

    for (int c = 0; c < 8; c++) {

        weights[c] = weights[c] / max(mottled, 1e-4) * (1.0 - crag) + (c == 4 ? crag : 0.0);

    }

    macro = mix(macro, body.palette[4].rgb, crag);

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

            samples[i] = SampleMaterial(body, pick[i], position, detailDx, detailDy, bodyNormal, metresPerPixel, vSurface.a, materialFade);
            fade = max(fade, materialFade);

            // Heights sharpen transitions at the fine level only, so the broad copies never print.
            float contrast = 0.45 * TileFade(metresPerPixel, scale);
            float breakup = (DetailNoise(32.0, float(pick[i]) * 17.0, metresPerPixel) - 0.5) * 0.5;

            heightWeight[i] = pickWeight[i] + samples[i].height * contrast + breakup * contrast;
            top = max(top, heightWeight[i]);
            covered += pickWeight[i];

        }

        float total = 0.0;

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

            // The texture's variation about its mean, over the palette colour: detail averages back to the vertex colours at a distance.
            albedo += w * body.palette[pick[i]].rgb * samples[i].albedo;
            normalOffset += w * samples[i].normal;
            roughness += w * samples[i].roughness;
            occlusion += w * samples[i].occlusion;

        }

    }

    float detail = fade * clamp(covered, 0.0, 1.0);

    Surface s;

    s.albedo = mix(macro, albedo, detail);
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
    s.probe = 0.0;

    if (detail > 0.0) {

        n = normalize(mat3(pc.model) * normalize(bodyNormal + normalOffset * detail));

    }

    n = normalize(n - reliefGradient);

    s.albedo *= 1.0 + 0.6 * d;
    s.roughness = clamp(s.roughness + 0.1 * d, 0.3, 1.0);

    // Body-fixed kilometres bridge the gap between the vertex colours and metre-scale detail; the noise volume is mip-mapped, so it settles with distance.
    vec3 regional = bodyUp * (body.shallowWater.w / 52000.0);
    vec3 distortion = texture(cloudNoise, regional * 0.09).gba - 0.5;
    float geology = ValueNoise(regional + distortion * 1.7, DetailPeriod) - 0.5;
    float localTone = ValueNoise(regional * 4.7 + distortion * 2.3, DetailPeriod) - 0.5;

    localTone *= 1.0 - smoothstep(1400.0, 6000.0, metresPerPixel);
    geology *= 1.0 - smoothstep(9000.0, 40000.0, metresPerPixel);

    float tone = geology + 0.52 * localTone;

    s.albedo *= exp2(tone * vec3(0.85, 0.72, 0.6) * 0.6);
    s.albedo *= mix(vec3(1.0), exp2(tone * vec3(0.6, -0.12, -0.45) * 0.6), vWeights0.x);

    // Forest takes the colour its crowns and shade average to: partly under the scatter trees, so the ground between them matches the forest beyond, then fully past their reach.
    float canopyReach = body.canopy.w > 0.0 && pc.detail.w <= 0.0 ? -pc.detail.w : 0.0;
    float beyond = canopyReach > 0.0 ? smoothstep(0.3 * canopyReach, canopyReach, length(frame.cameraPosition.xyz - vWorldPosition)) : 1.0;

    if (body.canopy.w > 0.0 && forestShare > 0.0) {

        float canopy = forestShare * beyond;

        // Crown-sized lumps, lit on top and dark between, until they shrink below a pixel.
        float lumps = DetailNoise(8.0, 0.0, metresPerPixel) * 0.6 + DetailNoise(4.0, 7.0, metresPerPixel) * 0.4;
        float resolved = 1.0 - smoothstep(3.0, 12.0, metresPerPixel);
        float shading = mix(1.0, 0.45 + 1.1 * smoothstep(0.3, 0.75, lumps), resolved);

        s.albedo = mix(s.albedo, body.canopy.rgb * shading, canopy);
        s.roughness = mix(s.roughness, 0.9, canopy);

        // Crowns shade the gaps between them, which a flat surface cannot.
        s.occlusion *= mix(1.0, 0.7, canopy);

    }

    // Traffic, blast and runoff wear the ground round the paved slab to gravel and dirt, so the slab does not meet lawn along a ruled edge.
    if (body.pad.w > 0.0) {

        vec3 offset = (bodyUp - body.site.xyz) * body.shallowWater.w;
        vec2 local = vec2(dot(offset, body.pad.xyz), dot(offset, cross(body.site.xyz, body.pad.xyz)));
        float outside = max(abs(local.x), abs(local.y)) - body.pad.w;

        if (outside < 40.0) {

            float ragged = DetailNoise(8.0, 0.0, metresPerPixel) * 0.65 + DetailNoise(2.0, 3.0, metresPerPixel) * 0.35;
            float worn = 1.0 - smoothstep(0.0, 6.0 + 22.0 * ragged, outside + 4.0 * ragged);
            vec3 gravel = vec3(0.2, 0.18, 0.145) * (0.7 + 0.6 * ragged);

            // Grime washed off the slab darkens its first metres.
            gravel *= mix(0.6, 1.0, smoothstep(0.0, 3.0, outside));

            s.albedo = mix(s.albedo, gravel, 0.9 * worn);
            s.roughness = mix(s.roughness, 0.95, worn);

        }

    }

    // Wet ground in the swash zone is darker and glossier, unless trees stand on it. The builder measures the water's edge across the ground, so low flats inland stay dry however near the water's level they lie.
    if (ocean && shore >= 0.0 && shore < SwashHeight && vShore.y < SwashReach) {

        // A strip thinner than a pixel is no mirror.
        float visible = (1.0 - smoothstep(2.0, 8.0, metresPerPixel)) * (1.0 - forestShare);
        float damp = (1.0 - smoothstep(0.3 * SwashHeight, SwashHeight, shore)) * (1.0 - smoothstep(0.4 * SwashReach, SwashReach, vShore.y)) * visible;
        float film = (1.0 - smoothstep(0.0, FilmHeight, shore)) * (1.0 - smoothstep(0.0, FilmReach, vShore.y)) * visible;

        s.albedo *= 1.0 - 0.4 * damp;
        s.roughness = mix(mix(s.roughness, 0.6, damp), 0.35, film);

    }

    if (pc.detail.w > 0.0) {

        float level = pc.detail.w - 1.0;

        s.albedo = 0.5 + 0.5 * cos(6.2831 * (level / 7.0 + vec3(0.0, 0.33, 0.67)));

    }

    // From far off ground holds no mirror: leaves, grains and stones scatter every glint a smooth distant surface would throw.
    s.roughness = mix(s.roughness, max(s.roughness, 0.92), smoothstep(0.5, 6.0, metresPerPixel));

    // Specular anti-aliasing: normals that vary within a pixel widen its highlight instead of sparkling.
    vec3 normalChange = fwidth(n);

    s.roughness = sqrt(clamp(s.roughness * s.roughness + min(dot(normalChange, normalChange) * 2.0, 0.4), 0.0, 1.0));

    s.occlusion *= ScreenOcclusion(gl_FragCoord.xy, s.albedo);
    s.albedo *= CascadeTint(vWorldPosition);

    float shadow = SunShadow(vWorldPosition, normalize(vNormal)) * parallaxShadow;
    vec3 radiance = ShadeSurface(s, vWorldPosition, n, v, shadow);

    outColor = SceneOutput(radiance, vWorldPosition, gl_FragCoord.xy);

}
