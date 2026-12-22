#version 450

#include "common.glsl"
#include "plume_common.glsl"

layout(location = 0) flat in uint vVolumeIndex;

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(std430, set = 1, binding = 1) readonly buffer PlumeVolumes {

    ivec4 count;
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

// Smooth-min signed distance across every mesh-derived hull frustum and part OBB assigned to this plume volume.
float NearestHull(PlumeVolume v, vec3 p, out int nearest) {

    float smoothD = 1e30;
    float best = 1e30;

    nearest = -1;

    int first = v.hullRange.x;
    int count = v.hullRange.y;

    for (int i = 0; i < count; i++) {

        int idx = plumeHulls.indices[first + i];
        float d = PlumeHullSdf(p, plumeHulls.items[idx]);

        if (d < best) {

            best = d;
            nearest = idx;

        }

        smoothD = i == 0 ? d : PlumeSmin(smoothD, d, 0.24);

    }

    return smoothD;

}

float NearestHullDist(PlumeVolume v, vec3 p) {

    float smoothD = 1e30;
    int first = v.hullRange.x;
    int count = v.hullRange.y;

    for (int i = 0; i < count; i++) {

        float d = PlumeHullSdf(p, plumeHulls.items[plumeHulls.indices[first + i]]);

        smoothD = i == 0 ? d : PlumeSmin(smoothD, d, 0.24);

    }

    return smoothD;

}

// Smooth composite hull gradient so normals wrap seamlessly across cylinder/ogive/dome/flap junctions.
vec3 HullGradient(PlumeVolume v, vec3 p, float eps) {

    const vec2 k = vec2(1.0, -1.0);

    return normalize(
        k.xyy * NearestHullDist(v, p + k.xyy * eps) +
        k.yyx * NearestHullDist(v, p + k.yyx * eps) +
        k.yxy * NearestHullDist(v, p + k.yxy * eps) +
        k.xxx * NearestHullDist(v, p + k.xxx * eps));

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

// Evaluates all Waterfall-style layers at a single 3D point inside an Engine or Cluster plume.
void SampleJetLayers(
    PlumeVolume v,
    vec3 localPos,
    float r,
    float x,
    float time,
    float coreMergeWeight,
    float diamondMergeWeight,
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
            : (kind == LayerKindDiamonds ? diamondMergeWeight : coreMergeWeight);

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
        float seaLevelWidth = exitR * (1.0 + 0.36 * (1.0 - exp(-t * 2.0))) * (1.0 - 0.32 * smoothstep(0.52, 1.0, t));

        if (scope == PlumeScopeEngine) {

            float machPinch = 1.0 - 0.10 * cos(x / max(spacing, 0.35) * 6.28318) * exp(-t * 2.6) * (1.0 - thinning) * mismatch;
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

                vec3 turb = FlowTurbulence(localPos, noiseScale, scrollSpeed, time, seed + float(i) * 7.3, filterSize);

                eddy = turb.x;
                wisp = turb.y;
                filament = turb.z;

            }

        }

        // Smooth start right at the nozzle lip so the jet never clips abruptly in front of the bell.
        float lipFade = smoothstep(0.0, max(exitR * 0.18, 0.06), x);
        float edgeOnset = smoothstep(0.05, 0.26, t);

        // The tail breaks up into tongues of unequal length instead of ending on a plane.
        float tongue = clamp(t + (0.5 - eddy) * 0.30 * edgeOnset, 0.0, 1.0);
        float axial = pow(1.0 - tongue, axialFalloff) * (1.0 - t * t) * lipFade;
        float dilution = (exitR * exitR) / max(radius * radius, 1e-4);

        // Outer turbulent displacement + Kelvin-Helmholtz boundary waves stay laminar right at the nozzle lip
        // (eliminating near-exit sparkle) and ramp smoothly into dynamic rolling fire downstream.
        float angle = atan(localPos.y, localPos.x);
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
            float cell = x / spacing;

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

                float cell = x / max(spacing, 0.35);
                float phase = fract(cell);
                float cellFade = exp(-cell / max(diamondCount * 0.45, 1.0));
                float along = (phase - 0.28) / 0.34;
                float halfWidth = mix(0.05, 0.60, clamp(along, 0.0, 1.0));
                float head = smoothstep(0.0, 0.25, along) * (1.0 - smoothstep(1.0, 1.16, along)) * (1.0 - smoothstep(0.70, 1.10, rn / halfWidth));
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

        density *= handoff * window;

        if (density <= 1e-5) {

            continue;

        }

        totalEmission += color * (layer.innerColorIntensity.w * density);

        float ext = layer.outerColorExtinction.w * density;

        totalExtinction += ext;
        weightedAlbedo += layer.albedoHollow.rgb * ext;

    }

}

// Gas turned sideways by whatever it strikes: flame running out over the ground, or a sheet shed past the rim of a stage's end.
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

    if (h < -0.05 * thickness || h > thickness * 1.25 || r > reach * 1.05 || wallStrength <= 1e-4) {

        return;

    }

    float rn = r / reach;

    // Wall-jet flame stays compact, fierce, and broken into turbulent radial tongues rather than a flat glowing circle.
    float rim = v.shape.z;
    float localThick = rim > 0.0
        ? thickness * (0.30 + 0.60 * smoothstep(0.3 * rim, reach, r))
        : thickness * (0.24 + 0.66 * smoothstep(0.0, 0.90, rn));
    float hn = max(h, 0.0) / max(localThick, 0.1);
    float vertical = exp(-3.0 * hn * hn) * smoothstep(-0.04 * thickness, 0.10 * thickness, h);

    vec2 dirXY = r > 1e-3 ? localPos.xy / r : vec2(1.0, 0.0);
    float angle = atan(dirXY.y, dirXY.x);
    vec3 noiseCoordA = vec3(localPos.xy / max(coreR * 1.25, 0.8) - dirXY * (time * 2.1), h / max(localThick * 1.2, 0.4)) * 0.42 + vec3(v.flow.z * 0.11);
    vec4 nA = textureLod(cloudNoise, noiseCoordA, 0.0);
    vec3 noiseCoordB = vec3(cos(angle * 3.0) * 0.6 + rn * 1.4 - time * 1.3, sin(angle * 3.0) * 0.6 + rn * 1.4, h * 0.4);
    float nB = textureLod(cloudNoise, noiseCoordB * 0.45, 0.0).g;

    // Ragged outer edge: strong flame tongues break up the circle into organic radial jets.
    float raggedRn = rn + (nA.r - 0.5) * 0.42 + (nB - 0.5) * 0.25;
    float radialFade = pow(clamp(1.0 - raggedRn, 0.0, 1.0), rim > 0.0 ? 2.0 : 1.55);
    float stagnation = exp(-pow(r / max(coreR * 0.95, 0.5), 2.0));

    // Streaks fan out from the strike point at speed, and only their crests burn brightly.
    vec3 streakCoord = vec3(dirXY * 2.6, rn * 0.55 - time * 0.85) + vec3(v.flow.z * 0.23);
    float streak = textureLod(cloudNoise, streakCoord, 0.0).r;
    float tongues = smoothstep(0.34, 0.78, nA.r * 0.35 + nA.g * 0.20 + nB * 0.15 + streak * 0.40);

    float field = vertical * (stagnation * 0.80 + radialFade * (0.10 + 1.45 * tongues * tongues)) * wallStrength;

    int first = v.layerRange.x;
    int count = v.layerRange.y;

    for (int i = 0; i < count; i++) {

        PlumeLayer layer = plumeLayers.items[first + i];
        vec3 col = mix(layer.innerColorIntensity.rgb, layer.outerColorExtinction.rgb, smoothstep(0.06, 0.45, rn));

        col = mix(col, layer.tailColorFalloff.rgb, smoothstep(0.32, 0.85, rn));
        col = mix(col, vec3(1.0, 0.96, 0.90), stagnation * 0.50);

        // Orange is fuel burning in air; with none about, the sheet keeps the violet of the exhaust.
        col = mix(col, vec3(0.86, 0.74, 1.0) * dot(col, vec3(0.3, 0.6, 0.1)), smoothstep(0.35, 0.75, v.flow.y) * (1.0 - 0.5 * stagnation));

        totalEmission += col * (layer.innerColorIntensity.w * field * 0.32);

        float ext = layer.outerColorExtinction.w * field * 0.35;

        totalExtinction += ext;
        weightedAlbedo += layer.albedoHollow.rgb * ext;

    }

}

void main() {

    PlumeVolume v = plumeVolumes.items[vVolumeIndex];

    // Exact camera ray through this full-resolution fragment.
    vec2 uv = gl_FragCoord.xy * frame.viewport.zw;
    vec2 ndc = uv * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 rayDir = normalize(transpose(mat3(frame.view)) * view);
    vec3 rayOrigin = frame.cameraPosition.xyz;

    // Reverse-Z scene depth clamp for exact occlusion behind nozzles, skirts, hot-stage rings, tower, and terrain.
    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float sceneDistance = depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30;

    vec3 origin = v.originRadius.xyz;
    float r0 = v.originRadius.w;
    vec3 axis = v.axisLength.xyz;
    float len = v.axisLength.w;
    vec3 right = v.rightSpread.xyz;
    float spread = v.rightSpread.w;
    vec3 up = normalize(cross(axis, right));

    int scope = v.layerRange.z;
    float minH = scope == PlumeScopeWallJet ? -0.15 * len : PlumeStart(v);
    float maxH = scope == PlumeScopeWallJet ? 1.25 * len : len;

    float tEnter;
    float tExit;

    if (!IntersectFrustum(rayOrigin, rayDir, origin, axis, v.bounds.x, v.bounds.y, minH, maxH, tEnter, tExit)) {

        discard;

    }

    tExit = min(tExit, sceneDistance);

    if (tExit <= tEnter + 1e-4) {

        discard;

    }

    int steps = max(v.layerRange.w, 6);
    float span = tExit - tEnter;

    // Throat-clustered adaptive stepping: concentrates samples near the narrow nozzle exit and shock boundary
    // while lengthening smoothly in the diffuse far tail, eliminating near-nozzle grain at zero extra GPU cost.
    float xStart = dot(rayOrigin + rayDir * tEnter - origin, axis);
    float xEnd = dot(rayOrigin + rayDir * tExit - origin, axis);
    bool nearStart = xStart <= xEnd;
    float clusterBias = scope == PlumeScopeWallJet ? 0.0 : clamp(abs(xEnd - xStart) / max(r0 * 5.0, 1.0) * 0.32, 0.0, 0.68);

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

    }

    float pixelAngle = 2.0 / (abs(frame.projection[1][1]) * frame.viewport.y);

    vec3 radiance = vec3(0.0);
    float transmittance = 1.0;
    float weightedDist = 0.0;
    float distWeight = 0.0;

    float mergeStart = v.shape.x;
    float mergeEnd = max(v.shape.y, mergeStart + 0.1);
    float strikeDist = v.strike.w;
    vec3 strikeNormal = v.strike.xyz;
    vec3 strikePoint = origin + axis * strikeDist;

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
            vec3 hullFlare = vec3(0.0);
            vec3 sampleLocalPos = localPos;
            float sampleR = r;

            if (v.hullRange.y > 0) {

                int nearestHull;
                float clearance = NearestHull(v, p, nearestHull);

                if (clearance < 0.0) {

                    continue;

                }

                float wrapThick = plumeHulls.items[nearestHull].meta.y;
                float effThick = max(wrapThick, dt * 1.35);
                float deflectBand = max(wrapThick * 2.4, r0 * 0.55);

                hullWindow *= smoothstep(0.0, max(r0 * 0.12, 0.09), clearance);

                if (clearance < deflectBand && x > 0.20 && x < max(r0 * 16.0, 32.0)) {

                    vec3 n = HullGradient(v, p, 0.10);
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
                    float wrapFactor = facing + grazing * grazing * 0.34 * exp(-x / max(r0 * 4.5, 8.0));

                    if (wrapFactor > 0.004 && clearance < effThick * 1.65) {

                        float proximity = exp(-pow(clearance / max(effThick * 0.58, 0.22), 2.0));
                        float jetRadius = r0 + x * max(spread * 0.62, 0.08);
                        float radialWrap = exp(-pow(r / max(jetRadius * 1.45, 0.5), 2.0));
                        float axialDilution = (r0 * r0) / max(jetRadius * jetRadius, 0.25) * exp(-x / max(r0 * 10.0, 16.0));
                        float energyNorm = min(wrapThick / effThick, 1.0);

                        // Advect turbulence tangentially away from the stagnation point along the hull surface.
                        vec3 tangentFlow = normalize(axis - n * dot(axis, n) + vec3(1e-4, 0.0, 0.0));
                        vec3 flareCoord = p * 0.34 - tangentFlow * (time * 3.4);
                        float flareNoise = 0.74 + 0.52 * textureLod(cloudNoise, flareCoord, 0.0).r;
                        float flareStrength = proximity * wrapFactor * radialWrap * axialDilution * energyNorm * flareNoise * v.flow.x;

                        vec3 flareEdge = mix(vec3(1.0, 0.52, 0.18), vec3(0.74, 0.56, 1.0), smoothstep(0.35, 0.75, v.flow.y));
                        vec3 flareTint = mix(flareEdge, vec3(1.0, 0.94, 0.90), clamp(proximity * rawFacing * 1.15, 0.0, 1.0));

                        hullFlare = flareTint * (flareStrength * 2.3e5 * plumeHulls.items[nearestHull].meta.x);

                    }

                }

            }

            // Smooth, seamless handoff between Tier 1 per-nozzle jets and Tier 2 merged column (zero hard shelf/cutoff).
            if (v.layerRange.y > 0) {

                float coreMergeWeight = 1.0;
                float diamondMergeWeight = 1.0;

                if (scope == PlumeScopeEngine) {

                    coreMergeWeight = 1.0 - smoothstep(0.0, mergeEnd * 1.45, x);
                    diamondMergeWeight = 1.0 - smoothstep(mergeStart * 0.45, mergeEnd * 1.20, x);

                } else if (v.hullRange.z > 1) {

                    // Multi-engine cluster starts gently right behind the skirt and reaches full weight smoothly as jets merge.
                    coreMergeWeight = mix(0.45, 1.0, smoothstep(0.0, mergeEnd * 1.35, x));
                    diamondMergeWeight = coreMergeWeight;

                }

                SampleJetLayers(v, sampleLocalPos, sampleR, x, time, coreMergeWeight, diamondMergeWeight, filterSize, emission, extinction, albedoSum);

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
    vec3 shaded = ApplyAerialPerspective(radiance, meanPos, gl_FragCoord.xy, 1.0 - transmittance);
    vec3 exposed = min(shaded * frame.exposure.x, vec3(64000.0));

    // Discard invisible outer frustum fragments (low threshold so faint vacuum wisps dissolve smoothly into black space).
    if (max(exposed.r, max(exposed.g, exposed.b)) < 2.0e-4 && transmittance > 0.998) {

        discard;

    }

    // Premultiplied volumetric output: RGB = dst * outColor.a + outColor.rgb; alpha adds > 0 to mark reactive plume pixels.
    outColor = vec4(exposed, max(transmittance, 0.02));

}
