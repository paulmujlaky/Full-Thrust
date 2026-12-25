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

// Intense combustion glow inside the engine bell cavity (x < 0 up to the exit lip), naturally occluded from the side
// by the nozzle mesh's depth buffer and clearly visible when viewing the bell from below or obliquely.
void SampleBellInterior(PlumeVolume v, float r, float x, out vec3 emission) {

    emission = vec3(0.0);

    float exitR = v.originRadius.w;
    float bellDepth = exitR * 1.08;

    if (x < -bellDepth || x > exitR * 0.28) {

        return;

    }

    // Converging bell profile from exitR at x = 0 toward throat radius ~0.32 * exitR deep inside the bell.
    float u = clamp((x + bellDepth) / bellDepth, 0.0, 1.0);
    float bellR = exitR * mix(0.32, 0.90, pow(u, 0.72));
    float rn = r / max(bellR, 0.04);

    if (rn > 1.05) {

        return;

    }

    // Brightest deep inside the bell near the throat, tapering smoothly across the exit lip into the external jet.
    float axial = smoothstep(-bellDepth, -bellDepth * 0.65, x) * (1.0 - smoothstep(-exitR * 0.05, exitR * 0.28, x));
    float radial = exp(-pow(rn * 1.15, 2.4));

    // Luminous inner wall reflection ring highlights the glowing bell interior.
    float wallGlow = exp(-pow((rn - 0.78) * 4.5, 2.0)) * 0.55 * (1.0 - smoothstep(0.0, exitR * 0.18, x));

    vec3 throatTint = mix(v.surface.xyz, vec3(1.0, 0.94, 0.96), 0.55);

    // Stay brightly illuminated inside the bell even in clean vacuum burns where the external plume is faint.
    float bellRadiance = 3.2e5 * v.flow.x / max(pow(exitR, 0.55), 0.35);

    emission = throatTint * (bellRadiance * (radial + wallGlow) * axial);

}

// How many shock cells lie between the bell and a distance down a jet, each a tenth shorter than the last as the edge eats into the core.
float ShockCells(float x, float spacing) {

    return -9.491 * log(max(1.0 - 0.1 * x / spacing, 0.01));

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
    float cells = ShockCells(x, spacing);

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

        if (x < 0.0 || x > layerLen) {

            continue;

        }

        // Apply dynamic Engine <-> Cluster handoff weight early so faded layers skip all 3D noise fetches.
        float handoff = (kind == LayerKindTransient || kind == LayerKindVacuumFan)
            ? 1.0
            : (kind == LayerKindSheath ? sheathMergeWeight : coreMergeWeight);

        if (handoff < 0.004) {

            continue;

        }

        float t = clamp(x / layerLen, 0.0, 1.0);

        if (t > 0.995) {

            continue;

        }

        // Physical finite-angle exit expansion (Prandtl-Meyer turning angle):
        // Sea-level jet stays smooth and monotonic (no peanut waist pinch on merged clusters);
        // as ambient pressure falls, EVERY layer widens directly from its own spread along a smooth curved bell.
        float seaLevelWidth = exitR * (1.0 + 0.52 * (1.0 - exp(-t * 2.0))) * (1.0 - 0.12 * smoothstep(0.60, 1.0, t));

        if (scope == PlumeScopeEngine) {

            float machPinch = 1.0 - 0.10 * cos(cells * 6.28318) * exp(-t * 2.6) * (1.0 - thinning) * mismatch;
            seaLevelWidth *= machPinch;

        }

        float exitSlope = max(spread * mix(1.05, 1.70, thinning), 0.04);
        float maxExpand = spread * layerLen * mix(0.60, 0.86, thinning);
        float smoothBell = maxExpand * (1.0 - exp(-x * exitSlope / max(maxExpand, 0.25)));
        float tailTaper = 1.0 - 0.24 * smoothstep(0.58, 1.0, t) * (1.0 - 0.70 * thinning);
        float highAltWidth = (exitR + smoothBell) * tailTaper;

        float radius = mix(seaLevelWidth, highAltWidth, smoothstep(0.05, 0.45, thinning));
        float rn = r / max(radius, 0.05);

        // Every layer has faded out by here, and the volume's bounds end here.
        if (rn > 1.50 && kind != LayerKindVacuumFan) {

            continue;

        }

        float mixing = smoothstep(turbStart, min(turbStart + 0.28, 1.0), t);
        float eddy = 0.5;
        float wisp = 0.5;
        float filament = 0.5;

        // Evaluate turbulence: 1 fast fetch for smooth VacuumFan / Engine jets, 3-octave domain warp for dense turbulent Cluster plumes.
        if (noiseAmp > 0.04 && kind != LayerKindDiamonds) {

            float noiseScale = max(radius * 0.88 / max(noiseFreq, 0.1), 0.22);

            if (scope == PlumeScopeEngine || kind == LayerKindVacuumFan) {

                float invS = 1.0 / noiseScale;
                float lod = clamp(log2(max(filterSize * invS * 0.25 * 16.0, 1.0)), 0.0, 3.0);
                float advectedX = max(localPos.z, 0.0) * 0.36 * invS - time * scrollSpeed * 0.28;
                vec3 coordA = vec3(localPos.xy * invS, advectedX) * 0.26 + vec3(seed * 0.13, seed * 0.29, seed * 0.07);
                vec4 nA = textureLod(cloudNoise, coordA, lod);

                eddy = nA.r;
                wisp = smoothstep(0.18, 0.85, nA.g);
                filament = smoothstep(0.22, 0.84, nA.b);

            } else {

                // Eddies roll up into larger ones on the way down.
                vec3 turb = FlowTurbulence(localPos, noiseScale * (1.0 + 1.3 * t), scrollSpeed, time, seed + float(i) * 7.3, filterSize);

                eddy = turb.x;
                wisp = turb.y;
                filament = turb.z;

            }

        }

        // Smooth start right at the nozzle lip so the jet never clips abruptly in front of the bell.
        float lipFade = smoothstep(0.0, max(exitR * 0.18, 0.06), x);
        float edgeOnset = smoothstep(0.05, 0.26, t);

        // The tail breaks up into tongues of unequal length instead of ending on a plane.
        float tongue = clamp(t + (0.5 - eddy) * mix(0.30, 0.85, t) * edgeOnset, 0.0, 1.0);
        float axial = pow(1.0 - tongue, axialFalloff) * (1.0 - t * t) * lipFade;
        float dilution = (exitR * exitR) / max(radius * radius, 1e-4);

        // Outer turbulent displacement + Kelvin-Helmholtz boundary waves stay laminar right at the nozzle lip
        // (eliminating near-exit sparkle) and ramp smoothly into dynamic rolling fire downstream.
        float khRipple = sin(angle * 3.0 + x / max(exitR * 1.4, 0.35) - time * scrollSpeed * 0.9 + seed) * 0.08 * mixing;
        float edgeDisplace = ((eddy - 0.5) * 0.90 + (wisp - 0.5) * 0.40 + khRipple) * noiseAmp * edgeOnset;
        float radialDisplaced = max(rn + edgeDisplace, 0.0);

        // Each layer fades by its own curved bell; fading by the volume's straight cone drew that cone in the sky.
        float window = 1.0 - smoothstep(1.0, 1.5, max(rn, radialDisplaced));
        float density = 0.0;
        vec3 color = mix(layer.innerColorIntensity.rgb, layer.outerColorExtinction.rgb, smoothstep(0.14, 0.84, rn));

        color = mix(color, layer.tailColorFalloff.rgb, smoothstep(0.42, 0.95, t));

        if (kind == LayerKindDiamonds) {

            // Physically inspired Prandtl-Meyer shock diamond chain:
            // Narrow tapered V-shock cone + crisp bright Mach disk knot at each cell focus.
            float cell = cells;

            if (cell > diamondCount + 1.5) {

                continue;

            }

            float phase = fract(cell);
            float cellIndex = floor(cell);
            float cellDecay = exp(-cellIndex / max(diamondCount * 0.45, 0.8)) * (1.0 - smoothstep(diamondCount * 0.7, diamondCount + 1.0, cell));

            // Subtle high-frequency combustion shimmer gives Mach diamonds a living flicker.
            float shimmer = 0.92 + 0.08 * sin(time * 58.0 + cellIndex * 2.1 + seed);

            // Diamond pinch: widest between nodes, focusing tightly onto the Mach disk at phase = 0.5.
            float pinch = abs(phase - 0.5) * 2.0;
            float diamondRadius = mix(0.26, 0.86, pinch);
            float diskAxial = exp(-pow((phase - 0.5) * diamondSharp * 2.15, 2.0));
            float diskRadial = exp(-pow(rn / max(0.35, 0.05), radialPow));

            // Oblique shock cone walls forming the iconic crisp X/V diamond silhouette of a Raptor 3 plume.
            float wallDist = abs(rn - diamondRadius * 0.76);
            float shockWall = exp(-pow(wallDist * diamondSharp * 2.25, 2.0)) * (0.35 + 0.65 * (1.0 - pinch));

            float diamondPattern = (diskAxial * diskRadial * 1.45 + shockWall * 0.54) * cellDecay * smoothstep(0.06, 0.32, cell) * shimmer;

            // Subtle white-hot Mach node center fading to violet/blue shock walls.
            color = mix(layer.outerColorExtinction.rgb, layer.innerColorIntensity.rgb, clamp(diskAxial * diskRadial * 1.3, 0.0, 1.0));
            density = diamondPattern * mismatch * axial;

        } else if (kind == LayerKindVacuumFan) {

            // Unified curved Prandtl-Meyer high-altitude & vacuum expansion plume:
            // Starts smoothly right at the nozzle exit plane and dissolves into space with a pure Gaussian radial
            // profile and deep exponential axial tail — never a hard outer shell, balloon, or tangible edge.
            float fanExitSlope = max(spread * mix(1.10, 1.65, thinning), 0.12);
            float fanMaxExpand = spread * layerLen * mix(0.60, 0.82, thinning);
            float shellR = exitR + fanMaxExpand * (1.0 - exp(-x * fanExitSlope / max(fanMaxExpand, 0.30)));
            float shellRn = r / max(shellR, 0.12);

            if (shellRn > 1.60) {

                continue;

            }

            // Towards vacuum the gas has no rim at all: every fade reaches zero with zero slope, so nothing draws an outline.
            float vacuum = smoothstep(0.50, 0.90, thinning);
            float rimless = clamp(1.0 - shellRn * shellRn / 2.56, 0.0, 1.0);

            window = mix(1.0 - smoothstep(1.0, 1.60, shellRn), rimless * rimless * rimless, vacuum);

            // Soft upper-atmosphere barrel-shock glow (completely vanishes in deep vacuum so no tangible outer shell forms).
            float barrelOnset = smoothstep(0.0, max(exitR * 2.5, 1.5), x);
            float airRim = 1.0 - smoothstep(0.42, 0.86, thinning);
            float barrelShock = exp(-pow((shellRn - 0.68) / 0.32, 2.0)) * (0.28 + 0.32 * hollow) * barrelOnset * airRim;

            // Pure wide-tail Gaussian radial falloff dissolves seamlessly into black space with zero hard edge.
            float radialGauss = exp(-shellRn * shellRn * mix(2.70, 1.40, vacuum));
            float interior = radialGauss * mix(0.84, 0.64, hollow);

            // Physical 2D flux dilution + deep exponential tail so the far end melts imperceptibly into vacuum.
            float areaDilution = pow(exitR / max(shellR, exitR), 1.65);
            float zEff = x + exitR * mix(0.90, 1.60, vacuum);
            float R = length(vec2(r, zEff));
            float cosTheta = clamp(zEff / max(R, 1e-4), 0.0, 1.0);
            float angular = pow(cosTheta, mix(2.4, 5.0, vacuum));
            float distNorm = R / max(layerLen, 1.0);
            float expFade = exp(-pow(distNorm * 2.45, 1.75));
            float endFade = pow(clamp(1.0 - distNorm / 0.96, 0.0, 1.0), 2.5);
            float smoothStart = smoothstep(0.0, max(exitR * mix(0.14, 1.10, vacuum), 0.08), x);

            float canopy = (barrelShock * 0.72 + interior) * areaDilution * angular * expFade * endFade * smoothStart * (0.86 + 0.28 * wisp);

            color = mix(layer.innerColorIntensity.rgb, layer.outerColorExtinction.rgb, smoothstep(0.15, 0.95, shellRn) * (1.0 - 0.65 * vacuum));
            color = mix(color, layer.tailColorFalloff.rgb, smoothstep(0.28, 0.92, t) * (1.0 - 0.45 * vacuum));
            density = canopy;

        } else if (kind == LayerKindSheath) {

            // Turbulent afterburning tail mantle: ramps in downstream where ambient air mixes with unburned fuel,
            // preserving clean blue/pink methalox chemistry in the upper/mid plume and adding fiery orange licks at the tail.
            float coreFill = exp(-pow(radialDisplaced * 1.15, radialPow));
            float shellRing = exp(-pow((radialDisplaced - 0.54) * 2.3, 2.0));
            float radialProfile = mix(coreFill, shellRing * 1.18 + coreFill * 0.35, hollow);

            float sheathOnset = smoothstep(turbStart * 0.50, min(turbStart + 0.34, 0.92), t);
            float flameStructure = pow(clamp(wisp * 0.45 + filament * 0.45 + eddy * 0.25, 0.0, 1.0), 1.45);
            float licks = (0.20 + 2.25 * flameStructure) * sheathOnset;

            // Strong colour temperature modulation between bright orange-amber streaks and deep ember troughs.
            color = mix(layer.tailColorFalloff.rgb, color, clamp(0.30 + 0.95 * flameStructure, 0.0, 1.0));
            color = mix(color, layer.innerColorIntensity.rgb, pow(filament, 1.8) * 0.45);
            density = radialProfile * pow(dilution, 0.48) * axial * licks;

        } else if (kind == LayerKindSoot) {

            // RP-1 incandescent soot column or dark fuel-rich gas-generator turbine exhaust.
            float coreFill = exp(-pow(radialDisplaced * 1.12, radialPow));
            float shellRing = exp(-pow((radialDisplaced - 0.70) * 2.7, 2.0));
            float radialProfile = mix(coreFill, shellRing, hollow);
            float billow = mix(0.88 + 0.24 * filament, 0.45 + 1.35 * (eddy * 0.45 + wisp * 0.30 + filament * 0.35), mixing);

            // Subtle macro shock pulsing inside the bright soot column.
            float pulse = 1.0;

            if (hollow < 0.25 && diamondSharp > 0.5 && diamondCount > 0.5) {

                float cell = x / max(spacing * 1.2, 0.3);
                float node = exp(-pow((fract(cell) - 0.5) * diamondSharp * 2.2, 2.0)) * exp(-cell / max(diamondCount, 1.0));

                pulse += 0.35 * node * mismatch * (1.0 - thinning);

            }

            color = mix(color, layer.innerColorIntensity.rgb, filament * 0.25 * mixing);
            density = radialProfile * pow(dilution, 0.56) * axial * billow * pulse;

        } else if (kind == LayerKindTransient) {

            // Startup ignition fireball / TEA-TEB green flash: rapid turbulent puff right outside the bell.
            float puffProfile = exp(-pow(radialDisplaced * 1.1, radialPow)) * smoothstep(0.0, max(exitR * 0.15, 0.05), x);
            float chaos = 0.40 + 1.35 * (eddy * 0.45 + wisp * 0.30 + filament * 0.35);

            density = puffProfile * pow(dilution, 0.45) * axial * chaos;

        } else {

            // LayerKindCore: blazing inner nozzle jet or Super Heavy's collective braided mega-plume core.
            // Radial power softens naturally as ambient pressure drops so mid-altitude plumes broaden instead of staying a hard pencil.
            float effRadialPow = mix(radialPow, 1.70, smoothstep(0.10, 0.52, thinning));
            float radialProfile = exp(-pow(radialDisplaced * mix(1.22, 1.02, thinning), effRadialPow));

            // Longitudinal engine streamlines + rolling turbulent pockets keep the core richly textured instead of flat white.
            float streakMod = mix(0.40 + 1.15 * filament, 0.22 + 1.65 * (wisp * 0.35 + filament * 0.65), mixing);

            // The shock diamonds a whole cluster shares: a white-hot arrowhead pointing upstream that widens to a flat Mach disk, its glow trailing off behind.
            float shockBoost = 1.0;

            if (scope == PlumeScopeCluster && diamondCount > 0.5) {

                float cell = cells;
                float phase = fract(cell);
                float cellFade = exp(-cell / max(diamondCount * 0.45, 1.0));
                float along = (phase - 0.28) / 0.34;
                float halfWidth = mix(0.05, 0.60, clamp(along, 0.0, 1.0));
                float head = smoothstep(0.0, 0.55, along) * (1.0 - smoothstep(0.92, 1.24, along)) * (1.0 - smoothstep(0.35, 1.35, rn / halfWidth));
                float trail = step(1.0, along) * exp(-(along - 1.0) * 2.2) * exp(-pow(rn / 0.48, 2.0));
                float diamond = max(head, trail * 0.45) * cellFade * mismatch * (1.0 - thinning * 0.85);

                shockBoost = 1.0 + diamondSharp * 3.5 * diamond;
                color = mix(color, vec3(1.0, 0.95, 0.98), clamp(diamond * 1.4, 0.0, 0.92));

            }

            // Keep hot core tint faithful to the propellant chemistry (blue-pink white for Methalox, warm gold-white for RP-1).
            float coreWhite = exp(-rn * rn * 4.8) * exp(-t * 2.8) * (0.45 + 0.55 * filament);

            color = mix(color, mix(layer.innerColorIntensity.rgb, vec3(1.0), 0.28), coreWhite * 0.45);
            density = radialProfile * pow(dilution, 0.48) * axial * streakMod * shockBoost;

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

}

// Adds up what a stopped exhaust emits and absorbs where its flame field has the given strength.
void AddStruckLayers(PlumeVolume v, float field, float stagnation, float rn, inout vec3 totalEmission, inout float totalExtinction, inout vec3 weightedAlbedo) {

    for (int i = 0; i < v.layerRange.y; i++) {

        PlumeLayer layer = plumeLayers.items[v.layerRange.x + i];
        vec3 col = mix(layer.innerColorIntensity.rgb, layer.outerColorExtinction.rgb, smoothstep(0.06, 0.45, rn));

        col = mix(col, layer.tailColorFalloff.rgb, smoothstep(0.32, 0.85, rn));
        col = mix(col, vec3(1.0, 0.96, 0.90), stagnation * 0.50);

        // Orange is fuel burning in air; with none about, the sheet keeps the violet of the exhaust.
        col = mix(col, vec3(0.86, 0.74, 1.0) * dot(col, vec3(0.3, 0.6, 0.1)), smoothstep(0.35, 0.75, v.flow.y) * (0.50 - 0.30 * stagnation));

        totalEmission += col * (layer.innerColorIntensity.w * field * 0.32);

        float ext = layer.outerColorExtinction.w * field * 0.35;

        totalExtinction += ext;
        weightedAlbedo += layer.albedoHollow.rgb * ext;

    }

}

// Noise carried outwards from an axis, its features growing with the distance as a spreading flow's do. `side` runs round the axis, `travel` out from it.
vec4 SpreadingNoise(vec2 side, float travel, float across, float seed) {

    return textureLod(cloudNoise, vec3(side + across * vec2(0.31, -0.23), travel + across * 0.17) + vec3(seed * 0.13, seed * 0.29, seed * 0.07), 0.0);

}

// Exhaust stopped by a stage's end: a hot cushion against it, spilling over the rim and swept back along the stage in ragged tongues.
void SampleShedSheet(PlumeVolume v, vec3 localPos, float r, float h, float time, inout vec3 totalEmission, inout float totalExtinction, inout vec3 weightedAlbedo) {

    float reach = max(v.originRadius.w, 1.0);
    float thickness = max(v.axisLength.w, 0.5);
    float rim = v.shape.z;
    float past = max(r - rim * 0.85, 0.0);
    float gone = past / max(reach - rim * 0.85, 0.5);

    // Over the rim the sheet curves away from the engines, more the further out it gets.
    float middle = thickness * 0.25 - past * (0.15 + 0.95 * gone);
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
    float field = sheet * body * (1.0 - ragged) * (1.0 - ragged) * bounded * v.surface.z;

    if (field <= 1e-4) {

        return;

    }

    float stagnation = exp(-pow(r / (rim * 0.80), 2.0));

    AddStruckLayers(v, field, stagnation, r / reach, totalEmission, totalExtinction, weightedAlbedo);

}

// Flame running out over the ground from where the exhaust strikes it.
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

// Signed distance from the surface where two exhausts balance, in plume widths, and how squarely they press on it: only that heats the gas; what slides along it does not.
float ContactOffset(PlumeVolume v, vec3 p, out float pressed, out float weaker) {

    vec3 flowA;
    vec3 flowB;
    vec3 slopeA;
    vec3 slopeB;
    float a = PlumeFlux(plumeVolumes.currents[int(v.rival.x)], p, flowA, slopeA);
    float b = PlumeFlux(plumeVolumes.currents[int(v.rival.y)], p, flowB, slopeB);
    vec3 slope = slopeA - slopeB;
    float steepness = max(length(slope), 1e-6);
    vec3 normal = slope / steepness;

    pressed = clamp(-dot(flowA, normal) * dot(flowB, normal), 0.0, 1.0);
    weaker = min(a, b);

    return clamp((a - b) / (steepness * v.shape.x), -3.0, 3.0) + v.shape.z;

}

// Farthest from the balance that the layer's folds reach, more so further out.
float ContactReach(float spread) {

    return mix(1.15, 1.90, spread);

}

// Narrows a ray to the stretch that can hold any of the layer, by the balance alone, which costs no noise.
bool ContactSpan(PlumeVolume v, vec3 rayOrigin, vec3 rayDir, inout float tEnter, inout float tExit) {

    const int Probes = 12;

    float stride = (tExit - tEnter) / float(Probes);
    float first = 1e30;
    float last = -1e30;

    for (int i = 0; i < Probes; i++) {

        float t = tEnter + (float(i) + 0.5) * stride;
        vec3 p = rayOrigin + rayDir * t;
        vec3 offset = p - v.originRadius.xyz;
        float edge = length(offset - v.axisLength.xyz * dot(offset, v.axisLength.xyz)) / v.originRadius.w;
        float pressed;
        float weaker;
        float away = ContactOffset(v, p, pressed, weaker);

        // The margin covers the sway and what lies between probes.
        if (pressed > 0.004 && abs(away) < ContactReach(smoothstep(0.10, 0.80, edge)) + 0.45 + 0.5 * stride / v.shape.x) {

            first = min(first, t - stride);
            last = max(last, t + stride);

        }

    }

    tEnter = max(tEnter, first);
    tExit = min(tExit, last);

    return tExit > tEnter;

}

// Two exhausts blowing against each other: a churning, shock-heated layer about the surface where they balance, white-violet head on and tearing into orange flames as it runs outwards.
vec3 SampleContact(PlumeVolume v, vec3 localPos, vec3 p, float r, float h, float time) {

    float width = v.shape.x;
    float edge = r / v.originRadius.w;

    if (edge > 1.0) {

        return vec3(0.0);

    }

    // The balance leans and sways, as the engines behind it are never steady.
    float pressed;
    float weaker;
    float away = ContactOffset(v, p, pressed, weaker) + dot(localPos.xy, vec2(sin(time * 1.7), cos(time * 1.1))) / width * 0.13;

    float spread = smoothstep(0.10, 0.80, edge);
    float farthest = ContactReach(spread);

    if (abs(away) > farthest || pressed < 0.01) {

        return vec3(0.0);

    }

    float seed = v.flow.z;
    vec2 side = localPos.xy / (r + width * 0.30);
    float travel = log(r / width + 0.30);

    vec4 broad = SpreadingNoise(side * 0.30, travel * 0.42 - time * 0.20, away * 0.55, seed);
    float strength = exp(0.6 * min(weaker - v.shape.y, 0.5)) * smoothstep(-0.05, 0.60, pressed + (broad.a - 0.47) * 0.4);

    strength *= (1.0 - smoothstep(0.55, 1.0, edge + (broad.a - 0.47) * 0.7)) * (1.0 - smoothstep(0.80 * farthest, farthest, abs(away)));

    if (strength < 0.002) {

        return vec3(0.0);

    }

    vec4 churn = textureLod(cloudNoise, localPos / width * 0.42 + (broad.gba - 0.47) * 0.55 + vec3(0.07, 0.11, -0.05) * time + seed * 0.31, 0.0);
    vec4 fine = SpreadingNoise(side * 0.85 + (broad.ga - 0.47) * 0.8, travel * 1.10 - time * 0.52, away * 1.9 + churn.g - 0.47, seed + 5.3);

    // Folds of the layer bulge to either side, more so further out.
    float fold = away + (broad.g - 0.47) * mix(0.7, 2.4, spread) + (churn.b - 0.47) * mix(0.9, 2.0, spread) + (fine.g - 0.47) * mix(0.3, 1.1, spread);
    float thick = mix(0.16, 0.34, spread);
    float layer = exp(-fold * fold / (thick * thick));
    float haze = exp(-fold * fold / (9.0 * thick * thick));

    float crest = smoothstep(0.38 + 0.04 * spread, 0.58, fine.g * 0.55 + churn.a * 0.45);
    float strand = max(1.0 - abs(fine.b - 0.47) * 9.0, 0.0);
    float body = mix(0.35 + crest, 0.06 + 1.9 * crest * crest, spread) + 0.35 * strand * strand;

    // Surges of pressure running outwards.
    float surge = 0.55 + 0.90 * smoothstep(0.36, 0.60, broad.b);
    float density = strength * surge * (layer * body + haze * (0.03 + 0.16 * crest));

    density *= 1.0 - smoothstep(0.35, 1.0, abs(h) / v.axisLength.w + (churn.g - 0.47) * 0.6);

    // Hottest where the flows meet squarely and stop dead; the rest cools and burns out as it spreads.
    float heat = clamp(pressed * layer * (0.45 + 0.75 * crest) * exp(-2.2 * r / width) * 1.35 + 0.42 * crest * (1.0 - 0.7 * spread), 0.0, 1.0);
    vec3 color = mix(vec3(0.62, 0.13, 0.05), vec3(1.0, 0.40, 0.10), smoothstep(0.02, 0.26, heat));

    color = mix(color, vec3(1.0, 0.74, 0.38), smoothstep(0.24, 0.52, heat));
    color = mix(color, vec3(0.95, 0.88, 1.0), smoothstep(0.50, 0.85, heat));

    // Unburnt violet gas on either side of the fire.
    color = mix(color, vec3(0.62, 0.52, 1.0), (1.0 - layer) * 0.55 * (1.0 - spread));

    return color * (density * v.surface.w);

}

// Cold gas out of a port, fanning from a point just behind it: it thins with the square of the distance and only the ice in it shows. Its front and its end are round.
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

// Exhaust spread out high up: it opens like a bell until the thin air holds it, thicker towards that edge and drawn into streaks.
void SampleHaze(PlumeVolume v, vec3 localPos, float r, float x, float time, out float extinction, out vec3 albedoSum) {

    float wide = v.shape.x;
    float width = v.originRadius.w + wide * (1.0 - exp(-0.65 * x / wide)) + 0.10 * x;
    float across = r / width;
    vec4 streaks = textureLod(cloudNoise, vec3(localPos.xy / width * 0.30, x / wide * 0.08 - time * 0.12) + v.flow.z, 0.0);
    vec4 fine = textureLod(cloudNoise, vec3(localPos.xy / width * 1.0, x / wide * 0.16 - time * 0.24) + v.flow.z * 1.7, 0.0);
    float edge = (across - 0.66 - (streaks.r - 0.5) * 0.6) / 0.30;
    float body = 0.45 * exp(-3.0 * across * across) + 0.45 * exp(-edge * edge);
    float along = x / v.axisLength.w;
    float ends = smoothstep(0.0, wide * 0.9, x) * exp(-along * along * 5.0) * (1.0 - smoothstep(0.7, 1.0, along + (streaks.b - 0.5) * 0.4));

    body *= mix(0.30, 1.70, smoothstep(0.28, 0.68, streaks.g * 0.5 + fine.b * 0.5)) * (1.0 - smoothstep(0.75, 1.38, across));
    extinction = v.surface.w * v.flow.x / (width * width) * body * ends;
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

    if (!IntersectFrustum(rayOrigin, rayDir, origin, axis, v.bounds.x, v.bounds.y, heights.x, heights.y, tEnter, tExit)) {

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

    // Sheets take steps of one length, so a ray that only clips one takes fewer.
    if (sheet) {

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

        } else if (scope == PlumeScopeHaze) {

            // Kilometres long, its far end may lie in the world's shadow already.
            sunLight = SunIlluminanceAt(rayOrigin + rayDir * mix(tEnter, tExit, 0.5)) * PI;

        }

    }

    float pixelAngle = 2.0 * pc.params.w / (abs(frame.projection[1][1]) * frame.viewport.y);

    vec3 radiance = vec3(0.0);
    float transmittance = 1.0;
    float weightedDist = 0.0;
    float distWeight = 0.0;

    float mergeStart = v.shape.x;
    float mergeEnd = max(v.shape.y, mergeStart + 0.1);
    float strikeDist = v.strike.w;
    vec3 strikeNormal = v.strike.xyz;
    vec3 strikePoint = origin + axis * strikeDist;

    bool rivalled = v.rival.y >= 0.0;
    float hullsFrom = -1e30;

    if (!sheet) {

        FindNearHulls(v, rayOrigin, rayDir, tEnter, tExit);

    }

    for (int i = 0; i < steps && transmittance > 0.008; i++) {

        float u0 = float(i) / float(steps);
        float u1 = float(i + 1) / float(steps);
        float s0 = nearStart ? mix(u0, u0 * u0, clusterBias) : (1.0 - mix(1.0 - u0, (1.0 - u0) * (1.0 - u0), clusterBias));
        float s1 = nearStart ? mix(u1, u1 * u1, clusterBias) : (1.0 - mix(1.0 - u1, (1.0 - u1) * (1.0 - u1), clusterBias));
        float t = tEnter + mix(s0, s1, jitter) * span;
        float dt = max((s1 - s0) * span, 1e-4);
        float filterSize = max(t * pixelAngle, dt * 0.5);
        vec3 p = rayOrigin + rayDir * t;
        vec3 rel = p - origin;

        float x = dot(rel, axis);
        vec3 localPos = vec3(dot(rel, right), dot(rel, up), x);
        float r = length(localPos.xy);

        vec3 emission = vec3(0.0);
        float extinction = 0.0;
        vec3 albedoSum = vec3(0.0);

        if (scope == PlumeScopeWallJet) {

            SampleWallJet(v, localPos, r, x, time, emission, extinction, albedoSum);

        } else if (scope == PlumeScopeContact) {

            emission = SampleContact(v, localPos, p, r, x, time);

        } else if (scope == PlumeScopeJet) {

            SampleGasJet(v, localPos, r, x, time, extinction, albedoSum);

        } else if (scope == PlumeScopeHaze) {

            SampleHaze(v, localPos, r, x, time, extinction, albedoSum);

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

                hullWindow *= PlumeShare(plumeVolumes.currents[int(v.rival.x)], plumeVolumes.currents[int(v.rival.y)], p, v.rival.z);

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

                    // Stagnation glow on direct impact + tight slipstream wrap hugging the curved shoulder & nearby fins/flaps.
                    float wrapFactor = facing + grazing * grazing * 0.34 * exp(-x / max(r0 * 14.0, 24.0));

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

                        vec3 flareEdge = mix(vec3(1.0, 0.52, 0.18), vec3(0.74, 0.56, 1.0), smoothstep(0.35, 0.75, v.flow.y));
                        float struck = proximity * rawFacing;

                        // Violet where gas only slides past, through gold to white where it is stopped.
                        vec3 flareTint = mix(mix(flareEdge, vec3(1.0, 0.70, 0.36), smoothstep(0.08, 0.45, struck)), vec3(1.0, 0.94, 0.90), smoothstep(0.45, 0.95, struck));

                        hullFlare = flareTint * (flareStrength * 2.3e5 * plumeHulls.items[nearestHull].meta.x);

                    }

                }

            }

            // Smooth, seamless handoff between Tier 1 per-nozzle jets and Tier 2 merged column (zero hard shelf/cutoff).
            if (v.layerRange.y > 0) {

                float coreMergeWeight = 1.0;
                float sheathMergeWeight = 1.0;
                float left = 1.0;

                if (scope == PlumeScopeEngine) {

                    coreMergeWeight = 1.0 - v.bounds.w * smoothstep(mergeStart * 0.6, mergeEnd * 1.35, x);

                } else {

                    // Nothing joins the jets right behind the bells: the column grows in between them as they widen.
                    if (v.hullRange.z > 1) {

                        coreMergeWeight = smoothstep(mergeStart * 0.35, mergeEnd * 1.10, x);
                        sheathMergeWeight = smoothstep(0.0, mergeEnd, x);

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

            // Luminous combustion glow inside each engine bell (visible looking up into the nozzles, especially in vacuum).
            if (scope == PlumeScopeEngine && x < r0 * 0.28) {

                vec3 bellGlow;

                SampleBellInterior(v, r, x, bellGlow);
                emission += bellGlow;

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
    if (scope == PlumeScopeHaze || scope == PlumeScopeJet) {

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

    outColor = vec4(exposed, max(transmittance, 0.02) * (1.0 - 0.04 * glow / (glow + 0.05)));

}
