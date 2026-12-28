#version 450

#include "common.glsl"
#include "plume_common.glsl"

layout(location = 0) flat in uint vVolumeIndex;

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(std430, set = 1, binding = 1) readonly buffer PlumeVolumes {

    ivec4 count;
    PlumeCurrent currents[PlumeMaxCurrents];
    PlumeVolume items[];

} plumeVolumes;

layout(std430, set = 1, binding = 2) readonly buffer PlumeLayers {

    PlumeLayer items[];

} plumeLayers;

layout(std430, set = 1, binding = 3) readonly buffer PlumeHulls {

    ivec4 count;
    PlumeHull items[128];
    int indices[512];

} plumeHulls;

layout(push_constant) uniform Push {

    vec4 params;
    vec4 tuning;

} pc;

layout(location = 0) out vec4 outColor;

#include "plume_contact.glsl"

// Which of the volume's first 64 hulls this pixel's ray passes close enough to for the march to feel, the stretch of it over which it does, and from how far off.
uvec2 nearHulls = uvec2(0u);
vec2 nearHullSpan = vec2(1e30, -1e30);
float nearHullBand = 0.0;

void FindNearHulls(PlumeVolume v, vec3 rayOrigin, vec3 rayDir, float tEnter, float tExit) {

    for (int i = 0; i < min(v.hullRange.y, 64); i++) {

        PlumeHull h = plumeHulls.items[plumeHulls.indices[v.hullRange.x + i]];
        bool box = h.meta.z > 0.5;
        vec3 center = box ? h.aft.xyz : 0.5 * (h.aft.xyz + h.fore.xyz);
        float widest = max(h.aft.w, h.fore.w);
        float size = box ? length(vec3(h.aft.w, h.fore.w, h.extra.w)) + h.meta.w : sqrt(0.25 * dot(h.fore.xyz - h.aft.xyz, h.fore.xyz - h.aft.xyz) + widest * widest) + h.extra.x;
        float band = max(h.meta.y * 2.4, v.originRadius.w * 0.55) + 0.5;
        float reach = size + band;

        vec3 offset = center - rayOrigin;
        float along = dot(offset, rayDir);
        float inside = reach * reach - (dot(offset, offset) - along * along);

        if (inside <= 0.0) {

            continue;

        }

        float chord = sqrt(inside);

        if (along + chord < tEnter || along - chord > tExit) {

            continue;

        }

        nearHulls[i >> 5] |= 1u << uint(i & 31);
        nearHullSpan = vec2(min(nearHullSpan.x, along - chord), max(nearHullSpan.y, along + chord));
        nearHullBand = max(nearHullBand, band);

    }

}

// Smooth-min signed distance across the hulls near this ray, and the two nearest of them.
float NearestHull(PlumeVolume v, vec3 p, out ivec2 nearest) {

    float smoothD = 1e4;
    vec2 best = vec2(1e30);

    nearest = ivec2(-1);

    for (int word = 0; word < 2; word++) {

        for (uint bits = nearHulls[word]; bits != 0u; bits &= bits - 1u) {

            int index = plumeHulls.indices[v.hullRange.x + word * 32 + findLSB(bits)];
            float d = PlumeHullSdf(p, plumeHulls.items[index]);

            if (d < best.x) {

                best = vec2(d, best.x);
                nearest = ivec2(index, nearest.x);

            } else if (d < best.y) {

                best.y = d;
                nearest.y = index;

            }

            smoothD = PlumeSmin(smoothD, d, 0.24);

        }

    }

    return smoothD;

}

float PairSdf(vec3 p, PlumeHull a, PlumeHull b) {

    return PlumeSmin(PlumeHullSdf(p, a), PlumeHullSdf(p, b), 0.24);

}

// Outward normal where the two nearest hulls blend, so it turns smoothly across their joint; any others are too far to bend it.
vec3 HullGradient(vec3 p, ivec2 nearest, float eps) {

    const vec2 k = vec2(1.0, -1.0);

    PlumeHull a = plumeHulls.items[nearest.x];
    PlumeHull b = plumeHulls.items[nearest.y < 0 ? nearest.x : nearest.y];

    return normalize(
        k.xyy * PairSdf(p + k.xyy * eps, a, b) +
        k.yyx * PairSdf(p + k.yyx * eps, a, b) +
        k.yxy * PairSdf(p + k.yxy * eps, a, b) +
        k.xxx * PairSdf(p + k.xxx * eps, a, b));

}

// Domain-warped multi-octave 3D turbulence locked to the plume's own (u, w, x) frame.
// Returns (large rolling eddy, high-contrast billow wisp, supersonic axial filament streak) with pixel-scale LOD
// so fine fire detail stays crisp instead of blurring out to constant grey.
vec3 FlowTurbulence(vec3 localPos, float scale, float scrollSpeed, float time, float seed, float pixelFootprint) {

    float x = max(localPos.z, 0.0);
    float invScale = 1.0 / max(scale, 0.15);

    // Detail finer than a pixel or a march step only shows up as grain.
    float lodA = clamp(log2(max(pixelFootprint * invScale * 0.25 * 16.0, 1.0)), 0.0, 3.0);
    float lodB = clamp(log2(max(pixelFootprint * invScale * 0.65 * 16.0, 1.0)), 0.0, 3.5);

    // Coarse rolling shear eddies advecting downstream.
    float advectedX = x * 0.38 * invScale - time * scrollSpeed * 0.28;
    vec3 coordA = vec3(localPos.xy * invScale, advectedX) * 0.30 + vec3(seed * 0.13, seed * 0.29, seed * 0.07);
    vec4 nA = textureLod(cloudNoise, coordA, lodA);

    // Domain-warped fine fiery detail & turbulent billows.
    vec2 warp = (nA.gb - 0.5) * 0.85;
    vec2 rotXY = vec2(localPos.x * 0.6 - localPos.y * 0.8, localPos.x * 0.8 + localPos.y * 0.6) * invScale + warp;
    vec3 coordB = vec3(rotXY * 2.2, advectedX * 1.9 - time * scrollSpeed * 0.18) * 0.34 + vec3(0.41, 0.19, 0.63);
    vec4 nB = textureLod(cloudNoise, coordB, lodB);

    // Supersonic flow-aligned longitudinal streamlines / shear filaments (slower axial frequency, sharp radial frequency).
    vec3 coordS = vec3(localPos.xy * invScale * 2.4 + warp * 0.45, x * 0.14 * invScale - time * scrollSpeed * 0.42) * 0.32 + vec3(0.17, 0.53, seed * 0.19);
    vec4 nS = textureLod(cloudNoise, coordS, lodB);

    float eddy = nA.r * 0.58 + nB.g * 0.42;
    float wisp = smoothstep(0.18, 0.84, nA.g * 0.42 + nB.r * 0.58);
    float filament = smoothstep(0.24, 0.82, nS.r * 0.60 + nB.b * 0.40);

    return vec3(eddy, wisp, filament);

}

// Gas inside the bell, thinning and cooling as it widens from the throat to the lip, and the fire that shows through the throat.
vec3 SampleBellInterior(PlumeVolume v, float r, float x) {

    float exitR = v.originRadius.w;
    float depth = v.surface.w;

    if (x < -depth || x > 0.0 || depth <= 0.0) {

        return vec3(0.0);

    }

    float throat = v.bell.w;
    float down = clamp(1.0 + x / depth, 0.0, 1.0);
    float wall = exitR * mix(throat, 1.0, pow(down, 0.80)) * 0.96;
    float rn = r / wall;

    if (rn > 1.0) {

        return vec3(0.0);

    }

    float thinned = throat * exitR / wall;
    float inside = 1.0 - smoothstep(0.80, 1.0, rn);

    // Gone by the lip: past it the light would stand out of the bell as a block.
    float past = 1.0 - smoothstep(-0.30 * exitR, 0.0, x);

    // Slower, cooler gas hugs the wall.
    vec3 gas = v.bell.rgb * (mix(thinned * thinned, 1.0, 0.30) * mix(1.0, 0.60, rn * rn));

    // The fire lights up the gas well down the bell.
    float fire = exp(-down * down * 16.0) * exp(-rn * rn * 1.2);

    return (gas + v.surface.rgb * fire) * (inside * past * v.flow.x / exitR);

}

// How many shock cells lie between the bell and a distance down a jet, each a tenth shorter than the last as the edge eats into the core.
float ShockCells(float x, float spacing) {

    return -9.491 * log(max(1.0 - 0.1 * x / spacing, 0.01));

}

// Light of the shocks that criss-cross a jet: they close on the axis from the lip, cross, open out to the edge, are thrown back by it and cross again. What two crossings and the edge between them enclose is a diamond, hottest where the gas has just come through the first.
// `blur` is how far apart samples lie, over the jet's radius and over a cell.
float ShockGlow(PlumeVolume v, float rn, float cells, float sharpness, vec2 blur) {

    const float Widest = 0.72;

    float at = v.shocks.x;
    float disk = v.shocks.y;

    // The wrinkled edge blurs the shocks that start from it.
    float soft = 0.32 / sharpness * (1.0 + 0.30 * cells);
    float crisp = soft;

    soft += blur.x * 1.3;

    float since = cells - at;
    float down = fract(since);
    float opening = 1.0 - at;
    float front = down < opening ? down / opening : (1.0 - down) / at;

    // The edge that throws them back is thick, which rounds the corner there.
    front = 1.0 - pow(1.0 - front, 1.35);

    float sheet = (rn - mix(disk * 0.6, Widest, front)) / soft;
    float line = exp(-sheet * sheet) * smoothstep(0.0, 0.25, cells) * crisp / soft;

    // Nothing has been squeezed yet ahead of the first crossing.
    float struck = smoothstep(-0.03, 0.05, since);
    float inside = 1.0 - smoothstep(-1.0, 1.0, sheet);
    float body = inside * (0.30 + 0.80 * exp(-2.6 * down)) * struck;
    float crossing = min(down, 1.0 - down) / 0.10;
    float middle = max(disk, 0.12);
    float spot = middle / (middle + blur.x) * (1.0 - smoothstep(0.7, 1.6, rn / (middle + blur.x))) * exp(-crossing * crossing) * smoothstep(-0.25, 0.0, since);

    return mix(0.34 * line + body * smoothstep(0.0, 0.05, down) + 0.55 * spot, 0.32, smoothstep(0.12, 0.45, blur.y));

}

// Distance from the middle of a merged column as if its engines stood in a circle; the footprint they really stand in rounds off as the jets mix.
float RoundedRadius(PlumeVolume v, vec2 across, float x) {

    float uneven = length(v.footprint.xy);

    if (uneven < 0.02) {

        return length(across);

    }

    vec2 widest = v.footprint.xy / uneven;
    float aspect = mix(1.0 - uneven, 1.0, smoothstep(0.0, v.originRadius.w * 22.0, x));
    float along = dot(across, widest);

    return sqrt(along * along * aspect + (dot(across, across) - along * along) / aspect);

}

// What is left of a column where the jets of dead engines are missing from it, until the rest close in.
float GapsLeft(PlumeVolume v, vec2 across, float x) {

    if (v.footprint.z + v.footprint.w <= 0.0) {

        return 1.0;

    }

    vec2 closed = v.footprint.zw * (1.0 - smoothstep(v.shape.y, v.shape.y * 4.0, x));
    vec2 first = (across - v.surface.xy) / 0.95;
    vec2 second = (across - v.surface.zw) / 0.95;

    return (1.0 - 0.9 * closed.x * exp(-dot(first, first))) * (1.0 - 0.9 * closed.y * exp(-dot(second, second)));

}

// Evaluates all Waterfall-style layers at a single 3D point inside an Engine or Cluster plume.
void SampleJetLayers(
    PlumeVolume v,
    vec3 localPos,
    float r,
    float x,
    float time,
    float coreMergeWeight,
    float sheathMergeWeight,
    float filterSize,
    out vec3 totalEmission,
    out float totalExtinction,
    out vec3 weightedAlbedo) {

    totalEmission = vec3(0.0);
    totalExtinction = 0.0;
    weightedAlbedo = vec3(0.0);

    int first = v.layerRange.x;
    int count = v.layerRange.y;
    int scope = v.layerRange.z;
    float spacing = max(v.shape.z, 0.15);
    float mismatch = v.shape.w;
    float thinning = v.flow.y;
    float seed = v.flow.z;
    float angle = atan(localPos.y, localPos.x);
    // No two engines burn quite alike, or the shocks of a whole ring would line up.
    if (scope == PlumeScopeEngine) {

        spacing *= 0.86 + 0.28 * fract(seed * 0.618);

    }

    float cells = ShockCells(x, spacing);
    float edge = PlumeEdge(v, x, cells);

    // Jets side by side blur each other's bulges, so a column only ever widens.
    if (scope == PlumeScopeCluster) {

        float leaving = max(v.edge.y - v.edge.x, 1e-3);

        edge = v.edge.x + leaving * (1.0 - exp(-max(v.edge.z, 0.0) / leaving * x));

    }

    // Between its shocks a jet opens out and dims; mixing evens that out on the way down.
    float ordered = v.shocks.z * exp(-cells * 0.22) * (scope == PlumeScopeEngine ? 0.85 : 0.60 * smoothstep(0.0, 0.8, mismatch));

    // Eddies as wide as the plume that the air rolls up on its way down, and that tear it to rags by the end.
    float girth = max(v.edge.y, v.edge.x) + 0.028 * x;
    float rolling = v.flow.w * smoothstep(4.0, 34.0, x / max(v.edge.x, 0.1));

    // Mirrors OpenedOut: the wider a jet opens, the more its glow thins out with it.
    float opened = smoothstep(0.08, 0.52, thinning);
    float thinned = mix(0.48, 1.0, opened);

    vec4 billow = vec4(0.47);
    float curl = 0.47;

    if (rolling > 0.02) {

        float lod = clamp(log2(max(filterSize / girth * 5.0, 1.0)), 0.0, 3.0);
        float down = x / (max(v.edge.y, v.edge.x) * 1.7) - time * 30.0;

        billow = textureLod(cloudNoise, vec3(localPos.xy / girth * 0.13, down * 0.14) + vec3(seed * 0.31, seed * 0.11, seed * 0.17), lod);

        // Smaller eddies ride on the large ones, or the tail would look out of focus.
        curl = textureLod(cloudNoise, vec3(localPos.xy / girth * 0.47 + (billow.gb - 0.47) * 0.35, down * 0.50) + vec3(seed * 0.23, seed * 0.37, seed * 0.05), min(lod + 1.8, 3.5) * step(0.01, lod)).g;

    }

    vec3 turb = vec3(0.5);
    bool stirred = false;

    // Down where jets run together each takes on the look of the column.
    float melting = scope == PlumeScopeEngine ? v.bounds.w * smoothstep(v.shape.x * 0.3, v.shape.y * 1.6, x) : 0.0;
    float crest = mix(smoothstep(0.36, 0.60, billow.r * 0.32 + billow.g * 0.30 + curl * 0.38), 0.5, smoothstep(0.25, 0.8, filterSize / girth));

    for (int i = 0; i < count; i++) {

        PlumeLayer layer = plumeLayers.items[first + i];

        float layerLen = layer.geometry.x;
        float exitR = layer.geometry.y;
        float spread = layer.geometry.z;
        float radialPow = layer.geometry.w;
        float axialFalloff = layer.tailColorFalloff.w;
        float hollow = layer.albedoHollow.w;
        float diamondSharp = layer.detail.x;
        float diamondCount = layer.detail.y;
        float noiseAmp = layer.detail.z;
        float noiseFreq = layer.detail.w;
        float scrollSpeed = layer.motion.x;
        float turbStart = layer.motion.y;
        int kind = int(layer.motion.z + 0.5);

        // With little air to tear it, a flash is a smooth puff.
        float calm = kind == LayerKindTransient ? mix(0.35, 0.90, opened) : 0.0;

        noiseAmp *= 1.0 - calm;

        if (x < 0.0 || x > layerLen) {

            continue;

        }

        // Apply dynamic Engine <-> Cluster handoff weight early so faded layers skip all 3D noise fetches.
        float handoff = kind == LayerKindTransient
            ? 1.0
            : (kind == LayerKindSheath ? sheathMergeWeight : coreMergeWeight);

        if (handoff < 0.004) {

            continue;

        }

        float t = clamp(x / layerLen, 0.0, 1.0);

        if (t > 0.995) {

            continue;

        }

        // Every layer keeps its place within the jet's own edge, which mixing widens on the way down.
        float widening = spread + (scope == PlumeScopeEngine ? v.footprint.x : 0.0);

        // A flash is a puff at the bell, and does not open out as the exhaust does.
        float radius = (kind == LayerKindTransient ? v.edge.x : edge) * exitR / v.edge.x + widening * x;
        float rn = r / max(radius, 0.05);
        vec2 blur = filterSize / vec2(max(radius, 0.05), spacing);

        // Every layer has faded out by here, and the volume's bounds end here.
        if (rn > 1.50) {

            continue;

        }

        float mixing = smoothstep(turbStart, min(turbStart + 0.28, 1.0), t);
        float eddy = 0.5;
        float wisp = 0.5;
        float filament = 0.5;

        // Evaluate turbulence: 1 fast fetch for smooth VacuumFan / Engine jets, 3-octave domain warp for dense turbulent Cluster plumes.
        if (noiseAmp > 0.04 && kind != LayerKindDiamonds) {

            float noiseScale = max(radius * 0.88 / max(noiseFreq, 0.1), 0.22);

            if (scope == PlumeScopeEngine) {

                float invS = 1.0 / noiseScale;
                float lod = clamp(log2(max(filterSize * invS * 0.25 * 16.0, 1.0)), 0.0, 3.0);
                float advectedX = max(localPos.z, 0.0) * 0.36 * invS - time * scrollSpeed * 0.28;
                vec4 nA = textureLod(cloudNoise, vec3(localPos.xy * invS, advectedX) * 0.26 + vec3(seed * 0.13, seed * 0.29, seed * 0.07), lod);

                eddy = nA.r;
                wisp = smoothstep(0.18, 0.85, nA.g);
                filament = smoothstep(0.22, 0.84, nA.b);

            } else {

                // Eddies roll up into larger ones on the way down, the same ones for all that glows in them.
                if (!stirred) {

                    turb = FlowTurbulence(localPos, noiseScale * (1.0 + 0.5 * t), scrollSpeed, time, seed + 7.3, filterSize);
                    stirred = true;

                }

                eddy = turb.x;
                wisp = turb.y;
                filament = turb.z;

            }

        }

        // Smooth start right at the nozzle lip so the jet never clips abruptly in front of the bell.
        float lipFade = smoothstep(0.0, max(exitR * 0.18, 0.06), x);
        float edgeOnset = smoothstep(1.0, 9.0, x / v.edge.x);

        // The tail breaks up into tongues of unequal length instead of ending on a plane.
        float tongue = clamp(t + (0.5 - eddy) * mix(0.30, 0.85, t) * edgeOnset * (1.0 - calm), 0.0, 1.0);
        float axial = pow(1.0 - tongue, axialFalloff) * (1.0 - t * t) * lipFade;

        if (layer.motion.w > 0.0) {

            axial *= mix(0.05, 1.0, smoothstep(0.35, 1.0, t / layer.motion.w));

        }
        float dilution = (exitR * exitR) / max(radius * radius, 1e-4);

        // Outer turbulent displacement + Kelvin-Helmholtz boundary waves stay laminar right at the nozzle lip
        // (eliminating near-exit sparkle) and ramp smoothly into dynamic rolling fire downstream.
        float khRipple = sin(angle * 3.0 + x / max(exitR * 1.4, 0.35) - time * scrollSpeed * 0.9 + seed) * 0.08 * mixing;
        float edgeDisplace = ((eddy - 0.5) * 0.90 + (wisp - 0.5) * 0.40 + khRipple) * noiseAmp * edgeOnset + (0.27 - 0.62 * crest + (billow.b - 0.47) * 1.1 + (curl - 0.47) * 0.6) * rolling * 1.35;
        float radialDisplaced = max(rn + edgeDisplace, 0.0);

        // Each layer fades by its own curved bell; fading by the volume's straight cone drew that cone in the sky.
        float window = 1.0 - smoothstep(1.0, 1.5, max(rn, radialDisplaced));
        float density = 0.0;
        vec3 color = mix(layer.innerColorIntensity.rgb, layer.outerColorExtinction.rgb, smoothstep(0.14, 0.84, rn));

        color = mix(color, layer.tailColorFalloff.rgb, smoothstep(0.42, 0.95, t));

        if (kind == LayerKindDiamonds) {

            if (cells > diamondCount + 1.5) {

                continue;

            }

            float last = spacing * 10.0 * (1.0 - exp(-(diamondCount + 1.0) / 9.491));
            float cellDecay = exp(-cells / max(diamondCount * 0.5, 0.8)) * (1.0 - smoothstep(0.25, 1.0, x / last));

            // Shaken by the roar.
            float shimmer = 0.92 + 0.08 * sin(time * 58.0 + floor(cells) * 2.1 + seed);
            float glow = ShockGlow(v, rn, cells, diamondSharp, blur);

            color = mix(layer.outerColorExtinction.rgb, layer.innerColorIntensity.rgb, clamp(glow, 0.0, 1.0));
            density = glow * v.shocks.z * cellDecay * shimmer * axial;

        } else if (kind == LayerKindSheath) {

            // Turbulent afterburning tail mantle: ramps in downstream where ambient air mixes with unburned fuel,
            // preserving clean blue/pink methalox chemistry in the upper/mid plume and adding fiery orange licks at the tail.
            float coreFill = exp(-pow(radialDisplaced * 0.92, radialPow));
            float shellRing = exp(-pow((radialDisplaced - 0.66) * 2.3, 2.0));
            float radialProfile = mix(coreFill, shellRing * 1.18 + coreFill * 0.35, hollow);

            float sheathOnset = smoothstep(turbStart * 0.50, min(turbStart + 0.34, 0.92), t);
            float flameStructure = pow(clamp(wisp * 0.45 + filament * 0.45 + eddy * 0.25, 0.0, 1.0), 1.45);
            float licks = (0.20 + 2.25 * flameStructure) * sheathOnset;

            // Strong colour temperature modulation between bright orange-amber streaks and deep ember troughs.
            color = mix(layer.tailColorFalloff.rgb, color, clamp(0.30 + 0.95 * flameStructure, 0.0, 1.0));
            color = mix(color, layer.innerColorIntensity.rgb, pow(filament, 1.8) * 0.45);
            density = radialProfile * pow(dilution, thinned) * axial * licks;

        } else if (kind == LayerKindSoot) {

            // RP-1 incandescent soot column or dark fuel-rich gas-generator turbine exhaust.
            float coreFill = exp(-pow(radialDisplaced * 0.92, radialPow));
            float shellRing = exp(-pow((radialDisplaced - 0.70) * 2.7, 2.0));
            float radialProfile = mix(coreFill, shellRing, hollow);
            float billow = mix(0.88 + 0.24 * filament, 0.10 + 2.0 * pow(eddy * 0.45 + wisp * 0.30 + filament * 0.35, 1.3), mixing);

            // Subtle macro shock pulsing inside the bright soot column.
            float pulse = 1.0;

            if (hollow < 0.25 && diamondCount > 0.5) {

                pulse = mix(1.0, 0.45 + 1.9 * ShockGlow(v, rn, cells, diamondSharp, blur), ordered);

            }

            color = mix(color, layer.innerColorIntensity.rgb, filament * 0.25 * mixing);
            density = radialProfile * pow(dilution, thinned + 0.08) * axial * billow * pulse;

        } else if (kind == LayerKindTransient) {

            // Startup ignition fireball / TEA-TEB green flash: rapid turbulent puff right outside the bell.
            float puffProfile = exp(-pow(radialDisplaced * 1.25, mix(radialPow, 2.0, calm))) * smoothstep(0.0, exitR * mix(0.15, 0.60, calm), x);
            float chaos = mix(0.40 + 1.35 * (eddy * 0.45 + wisp * 0.30 + filament * 0.35), 1.0, calm);

            density = puffProfile * pow(dilution, 0.45) * axial * chaos;

        } else {

            // LayerKindCore: blazing inner nozzle jet or Super Heavy's collective braided mega-plume core.
            // Radial power softens naturally as ambient pressure drops so mid-altitude plumes broaden instead of staying a hard pencil.
            float effRadialPow = mix(radialPow, 1.70, smoothstep(0.10, 0.52, thinning));
            float reachOut = mix(1.22, 1.02, thinning);

            // The air wears a column's edge soft on the way down.
            if (scope == PlumeScopeCluster) {

                float fresh = (1.0 - smoothstep(0.0, 14.0, x / v.edge.x)) * (1.0 - opened);

                effRadialPow = mix(effRadialPow, 5.0, fresh);
                reachOut = mix(reachOut, 1.0, fresh);

            }

            // However soft its edge, it is half as bright at the same share of its width, or it would look pinched where it softens.
            float held = pow(0.693, 1.0 / effRadialPow) / (scope == PlumeScopeCluster ? 0.93 : 0.86);
            float radialProfile = exp(-pow(radialDisplaced * held, effRadialPow)) * min(held / reachOut, 1.0);

            // Longitudinal engine streamlines + rolling turbulent pockets keep the core richly textured instead of flat white.
            float streakMod = mix(0.40 + 1.15 * filament, 0.22 + 1.65 * (wisp * 0.35 + filament * 0.65), mixing);

            // The shock diamonds a whole cluster shares.
            float shocked = 0.0;

            if (scope == PlumeScopeCluster && diamondCount > 0.5) {

                float last = spacing * 10.0 * (1.0 - exp(-(diamondCount + 1.0) / 9.491));

                shocked = ShockGlow(v, rn, cells, diamondSharp + 1.6, blur) * exp(-cells / max(diamondCount * 0.7, 1.0)) * (1.0 - smoothstep(0.35, 1.0, x / last)) * mismatch;
                color = mix(color, vec3(1.0, 0.86, 0.96), clamp(shocked * 1.2, 0.0, 0.8));

            }

            // Keep hot core tint faithful to the propellant chemistry (blue-pink white for Methalox, warm gold-white for RP-1).
            float coreWhite = exp(-rn * rn * 4.8) * exp(-t * 2.8) * (0.45 + 0.55 * filament);

            color = mix(color, mix(layer.innerColorIntensity.rgb, vec3(1.0), 0.28), coreWhite * 0.45);
            float gathered = scope == PlumeScopeEngine ? mix(1.0, 0.22 + 1.5 * ShockGlow(v, rn, cells, 2.0, blur), ordered) : 1.0 - 0.40 * mismatch * exp(-cells * 0.25);

            // Eddies ride on the gas and not on the shocks standing in it, which stay clean.
            density = pow(dilution, thinned) * axial * (radialProfile * streakMod * gathered + shocked * diamondSharp * 1.7);

        }

        color = mix(color, layer.tailColorFalloff.rgb, melting * 0.6);

        if (kind != LayerKindDiamonds && kind != LayerKindTransient) {

            density *= mix(1.0, 0.12 + 1.55 * crest, min(rolling, 1.0) * 0.9);
            color = mix(color, mix(layer.tailColorFalloff.rgb, color, crest), min(rolling, 1.0) * 0.6);

        }

        // Eased to nothing: dropping it outright below some level drew that level as a shell round the plume.
        density = max(density * handoff * window - 1e-6, 0.0);

        if (density <= 0.0) {

            continue;

        }

        totalEmission += color * (layer.innerColorIntensity.w * density);

        float ext = layer.outerColorExtinction.w * density;

        totalExtinction += ext;
        weightedAlbedo += layer.albedoHollow.rgb * ext;

    }

    // The streak an engine that runs rich leaves in the column.
    if (scope == PlumeScopeCluster && v.bell.w > 0.0) {

        float wide = v.bell.z * 1.5 + 0.035 * x;
        vec2 off = (localPos.xy - v.bell.xy) / wide;
        float share = v.bell.w * exp(-dot(off, off)) * (1.0 - smoothstep(0.35, 0.85, x / v.axisLength.w));

        totalEmission = mix(totalEmission, vec3(1.0, 0.34, 0.07) * (dot(totalEmission, vec3(0.3, 0.6, 0.1)) * 2.4), min(share * 1.4, 1.0));

    }

}

// Adds up what a stopped exhaust emits and absorbs where its flame field has the given strength.
void AddStruckLayers(PlumeVolume v, float field, float stagnation, float rn, inout vec3 totalEmission, inout float totalExtinction, inout vec3 weightedAlbedo) {

    for (int i = 0; i < v.layerRange.y; i++) {

        PlumeLayer layer = plumeLayers.items[v.layerRange.x + i];
        vec3 col = mix(layer.innerColorIntensity.rgb, layer.outerColorExtinction.rgb, smoothstep(0.06, 0.45, rn));

        col = mix(col, layer.tailColorFalloff.rgb, smoothstep(0.32, 0.85, rn));
        col = mix(col, vec3(1.0, 0.96, 0.90), stagnation * 0.50);

        // Orange is fuel burning in air; with none about, what is stopped glows yellow.
        col = mix(col, vec3(1.0, 0.80, 0.42) * dot(col, vec3(0.3, 0.6, 0.1)), smoothstep(0.35, 0.75, v.flow.y) * (0.50 - 0.30 * stagnation));

        totalEmission += col * (layer.innerColorIntensity.w * field * 0.32);

        float ext = layer.outerColorExtinction.w * field * 0.35;

        totalExtinction += ext;
        weightedAlbedo += layer.albedoHollow.rgb * ext;

    }

}

// Openings round a hot-stage ring.
const float StageVents = 18.0;

// Exhaust stopped by a stage's end: a hot cushion against it, spilling over the rim and swept back along the stage in ragged tongues.
void SampleShedSheet(PlumeVolume v, vec3 localPos, float r, float h, float time, inout vec3 totalEmission, inout float totalExtinction, inout vec3 weightedAlbedo) {

    float reach = max(v.originRadius.w, 1.0);
    float thickness = max(v.axisLength.w, 0.5);
    float rim = v.shape.z;
    float past = max(r - rim * 0.85, 0.0);
    float gone = past / max(reach - rim * 0.85, 0.5);

    // High up nothing sweeps the sheet back, and the vents of the ring it leaves through still show in it.
    float free = smoothstep(0.45, 0.85, v.flow.y);

    // Over the rim the sheet curves away from the engines, more the further out it gets.
    float middle = thickness * 0.25 - past * (0.15 + mix(0.95, 0.45, free) * gone);
    float local = thickness * (0.28 + 0.12 * smoothstep(0.0, rim, r) + 0.55 * gone) + past * 0.10;

    float bounded = (1.0 - smoothstep(0.85, 1.0, gone)) * (1.0 - smoothstep(0.55, 1.0, -h / reach)) * (1.0 - smoothstep(0.6, 1.2, h / thickness));

    if (abs(h - middle) > local * 3.0 || bounded <= 0.0) {

        return;

    }

    float seed = v.flow.z;
    float across = (h - middle) / local;
    vec2 side = localPos.xy / (r + rim * 0.25);
    float travel = log(r / rim + 0.35);

    vec4 broad = SpreadingNoise(side * 0.38, travel * 0.55 - time * 0.62, across * 0.30, seed);
    vec4 fine = SpreadingNoise(side * 1.15 + (broad.gb - 0.47) * 0.5, travel * 1.25 - time * 1.55, across * 1.10, seed + 3.7);

    float flap = (broad.g - 0.47) * 3.2 * smoothstep(0.0, 0.5, gone);
    float offset = across + flap + (fine.b - 0.47) * 3.0;
    float sheet = exp(-offset * offset * 1.3);

    // Each tongue reaches its own length before it thins away.
    float ragged = clamp(gone + (broad.b - 0.47) * 1.9 * smoothstep(0.0, 0.3, gone), 0.0, 1.0);
    float crest = smoothstep(0.36, 0.60, fine.g * 0.60 + broad.a * 0.40);
    float body = mix(0.55 + 0.65 * crest, 0.12 + 1.70 * crest * crest, smoothstep(0.0, 0.45, gone));
    float petal = 0.5 + 0.5 * cos(atan(localPos.y, localPos.x) * StageVents + (broad.b - 0.47) * 5.0 + (fine.a - 0.47) * 2.0);

    body *= mix(1.0, mix(1.0, 0.10 + 2.10 * petal * petal, smoothstep(0.02, 0.20, gone) * (1.0 - 0.55 * gone)), free);

    float field = sheet * body * (1.0 - ragged) * (1.0 - ragged) * bounded * v.surface.z;

    if (field <= 1e-4) {

        return;

    }

    float stagnation = exp(-pow(r / (rim * 0.80), 2.0));

    AddStruckLayers(v, field, stagnation, r / reach, totalEmission, totalExtinction, weightedAlbedo);

    // White-hot where it leaves the ring, then yellow, then orange at the tips.
    vec3 tint = mix(mix(vec3(1.0, 0.90, 0.68), vec3(1.0, 0.76, 0.36), smoothstep(0.12, 0.42, gone)), vec3(1.0, 0.58, 0.22), smoothstep(0.40, 0.75, gone + (broad.a - 0.47) * 1.2));

    totalEmission = mix(totalEmission, tint * dot(totalEmission, vec3(0.3, 0.6, 0.1)) / dot(tint, vec3(0.3, 0.6, 0.1)), free * smoothstep(0.0, 0.10, gone));

}

// Flame running out over the ground from where the exhaust strikes it.
// Adds one leg of the way a flame takes, seen from beside the hull: how near a point is to it, and how far along the whole way that is.
void FlameLeg(vec2 at, vec2 from, vec2 to, float thickFrom, float thickTo, inout float run, inout float near, inout float ran) {

    vec2 leg = to - from;
    float size = max(length(leg), 1e-3);
    float along = clamp(dot(at - from, leg) / (size * size), 0.0, 1.0);
    float off = length(at - from - leg * along) / mix(thickFrom, thickTo, along);
    float share = exp(-off * off);

    near = max(near, share);
    ran += share * share * (run + size * along);
    run += size;

}

// Fire left as engines stop: pushed out of the bells until its push is spent, then carried over and back up round the hull.
void SampleAftFire(PlumeVolume v, vec3 localPos, float r, float h, float time, inout vec3 totalEmission, inout float totalExtinction, inout vec3 weightedAlbedo) {

    float rim = v.shape.z;
    float push = v.shape.y;
    float bells = v.surface.x;
    float seed = v.flow.z;

    vec2 side = localPos.xy / (r + rim * 0.2);
    vec4 broad = textureLod(cloudNoise, vec3(side * 0.55, h / rim * 0.14 + time * 0.30) + vec3(seed * 0.13, seed * 0.29, seed * 0.07), 0.0);

    // Eddies shake it off the smooth way, more the further it has come from the bells.
    vec2 at = vec2(r, h) + (broad.rb - 0.47) * rim * 1.1 * smoothstep(0.0, 0.8 * rim, abs(h) + max(r - rim, 0.0));

    vec2 mouth = vec2(bells * 0.6, -0.1 * rim);
    vec2 spent = vec2(min(bells + 0.22 * rim, 0.72 * rim), push);
    vec2 turned = vec2(1.24 * rim, push * 0.35);
    vec2 lip = vec2(1.10 * rim, -0.35 * rim);
    vec2 top = vec2(1.04 * rim, -v.shape.w);

    float run = 0.0;
    float near = 0.0;
    float ran = 0.0;
    float down = length(spent - mouth);
    float thin = max(bells * 0.6, 0.14 * rim);

    FlameLeg(at, mouth, spent, thin, 0.36 * rim, run, near, ran);

    float weights = near * near;
    float before = near;

    near = 0.0;
    FlameLeg(at, spent, turned, 0.36 * rim, 0.36 * rim, run, near, ran);
    weights += near * near;
    before = max(before, near);

    near = 0.0;
    FlameLeg(at, turned, lip, 0.36 * rim, 0.28 * rim, run, near, ran);
    weights += near * near;
    before = max(before, near);

    float climbs = run;

    near = 0.0;
    FlameLeg(at, lip, top, 0.28 * rim, 0.16 * rim, run, near, ran);
    weights += near * near;
    before = max(before, near);

    if (before < 0.004) {

        return;

    }

    float way = ran / max(weights, 1e-8);

    // The gas runs along that way, and so do the flames in it.
    vec4 fine = textureLod(cloudNoise, vec3(side * 1.7 + (broad.gb - 0.47) * 0.5, way / rim * 0.50 - time * 2.6) + vec3(seed * 0.31, seed * 0.17, seed * 0.11), 0.0);
    float crest = smoothstep(0.34, 0.60, fine.g * 0.60 + broad.a * 0.40);

    // Its front is still on the way at first, and once the engines are empty its foot follows; each tongue climbs as far as it gets.
    float front = v.shape.x * mix(0.75, 1.25, broad.g);
    float foot = down * 1.3 * smoothstep(0.12, 0.60, v.flow.w);
    float ragged = clamp(max(way - climbs, 0.0) / max((run - climbs) * mix(0.25, 1.0, smoothstep(0.34, 0.60, broad.g)), 0.1), 0.0, 1.0);
    float field = before * (1.0 - smoothstep(front - 0.8 * rim, front, way)) * smoothstep(foot - 0.7 * rim, foot + 0.1 * rim, way);

    field *= (0.14 + 1.75 * crest * crest) * pow(1.0 - ragged, 1.2) * v.surface.z;
    field *= 1.0 - smoothstep(1.8 * rim, 2.0 * rim, r);

    if (field <= 1e-4) {

        return;

    }

    AddStruckLayers(v, field, 0.0, 0.30, totalEmission, totalExtinction, weightedAlbedo);

    // Fuel burning slowly in air: yellow at its hottest, red where it dies, and clear, as smoke in it would shine white in the sun.
    const vec3 bright = vec3(0.3, 0.6, 0.1);
    vec3 flame = mix(vec3(1.0, 0.20, 0.03), vec3(1.0, 0.52, 0.14), smoothstep(0.10, 0.90, crest * (1.0 - 0.7 * ragged)));

    totalEmission = flame * (dot(totalEmission, bright) / dot(flame, bright));
    totalExtinction = 0.0;
    weightedAlbedo = vec3(0.0);

}

void SampleWallJet(
    PlumeVolume v,
    vec3 localPos,
    float r,
    float h,
    float time,
    out vec3 totalEmission,
    out float totalExtinction,
    out vec3 weightedAlbedo) {

    totalEmission = vec3(0.0);
    totalExtinction = 0.0;
    weightedAlbedo = vec3(0.0);

    float reach = max(v.originRadius.w, 1.0);
    float thickness = max(v.axisLength.w, 0.5);
    float coreR = max(v.shape.x, 0.5);
    float wallStrength = v.surface.z;

    float rim = v.shape.z;

    if (v.shape.w > 0.0) {

        SampleAftFire(v, localPos, r, h, time, totalEmission, totalExtinction, weightedAlbedo);

        return;

    }

    if (h < (rim > 0.0 ? -reach : -0.05 * thickness) || h > thickness * 1.25 || r > reach * 1.05 || wallStrength <= 1e-4) {

        return;

    }

    float rn = r / reach;

    if (rim > 0.0) {

        SampleShedSheet(v, localPos, r, h, time, totalEmission, totalExtinction, weightedAlbedo);

        return;

    }

    // Wall-jet flame stays compact, fierce, and broken into turbulent radial tongues rather than a flat glowing circle.
    float localThick = thickness * (0.24 + 0.66 * smoothstep(0.0, 0.90, rn));
    float hn = max(h, 0.0) / max(localThick, 0.1);
    float vertical = exp(-3.0 * hn * hn) * smoothstep(-0.04 * thickness, 0.10 * thickness, h);

    vec2 dirXY = r > 1e-3 ? localPos.xy / r : vec2(1.0, 0.0);
    float angle = atan(dirXY.y, dirXY.x);
    // Scrolls along one coordinate: scrolling along a direction that varies would shear the noise into grain as time goes on.
    vec4 nA = SpreadingNoise(localPos.xy / (r + coreR * 0.3) * 0.75, log(r / coreR + 0.35) * 0.9 - time * 0.9, h / max(localThick, 0.4) * 0.35, v.flow.z);
    vec3 noiseCoordB = vec3(cos(angle * 3.0) * 0.6 + rn * 1.4 - time * 1.3, sin(angle * 3.0) * 0.6 + rn * 1.4, h * 0.4);
    float nB = textureLod(cloudNoise, noiseCoordB * 0.45, 0.0).g;

    // Ragged outer edge: strong flame tongues break up the circle into organic radial jets.
    float raggedRn = rn + (nA.r - 0.5) * 0.42 + (nB - 0.5) * 0.25;
    float radialFade = pow(clamp(1.0 - raggedRn, 0.0, 1.0), 1.55);
    float stagnation = exp(-pow(r / max(coreR * 0.95, 0.5), 2.0));

    // Streaks fan out from the strike point at speed, and only their crests burn brightly.
    vec3 streakCoord = vec3(dirXY * 2.6, rn * 0.55 - time * 0.85) + vec3(v.flow.z * 0.23);
    float streak = textureLod(cloudNoise, streakCoord, 0.0).r;
    float tongues = smoothstep(0.34, 0.78, nA.r * 0.35 + nA.g * 0.20 + nB * 0.15 + streak * 0.40);

    float field = vertical * (stagnation * 0.80 + radialFade * (0.10 + 1.45 * tongues * tongues)) * wallStrength;

    AddStruckLayers(v, field, stagnation, rn, totalEmission, totalExtinction, weightedAlbedo);

}

// Cold gas out of a port: it thins as it widens, and only the ice in it shows.
void SampleGasJet(PlumeVolume v, vec3 localPos, float r, float x, float time, out float extinction, out vec3 albedoSum) {

    float back = v.originRadius.w / v.rightSpread.w;
    float away = sqrt(r * r + (x + back) * (x + back));
    float run = away - back;
    float across = r / (max(x + back, 1e-3) * v.rightSpread.w);

    // Most of it keeps to the middle, with a wide thin skirt that has no edge.
    float fan = 1.0 / (1.0 + 2.4 * across * across);

    fan *= fan * (1.0 - smoothstep(0.7, 1.6, across));

    vec4 streaks = textureLod(cloudNoise, vec3(localPos.xy / away * 0.9, run * 0.012 - time * 1.7) + v.flow.z, 0.0);
    float ends = smoothstep(v.shape.x * 0.55 - v.originRadius.w, v.shape.x * 1.3 + v.originRadius.w * 0.1, run) * (1.0 - smoothstep(0.45, 1.0, run / v.axisLength.w)) * exp(-2.0 * run / v.shape.y);

    extinction = v.surface.w * v.flow.x * (back * back) / (away * away) * fan * mix(0.6, 1.4, smoothstep(0.32, 0.64, streaks.g)) * ends;
    albedoSum = v.surface.rgb * extinction;

}

// Exhaust let go in thin air: it runs straight out from the bell and thins with the square of the way, until what air there is hems it in and sweeps it back.
void SampleFan(PlumeVolume v, vec3 localPos, float r, float x, float time, float filterSize, out vec3 emission, out float extinction, out vec3 albedoSum) {

    PlumeLayer layer = plumeLayers.items[v.layerRange.x];

    float exitR = v.edge.x;
    float wide = v.edge.y;
    vec3 way = vec3(localPos.xy, x + exitR * 0.9);
    float run = length(way);

    way /= run;

    float width = exitR + wide * (1.0 - exp(-v.edge.z * max(x, 0.0) / wide)) + 0.30 * max(x, 0.0);
    float across = r / width;
    float turned = acos(clamp(way.z, -1.0, 1.0)) / v.shocks.w;

    // Lobes stream out along the way the gas runs, finer ones within them, none finer than the samples lie apart.
    float texels = filterSize / run * float(textureSize(cloudNoise, 0).x);
    vec4 broad = textureLod(cloudNoise, way * 0.33 + vec3(0.0, 0.0, 0.02 * log(run / exitR) - time * 0.10) + v.flow.z * 0.37, clamp(log2(max(texels * 0.33, 1.0)), 0.0, 2.0));
    vec4 fine = textureLod(cloudNoise, way * 1.25 + vec3(0.0, 0.0, 0.16 * log(run / exitR) - time * 0.60) + v.flow.z * 0.71, clamp(log2(max(texels * 1.25, 1.0)), 0.0, 2.5));
    float streaks = mix(0.72, 1.28, smoothstep(0.30, 0.66, broad.g * 0.6 + fine.b * 0.4));

    // Simons' law for a nozzle's gas in vacuum.
    float spreadOut = pow(cos(clamp(turned, 0.0, 1.0) * 0.5 * PI), 9.0);

    // Hemmed in, the gas no longer thins, but piles up behind the shock along its edge.
    float hemmed = smoothstep(0.8, 3.0, run / wide);
    float ragged = across + (broad.r - 0.5) * 0.35 * hemmed;

    // Its edge is drawn no thinner than the samples lie apart.
    float blur = min(filterSize / width, 0.5);
    float thick = 0.17 + blur;
    float shell = (ragged - 0.80) / thick;
    float body = mix(spreadOut, (0.45 + 0.35 * exp(-shell * shell) * 0.17 / thick) * (0.7 + 0.6 * streaks * streaks - 0.3), hemmed);

    body *= streaks * (1.0 - smoothstep(0.55 - 0.3 * blur, 1.32, ragged));

    // The first gas out of the bell and the last.
    float begun = 1.0 - smoothstep(v.shape.x * 0.75, v.shape.x, run);
    float ended = v.shape.y > 0.0 ? smoothstep(v.shape.y * 0.8, v.shape.y * 1.15 + exitR, run) : 1.0;
    float along = x / v.axisLength.w;

    body *= begun * ended * exp(-3.0 * along * along) * (1.0 - smoothstep(0.7, 1.0, along)) * smoothstep(0.0, exitR * 0.35, x);

    float thin = 1.0 / (run * run) + 0.12 / (wide * wide);
    float near = exitR * exitR * thin;

    // It glows by what heat is left in it, and shows further out by the sun on its soot and ice.
    vec3 color = mix(layer.innerColorIntensity.rgb, layer.outerColorExtinction.rgb, smoothstep(0.55, 0.06, near));

    color = mix(color, layer.tailColorFalloff.rgb, smoothstep(0.08, 0.004, near));
    emission = color * (layer.innerColorIntensity.w * pow(near, 1.12) * body);
    extinction = v.surface.w * thin * body * smoothstep(exitR * 3.0, exitR * 26.0, run);
    albedoSum = v.surface.rgb * extinction;

}

void main() {

    PlumeVolume v = plumeVolumes.items[vVolumeIndex];

    // Exact camera ray through this full-resolution fragment.
    // A half-size target stands for every other pixel of the scene.
    vec2 pixel = pc.params.w > 1.5 ? floor(gl_FragCoord.xy) * 2.0 + 0.5 : gl_FragCoord.xy;
    vec2 uv = pixel * frame.viewport.zw;
    vec2 ndc = uv * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 rayDir = normalize(transpose(mat3(frame.view)) * view);
    vec3 rayOrigin = frame.cameraPosition.xyz;

    // Reverse-Z scene depth clamp for exact occlusion behind nozzles, skirts, hot-stage rings, tower, and terrain.
    float depth = texelFetch(sceneDepth, ivec2(pixel), 0).r;
    float sceneDistance = depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30;

    vec3 origin = v.originRadius.xyz;
    float r0 = v.originRadius.w;
    vec3 axis = v.axisLength.xyz;
    float len = v.axisLength.w;
    vec3 right = v.rightSpread.xyz;
    float spread = v.rightSpread.w;
    vec3 up = normalize(cross(axis, right));

    int scope = v.layerRange.z;
    vec2 heights = PlumeHeights(v);

    float tEnter;
    float tExit;

    // Seen from a frame that leans with the plume, its bounds stand straight.
    vec3 lean = PlumeLean(v, 1.0);
    vec3 leanOrigin = rayOrigin - lean * dot(rayOrigin - origin, axis);
    vec3 leanDir = rayDir - lean * dot(rayDir, axis);

    if (!IntersectFrustum(leanOrigin, leanDir, origin, axis, v.bounds.x, v.bounds.y, heights.x, heights.y, tEnter, tExit)) {

        discard;

    }

    tExit = min(tExit, sceneDistance);

    if (tExit <= tEnter + 1e-4) {

        discard;

    }

    if (scope == PlumeScopeContact && !ContactSpan(v, rayOrigin, rayDir, tEnter, tExit)) {

        discard;

    }

    int steps = max(v.layerRange.w, 6);
    float span = tExit - tEnter;

    bool sheet = scope == PlumeScopeWallJet || scope == PlumeScopeContact;

    // A wall jet takes steps of one length, so a ray that only clips it takes fewer.
    if (scope == PlumeScopeWallJet) {

        steps = max(int(ceil(float(steps) * min(span / (2.0 * v.bounds.x), 1.0))), 5);

    }

    // Throat-clustered adaptive stepping: concentrates samples near the narrow nozzle exit and shock boundary
    // while lengthening smoothly in the diffuse far tail, eliminating near-nozzle grain at zero extra GPU cost.
    float xStart = dot(rayOrigin + rayDir * tEnter - origin, axis);
    float xEnd = dot(rayOrigin + rayDir * tExit - origin, axis);
    bool nearStart = xStart <= xEnd;
    float clusterBias = sheet ? 0.0 : clamp(abs(xEnd - xStart) / max(r0 * 5.0, 1.0) * 0.32, 0.0, 0.68);

    // Per-pixel dither breaks up march slicing; offset per volume, or overlapping jets would all err the same way and add up to grain.
    float jitter = fract(FrameDither(gl_FragCoord.xy) + v.flow.z * 0.618034);
    float time = pc.params.y;

    // Only pay atmosphere LUT lookups when at least one layer in this volume scatters/absorbs light (e.g. RP-1 soot).
    bool hasExtinction = v.hullRange.w != 0;
    vec3 sunLight = vec3(0.0);
    vec3 skyLight = vec3(0.0);
    float phase = 0.0;

    if (hasExtinction) {

        vec3 sunDir = frame.sunDirection.xyz;
        float cosTheta = dot(rayDir, sunDir);

        sunLight = SunIlluminanceAt(origin);
        skyLight = (AmbientIrradiance(origin, vec3(0.0, 1.0, 0.0)) + AmbientIrradiance(origin, vec3(0.0, -1.0, 0.0))) / (4.0 * PI);
        phase = PlumePhaseHG(cosTheta, 0.35);

        // A jet is small enough for the hull's shadow to cover it whole. Its ice sends most of the light straight on, so it is brightest against the sun.
        if (scope == PlumeScopeJet) {

            phase = mix(PlumePhaseHG(cosTheta, 0.1), PlumePhaseHG(cosTheta, 0.78), 0.4);
            sunLight *= PlumeSunShadow(rayOrigin + rayDir * mix(tEnter, tExit, 0.35)) * PI;

        } else if (scope == PlumeScopeFan) {

            // Kilometres long, its far end may lie in the world's shadow already.
            sunLight = SunIlluminanceAt(rayOrigin + rayDir * mix(tEnter, tExit, 0.5)) * PI;

        }

    }

    float pixelAngle = 2.0 * pc.params.w / (abs(frame.projection[1][1]) * frame.viewport.y);

    vec3 radiance = vec3(0.0);
    float transmittance = 1.0;
    float weightedDist = 0.0;
    float distWeight = 0.0;

    // Light in a bell gets out by its mouth alone, whatever the shape of the metal round it.
    float mouth = 0.0;

    if (scope == PlumeScopeEngine) {

        float ahead = dot(rayOrigin - origin, axis);
        float slope = dot(rayDir, axis);

        if (ahead > 0.0 && slope < -1e-4) {

            vec3 crossing = rayOrigin - rayDir * (ahead / slope) - origin;

            mouth = 1.0 - smoothstep(0.86, 0.95, length(crossing) / r0);

        }

    }

    float mergeStart = v.shape.x;
    float mergeEnd = max(v.shape.y, mergeStart + 0.1);
    float strikeDist = v.strike.w;
    vec3 strikeNormal = v.strike.xyz;
    vec3 strikePoint = origin + axis * strikeDist;

    bool rivalled = v.rival.y >= 0.0;
    float unturned = 1.0;
    float hullsFrom = -1e30;

    // A fan is so thin that the shadow of what stands in it is all that shows.
    if (!sheet && scope != PlumeScopeFan) {

        FindNearHulls(v, rayOrigin, rayDir, tEnter, tExit);

    }

    if (scope == PlumeScopeContact) {

        radiance = MarchContact(v, rayOrigin, rayDir, tEnter, tExit, sceneDistance, steps, jitter, time, weightedDist, distWeight);
        steps = 0;

    }

    // Steps of equal angle seen from the bell suit gas that thins with the square of its way.
    vec3 fanOffset = origin - axis * (0.9 * v.edge.x) - rayOrigin;
    float fanNearest = dot(fanOffset, rayDir);
    float fanX = clamp(dot(rayOrigin + rayDir * clamp(fanNearest, tEnter, tExit) - origin, axis), 0.0, len);
    float fanWidth = v.edge.x + v.edge.y * (1.0 - exp(-v.edge.z * fanX / max(v.edge.y, 1e-3))) + 0.30 * fanX;

    // Never so close about the middle that the edge of the fan goes short of samples.
    float fanMiss = max(sqrt(max(dot(fanOffset, fanOffset) - fanNearest * fanNearest, 0.0)), max(0.6 * v.edge.x, 0.3 * fanWidth));
    float fanFrom = atan((tEnter - fanNearest) / fanMiss);
    float fanTo = atan((tExit - fanNearest) / fanMiss);

    for (int i = 0; i < steps && transmittance > 0.008; i++) {

        float u0 = float(i) / float(steps);
        float u1 = float(i + 1) / float(steps);
        float s0 = nearStart ? mix(u0, u0 * u0, clusterBias) : (1.0 - mix(1.0 - u0, (1.0 - u0) * (1.0 - u0), clusterBias));
        float s1 = nearStart ? mix(u1, u1 * u1, clusterBias) : (1.0 - mix(1.0 - u1, (1.0 - u1) * (1.0 - u1), clusterBias));
        float t = tEnter + mix(s0, s1, jitter) * span;
        float dt = max((s1 - s0) * span, 1e-4);

        if (scope == PlumeScopeFan) {

            float turn = tan(mix(fanFrom, fanTo, mix(u0, u1, jitter)));

            t = clamp(fanNearest + fanMiss * turn, tEnter, tExit);
            dt = fanMiss * (1.0 + turn * turn) * (fanTo - fanFrom) / float(steps);

        }

        float filterSize = max(t * pixelAngle, dt * 0.5);
        vec3 p = rayOrigin + rayDir * t;
        vec3 rel = p - origin;

        float x = dot(rel, axis);

        // Blown aside, and the slow gas at its edge more than the middle.
        if (x > 0.0 && dot(v.bend.xyz, v.bend.xyz) > 0.0) {

            vec3 blown = v.bend.xyz * PlumeDrift(x, v.bend.w);

            rel -= blown;

            vec3 aside = rel - axis * x;
            float share = v.edge.y + 0.07 * x;

            rel -= blown * 0.45 * min(dot(aside, aside) / (share * share), 1.4);

        }

        vec3 localPos = vec3(dot(rel, right), dot(rel, up), x);
        float r = length(localPos.xy);

        vec3 emission = vec3(0.0);
        float extinction = 0.0;
        vec3 albedoSum = vec3(0.0);

        if (scope == PlumeScopeWallJet) {

            SampleWallJet(v, localPos, r, x, time, emission, extinction, albedoSum);

        } else if (scope == PlumeScopeJet) {

            SampleGasJet(v, localPos, r, x, time, extinction, albedoSum);

        } else {

            // Ground strike clipping & compression brightening right above the pad.
            float groundWindow = 1.0;
            float compressionBoost = 1.0;

            if (strikeDist > 0.0) {

                float hAbove = dot(p - strikePoint, strikeNormal);

                if (hAbove < -0.15) {

                    continue;

                }

                groundWindow = smoothstep(-0.15, 0.35, hAbove);
                compressionBoost = 1.0 + 0.55 * exp(-max(hAbove, 0.0) / max(r0 * 0.65, 0.5));

            }

            // Mesh-derived vessel hull & aero-surface SDF interaction:
            // blocks penetration into stages/flaps/fins, deflects volumetric flow tangentially around curved domes & ogives,
            // and wraps an anti-aliased stagnation & slipstream collar strictly across exhaust-contact surfaces.
            float hullWindow = PlumeWake(v, p);

            if (rivalled) {

                // It changes so slowly along a ray that every other step can go by the one before.
                if ((i & 1) == 0) {

                    unturned = PlumeShare(plumeVolumes.currents[int(v.rival.x)], plumeVolumes.currents[int(v.rival.y)], p, v.rival.z);

                }

                hullWindow *= unturned;

                // Turned aside before it got here.
                if (hullWindow < 0.002) {

                    continue;

                }

            }

            vec3 hullFlare = vec3(0.0);
            vec3 sampleLocalPos = localPos;
            float sampleR = r;

            if (t > max(nearHullSpan.x, hullsFrom) && t < nearHullSpan.y) {

                ivec2 nearestHulls;
                float clearance = NearestHull(v, p, nearestHulls);
                int nearestHull = nearestHulls.x;

                // No hull can come within reach before the ray has covered the distance to it.
                hullsFrom = t + clearance - nearHullBand;

                if (clearance < 0.0) {

                    continue;

                }

                float wrapThick = plumeHulls.items[nearestHull].meta.y;
                float effThick = max(wrapThick, dt * 1.35);
                float deflectBand = max(wrapThick * 2.4, r0 * 0.55);

                hullWindow *= smoothstep(0.0, max(r0 * 0.12, 0.09), clearance);

                if (clearance < deflectBand && x > 0.20) {

                    vec3 n = HullGradient(p, nearestHulls, 0.10);
                    float cosImpact = dot(n, -axis);
                    float rawFacing = clamp(cosImpact, 0.0, 1.0);
                    float facing = rawFacing * rawFacing * smoothstep(0.14, 0.62, rawFacing);
                    float grazing = (1.0 - abs(cosImpact)) * smoothstep(-0.18, 0.22, cosImpact);

                    // Potential-flow tangential deflection: smoothly bends nearby exhaust flow around curved domes, ogives, and flaps.
                    float deflectWeight = exp(-clearance / max(deflectBand * 0.42, 0.35)) * smoothstep(0.20, 0.90, x);
                    vec3 radialNormal = n - axis * dot(n, axis);
                    vec3 flowShift = radialNormal * (deflectWeight * min(wrapThick * 1.15, 1.4));

                    sampleLocalPos = vec3(localPos.x - dot(flowShift, right), localPos.y - dot(flowShift, up), x);
                    sampleR = length(sampleLocalPos.xy);

                    // Glow where the gas is stopped or slides past. None in thin air: steps are metres long there and would swell it into a halo.
                    float wrapFactor = (facing + grazing * grazing * 0.34 * exp(-x / max(r0 * 14.0, 24.0))) * (1.0 - smoothstep(0.35, 0.75, v.flow.y));

                    if (wrapFactor > 0.004 && clearance < effThick * 1.65) {

                        float proximity = exp(-pow(clearance / max(effThick * 0.58, 0.22), 2.0));
                        float jetRadius = r0 + x * max(spread * 0.62, 0.08);
                        float radialWrap = exp(-pow(r / max(jetRadius * 1.45, 0.5), 2.0));
                        float axialDilution = (r0 * r0) / max(jetRadius * jetRadius, 0.25) * exp(-x / max(r0 * 40.0, 60.0)) * smoothstep(0.2, 0.2 + r0 * 0.4, x);
                        float energyNorm = min(wrapThick / effThick, 1.0);

                        // Streaks torn along the flow.
                        vec4 flareNoise = textureLod(cloudNoise, vec3(localPos.xy * 0.24, x * 0.07 - time * 1.1) + v.flow.z * 0.17, 0.0);
                        float streaks = 0.45 + 1.35 * smoothstep(0.36, 0.60, flareNoise.g * 0.6 + flareNoise.b * 0.4);
                        float flareStrength = proximity * wrapFactor * radialWrap * axialDilution * energyNorm * streaks * v.flow.x;

                        const vec3 flareEdge = vec3(1.0, 0.52, 0.18);
                        float struck = proximity * rawFacing;

                        // Orange where gas only slides past, through gold to white where it is stopped.
                        vec3 flareTint = mix(mix(flareEdge, vec3(1.0, 0.70, 0.36), smoothstep(0.08, 0.45, struck)), vec3(1.0, 0.94, 0.90), smoothstep(0.45, 0.95, struck));

                        hullFlare = flareTint * (flareStrength * 2.3e5 * plumeHulls.items[nearestHull].meta.x);

                    }

                }

            }

            // Smooth, seamless handoff between Tier 1 per-nozzle jets and Tier 2 merged column (zero hard shelf/cutoff).
            if (scope == PlumeScopeFan) {

                SampleFan(v, sampleLocalPos, sampleR, x, time, filterSize, emission, extinction, albedoSum);

            } else if (v.layerRange.y > 0) {

                float coreMergeWeight = 1.0;
                float sheathMergeWeight = 1.0;
                float left = 1.0;

                if (scope == PlumeScopeEngine) {

                    coreMergeWeight = 1.0 - v.bounds.w * smoothstep(0.0, mergeEnd * 2.1, x);

                } else {

                    // Nothing joins the jets right behind the bells: the column grows in between them as they widen.
                    if (v.hullRange.z > 1) {

                        // Too far off to tell the jets apart it starts at the bells.
                        coreMergeWeight = max(smoothstep(0.0, mergeEnd * 1.6, x), v.bounds.w);
                        sheathMergeWeight = max(smoothstep(0.0, mergeEnd * 2.0, x), v.bounds.w);

                    }

                    // Big eddies push the tail from side to side.
                    float reach = v.originRadius.w * 4.6;
                    vec2 sway = sin(vec2(x / reach - time * 7.0, x / reach * 1.27 - time * 6.1 + 2.0) + v.flow.z) + 0.6 * sin(vec2(x / reach * 2.7 - time * 15.0, x / reach * 2.3 - time * 13.0) + v.flow.z * 1.7);

                    sampleLocalPos.xy += sway * v.originRadius.w * 0.16 * smoothstep(0.25, 1.0, x / v.axisLength.w) * (1.0 - v.flow.y);
                    sampleR = RoundedRadius(v, sampleLocalPos.xy, x);
                    left = GapsLeft(v, sampleLocalPos.xy, x);

                }

                SampleJetLayers(v, sampleLocalPos, sampleR, x, time, coreMergeWeight * left, sheathMergeWeight * left, filterSize, emission, extinction, albedoSum);

            }

            if (mouth > 0.0 && x < 0.0) {

                emission += SampleBellInterior(v, r, x) * mouth;

            }

            emission = (emission * compressionBoost + hullFlare) * (groundWindow * hullWindow);
            extinction *= groundWindow * hullWindow;
            albedoSum *= groundWindow * hullWindow;

        }

        // Soft depth feather right before opaque geometry prevents hard intersecting edges.
        float depthMargin = min(r0 * 0.25, 0.45);
        float softDepth = smoothstep(0.0, max(depthMargin, 0.05), sceneDistance - t);

        emission *= softDepth;
        extinction *= softDepth;

        // Soot scattering (only paid when extinction > 0, e.g. RP-1 gas generator plumes).
        vec3 inScatter = vec3(0.0);

        if (extinction > 1e-5) {

            vec3 albedo = albedoSum / extinction;

            inScatter = albedo * (sunLight * phase * 0.65 + skyLight) * extinction;

        }

        vec3 stepLight = (emission + inScatter) * dt;
        float stepTrans = exp(-extinction * dt);

        if (extinction > 1e-4) {

            stepLight = (emission + inScatter) * ((1.0 - stepTrans) / extinction);

        }

        radiance += transmittance * stepLight;

        float weight = transmittance * (1.0 - stepTrans + min(dot(stepLight, vec3(0.2126, 0.7152, 0.0722)) * frame.exposure.x, 1.0));

        weightedDist += weight * t;
        distWeight += weight;
        transmittance *= stepTrans;

    }

    if (distWeight <= 1e-6 && transmittance > 0.999) {

        discard;

    }

    // Apply atmospheric aerial perspective at the plume's effective mean distance so distant launches sit naturally in haze.
    float meanDist = distWeight > 1e-6 ? weightedDist / distWeight : 0.5 * (tEnter + tExit);
    vec3 meanPos = rayOrigin + rayDir * meanDist;
    vec3 shaded = ApplyAerialPerspective(radiance, meanPos, pixel, 1.0 - transmittance);

    // Haze and jets can hang far beyond the clouds, which are drawn before them.
    if (scope == PlumeScopeFan || scope == PlumeScopeJet) {

        float shows = CloudClear(pixel, meanDist);

        shaded *= shows;
        transmittance = mix(1.0, transmittance, shows);

    }

    vec3 exposed = min(shaded * frame.exposure.x, vec3(64000.0));

    // Discard invisible outer frustum fragments (low threshold so faint vacuum wisps dissolve smoothly into black space).
    if (max(exposed.r, max(exposed.g, exposed.b)) < 2.0e-4 && transmittance > 0.998) {

        discard;

    }

    // Premultiplied: rgb = scene * alpha + rgb. Fire lets nearly all the scene through, so what glows takes a few percent more, by which anti-aliasing and motion blur tell it from the scene.
    float glow = dot(exposed, vec3(0.2126, 0.7152, 0.0722));

    // A fan hides nothing. Only its bright part by the bell moves with it, or motion blur would smear that along with the sky; stars show through the rest.
    if (scope == PlumeScopeFan) {

        outColor = vec4(exposed, 1.0 - 0.04 * glow / (glow + 0.05));

        return;

    }

    outColor = vec4(exposed, max(transmittance, 0.02) * (1.0 - 0.04 * glow / (glow + 0.05)));

}
