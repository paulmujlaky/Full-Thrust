// Photorealistic coastal waves: smooth refracted shoaling rollers, intermittent peeling breakers, frothy aerated turbulence, trailing foam webs, ragged beach swash, and rocky cliff surge.

const float ShoreZoneReach = 175.0;
const float ShoreGradStep = 9.0;

struct ShoreGeometry {

    // Unit vector in wave plane pointing shoreward (from sea toward land).
    vec2 shoreDir;
    vec2 alongDir;

    float bedSlope;
    float beach;
    float cliff;

};

struct ShoreDisplacementResult {

    vec3 shift;
    vec2 slope;
    float crest;
    float breaker;
    float foamTrail;
    float energy;

};

struct ShoreSurface {

    vec2 slope;
    float foam;
    float foamShade;
    float crest;
    float turbidity;
    float roughnessBoost;

};

// Fast 2D integer hash (4x cheaper than 3D SeaNoise for coastal patterns).
float ShoreHash2(ivec2 cell) {

    uvec2 v = uvec2(cell) * uvec2(1664525u, 1013904223u);

    v.x += v.y * 2246822519u;
    v.y += v.x * 3266489917u;
    v ^= v >> 16u;
    v.x += v.y * 668265263u;

    return float(v.x & 0xFFFFu) / 65535.0;

}

// Smooth 2D value noise in [0, 1], fading cleanly to 0.5 once a pixel spans its cells.
float ShoreNoise2(vec2 p) {

    ivec2 i = ivec2(floor(p));
    vec2 f = p - vec2(i);
    vec2 u = f * f * (3.0 - 2.0 * f);

    float a = ShoreHash2(i);
    float b = ShoreHash2(i + ivec2(1, 0));
    float c = ShoreHash2(i + ivec2(0, 1));
    float d = ShoreHash2(i + ivec2(1, 1));

    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);

}

// 2-tap forward difference on hardware-filtered bathymetry: smooth coastal direction at 1/8 the texture cost.
ShoreGeometry SampleShoreGeometry(vec2 plane, vec4 bed) {

    ShoreGeometry g;

    vec4 east = BathymetryFast(plane + vec2(ShoreGradStep, 0.0));
    vec4 north = BathymetryFast(plane + vec2(0.0, ShoreGradStep));

    vec2 gradOff = vec2(east.z - bed.z, north.z - bed.z) / ShoreGradStep;
    float gradLen = length(gradOff);

    g.shoreDir = gradLen > 1e-4 ? -gradOff / gradLen : -frame.waves[2].xy;
    g.alongDir = vec2(-g.shoreDir.y, g.shoreDir.x);

    vec2 gradDepth = vec2(east.x - bed.x, north.x - bed.x) / ShoreGradStep;
    float slope = max(dot(gradDepth, -g.shoreDir), 0.008);

    g.bedSlope = clamp(slope, 0.008, 1.5);
    g.beach = 1.0 - smoothstep(0.075, 0.22, g.bedSlope);
    g.cliff = smoothstep(0.14, 0.34, g.bedSlope);

    return g;

}

// Evaluates one refracted shoaling wave train with organic along-shore peeling and intermittent breaking sections.
void AccumulateShoreTrain(
    float offshore,
    float depth,
    vec2 absolute,
    ShoreGeometry g,
    float exposure,
    float swellHeight,
    float period,
    float wavelength,
    float time,
    float seed,
    float ampWeight,
    float detailScale,
    inout ShoreDisplacementResult outWave) {

    // Broad organic shoreline warp plus finer local meander so wave fronts bend and peel naturally instead of running in straight parallel lines.
    vec2 drift = vec2(time * 0.012, -time * 0.009) + seed * 19.3;
    float bendBroad = (ShoreNoise2(absolute * (1.0 / 135.0) + drift) - 0.5) * 34.0;
    float bendMid = (ShoreNoise2(absolute * (1.0 / 42.0) - drift * 1.4 + 7.1) - 0.5) * 14.0;
    float warpedOff = offshore + bendBroad + bendMid;

    // Gentle shallow-water wavelength compression: waves slow and crowd naturally as depth falls.
    float compressed = 2.0 * sqrt(max(warpedOff + 18.0, 0.0)) * 3.0 + max(warpedOff, 0.0) * 0.06;
    float kBase = 6.2831853 / wavelength;
    float phase = compressed * kBase + time * (6.2831853 / period) + seed * 6.2831853;
    float kLocal = (3.0 / sqrt(max(warpedOff + 18.0, 1.0)) + 0.06) * kBase;

    // Intermittent wave-set grouping & along-shore breaking patches so crests break in localized fans rather than unbroken ribbons.
    float setWave = 0.5 + 0.5 * sin(phase * 0.24 - time * 0.07 + seed * 5.2);
    float patchAlong = ShoreNoise2(absolute * (1.0 / 68.0) + vec2(seed * 11.0, time * 0.025));
    float patchFine = ShoreNoise2(absolute * (1.0 / 24.0) - vec2(time * 0.04, seed * 7.3));
    float sectionGain = clamp(mix(0.28, 1.35, setWave * (0.45 + 0.55 * patchAlong) * (0.72 + 0.45 * patchFine)), 0.15, 1.4);

    float breakDepth = max(swellHeight * 1.18 * sectionGain, 0.55);
    float outerFade = 1.0 - smoothstep(80.0, ShoreZoneReach, offshore);
    float shoalEnv = smoothstep(breakDepth * 0.22, breakDepth * 1.65, depth) * (1.0 - smoothstep(breakDepth * 2.1, 15.0, depth));
    float waveAmp = swellHeight * ampWeight * sectionGain * exposure * outerFade * detailScale;
    float heightEnv = waveAmp * (0.42 + 0.95 * shoalEnv) * smoothstep(-2.0, 2.5, offshore);

    // Forward-leaning trochoidal wave profile: steep shoreward crest face with genuine trough drawdown ahead of breakers.
    float asymmetry = clamp((1.0 - smoothstep(breakDepth * 0.45, breakDepth * 2.6, depth)) * 0.85, 0.16, 0.86);
    float s = sin(phase);
    float c = cos(phase);
    float skew = phase + asymmetry * 0.52 * s;
    float sSkew = sin(skew);
    float cSkew = cos(skew);
    float dSkew = 1.0 + asymmetry * 0.52 * c;

    float peakSharp = 0.28 * asymmetry * (2.0 * sSkew * sSkew - 1.0);
    float profile = sSkew + peakSharp;
    float dProfile = (cSkew + 1.12 * asymmetry * sSkew * cSkew) * dSkew;

    // Oscillate above AND below mean sea level so waves rear up high and draw troughs down visibly.
    float lift = heightEnv * (0.28 + 0.72 * profile) * (0.35 + 0.65 * smoothstep(0.0, 0.9, depth));
    float surge = heightEnv * asymmetry * 1.15 * cSkew * smoothstep(0.0, 1.1, depth);

    // Breaking crest: narrow sharp leading lip (sin near +1) only where sectionGain & shallow depth push the wave past stability.
    float fracPhase = fract(phase / 6.2831853);
    // Crest peaks near fracPhase ~ 0.25; trailing turbulent wake extends back toward fracPhase ~ 0.0..0.25 (seaward of crest).
    float crestDist = abs(fracPhase - 0.25);
    float narrowLip = exp(-crestDist * crestDist * 210.0);
    float behindCrest = smoothstep(0.0, 0.24, fracPhase) * (1.0 - smoothstep(0.24, 0.31, fracPhase));
    float breakIntensity = smoothstep(breakDepth * 1.85, breakDepth * 0.55, depth) * smoothstep(0.48, 1.05, sectionGain) * exposure * outerFade;

    float lipBreak = narrowLip * breakIntensity * smoothstep(-1.0, 3.0, offshore);
    float trailWake = behindCrest * breakIntensity * smoothstep(-1.0, 5.0, offshore);
    float translucency = smoothstep(0.32, 0.92, profile) * (0.35 + 0.65 * shoalEnv) * exposure * outerFade * min(sectionGain, 1.0);

    outWave.shift.xz += g.shoreDir * surge;
    outWave.shift.y += lift;
    outWave.slope += g.shoreDir * (heightEnv * dProfile * kLocal * 0.8);
    outWave.crest = max(outWave.crest, clamp(translucency, 0.0, 1.0));
    outWave.breaker = max(outWave.breaker, clamp(lipBreak, 0.0, 1.0));
    outWave.foamTrail = max(outWave.foamTrail, clamp(trailWake, 0.0, 1.0));
    outWave.energy = max(outWave.energy, sectionGain * exposure * outerFade);

}

// Shared physical surf in-and-out swash motion: lifts ocean vertices above gentle beach slopes during run-up and draws them below sea level during backwash.
void EvaluateSwashMotion(
    float offshore,
    vec2 absolute,
    ShoreGeometry g,
    float exposure,
    float swellHeight,
    float time,
    out float swashLift,
    out float swashVelocity,
    out float swashSurge) {

    float swashZone = smoothstep(-15.5, -5.5, offshore) * (1.0 - smoothstep(5.0, 26.0, offshore));
    float beachGain = g.beach * exposure * swashZone;

    if (beachGain <= 0.002) {

        swashLift = 0.0;
        swashVelocity = 0.0;
        swashSurge = 0.0;

        return;

    }

    // Irregular scalloped along-shore phase warp so swash tongues rush up and recede organically along the beach.
    float scallopBroad = (ShoreNoise2(absolute * (1.0 / 58.0) + vec2(time * 0.014, 2.3)) - 0.5) * 4.2;
    float scallopFine = (ShoreNoise2(absolute * (1.0 / 19.0) - vec2(1.7, time * 0.022)) - 0.5) * 1.8;
    float phaseA = time * 0.62 + offshore * 0.11 + scallopBroad + scallopFine;
    float phaseB = time * 0.39 + offshore * 0.07 - scallopBroad * 0.6 + 2.1;

    // Asymmetric saw-like swash: crisp rapid rush up the beach, slower smooth drain back out.
    float sA = sin(phaseA);
    float cA = cos(phaseA);
    float skewedA = sin(phaseA - 0.32 * cA);
    float dSkewedA = cos(phaseA - 0.32 * cA) * (1.0 + 0.32 * sA);
    float setBeat = 0.65 + 0.35 * sin(phaseB);

    float runupAmp = clamp(0.24 + 0.24 * swellHeight, 0.28, 0.72) * beachGain;
    // Center slightly positive so thin swash sheets climb far up gentle sand, while negative troughs expose glistening wet sand below MSL.
    swashLift = runupAmp * (0.14 + 0.86 * skewedA * setBeat);
    swashVelocity = dSkewedA * setBeat;
    swashSurge = runupAmp * 1.4 * skewedA * setBeat;

}

// Vertex displacement for refracted shoaling shore waves and physical in-out beach swash.
ShoreDisplacementResult EvaluateShoreDisplacement(vec2 plane, vec4 bed, float wind, float time, float spacing) {

    ShoreDisplacementResult res;

    res.shift = vec3(0.0);
    res.slope = vec2(0.0);
    res.crest = 0.0;
    res.breaker = 0.0;
    res.foamTrail = 0.0;
    res.energy = 0.0;

    float offshore = bed.z;
    float exposure = clamp(bed.w, 0.0, 1.0);

    if (offshore >= ShoreZoneReach || offshore < -17.0 || exposure < 0.02) {

        return res;

    }

    float spacingFade = 1.0 - smoothstep(4.5, 16.0, spacing);

    if (spacingFade <= 0.0) {

        return res;

    }

    ShoreGeometry g = SampleShoreGeometry(plane, bed);
    vec2 absolute = AnchoredPlane(plane);
    float stormBoost = 1.0 + 0.45 * LocalStorm().w + 0.2 * LocalWeather().x;
    float swellHeight = clamp((0.55 + 0.075 * wind) * stormBoost, 0.55, 2.8);
    float depth = max(bed.x, 0.0);

    if (offshore > -3.0) {

        AccumulateShoreTrain(offshore, depth, absolute, g, exposure, swellHeight, 10.8, 52.0, time, 0.17, 0.84, spacingFade, res);
        AccumulateShoreTrain(offshore, depth, absolute, g, exposure, swellHeight * 0.65, 7.6, 36.0, time, 0.61, 0.38, spacingFade, res);

    }

    float swashLift;
    float swashVelocity;
    float swashSurge;

    EvaluateSwashMotion(offshore, absolute, g, exposure, swellHeight, time, swashLift, swashVelocity, swashSurge);

    res.shift.y += swashLift * spacingFade;
    res.shift.xz += g.shoreDir * (swashSurge * spacingFade);

    return res;

}

// High-frequency bubbly froth & webbed foam lace using fast 2D domain-warped noise (zero Voronoi loops).
void SampleFoamTexture(vec2 absolute, vec2 shoreDir, vec2 alongDir, float time, float pixel, out float froth, out float lace, out float chunks) {

    float fineFade = 1.0 - smoothstep(0.25, 2.4, pixel);
    float midFade = 1.0 - smoothstep(1.2, 9.0, pixel);
    float broadFade = 1.0 - smoothstep(4.0, 26.0, pixel);

    // Stretch foam slightly along shoreward drag/backwash streaks for natural turbulent flow.
    vec2 advect = shoreDir * (time * 0.75);
    vec2 p = absolute - advect;
    vec2 flowCoord = vec2(dot(p, shoreDir) * 0.62, dot(p, alongDir));

    float warpA = mix(0.5, ShoreNoise2(flowCoord * 0.22 + vec2(time * 0.04, 1.3)), broadFade);
    float warpB = mix(0.5, ShoreNoise2(flowCoord * 0.22 + vec2(17.7, -time * 0.035)), broadFade);
    vec2 warped = flowCoord + (vec2(warpA, warpB) - 0.5) * 4.5;

    // Ridged foam veins: crisp glowing lacy webs over dark water.
    float n1 = mix(0.5, ShoreNoise2(warped * 0.52 + vec2(0.0, time * 0.06)), midFade);
    float n2 = mix(0.5, ShoreNoise2(warped * 1.45 - vec2(time * 0.09, 5.2)), fineFade);
    float vein1 = pow(clamp(1.0 - abs(n1 * 2.0 - 1.0), 0.0, 1.0), 4.2);
    float vein2 = pow(clamp(1.0 - abs(n2 * 2.0 - 1.0), 0.0, 1.0), 3.4);

    lace = clamp(mix(0.18, vein1 * 0.65 + vein2 * 0.55, midFade), 0.0, 1.0);

    // Bubbly mottled froth breaks up every breaking crest so it never reads as solid smooth white paint.
    float micro = mix(0.5, ShoreNoise2(warped * 3.8 + vec2(time * 0.14, 11.1)), fineFade);
    float midBubble = mix(0.5, ShoreNoise2(warped * 1.15 + vec2(3.7, -time * 0.08)), midFade);
    float macroPatch = mix(0.5, ShoreNoise2(flowCoord * 0.12 + vec2(29.3, time * 0.02)), broadFade);

    chunks = clamp(macroPatch * 0.45 + midBubble * 0.35 + micro * 0.20, 0.0, 1.0);
    froth = clamp(smoothstep(0.24, 0.84, chunks * 0.72 + vein2 * 0.45), 0.0, 1.0);

}

// Full fragment-stage shoreline surf, intermittent mottled breaking crests, trailing lace webs, wispy beach swash, and rocky splash.
ShoreSurface EvaluateShoreSurface(vec2 plane, vec2 absolute, vec4 bed, float depth, float depthStep, float wind, float time, float metresPerPixel) {

    ShoreSurface surf;

    surf.slope = vec2(0.0);
    surf.foam = 0.0;
    surf.foamShade = 1.0;
    surf.crest = 0.0;
    surf.turbidity = 0.0;
    surf.roughnessBoost = 0.0;

    float offshore = bed.z;
    float exposure = clamp(bed.w, 0.0, 1.0);

    // Strict early-out for open ocean: zero extra texture or ALU cost outside the 175 m coastal strip.
    if (offshore >= ShoreZoneReach && depth > 12.0) {

        return surf;

    }

    ShoreGeometry g = SampleShoreGeometry(plane, bed);
    float pixel = max(metresPerPixel, 1e-3);
    float stormBoost = 1.0 + 0.45 * LocalStorm().w + 0.2 * LocalWeather().x;
    float swellHeight = clamp((0.55 + 0.075 * wind) * stormBoost, 0.55, 2.8);
    float detailFade = 1.0 - smoothstep(3.5, 24.0, pixel);

    ShoreDisplacementResult wave;

    wave.shift = vec3(0.0);
    wave.slope = vec2(0.0);
    wave.crest = 0.0;
    wave.breaker = 0.0;
    wave.foamTrail = 0.0;
    wave.energy = 0.0;

    if (offshore < ShoreZoneReach && offshore > -3.0 && exposure > 0.02) {

        AccumulateShoreTrain(offshore, max(depth, 0.0), absolute, g, exposure, swellHeight, 10.8, 52.0, time, 0.17, 0.84, 1.0, wave);
        AccumulateShoreTrain(offshore, max(depth, 0.0), absolute, g, exposure, swellHeight * 0.65, 7.6, 36.0, time, 0.61, 0.38, 1.0, wave);

    }

    float swashLift;
    float swashVelocity;
    float swashSurge;

    EvaluateSwashMotion(offshore, absolute, g, exposure, swellHeight, time, swashLift, swashVelocity, swashSurge);

    float surfBand = (1.0 - smoothstep(0.35, 3.2 + swellHeight * 1.4, depth)) * smoothstep(-1.5, 2.5, offshore) * exposure;
    float foamPotential = max(max(wave.breaker, wave.foamTrail), max(surfBand, step(depth, 1.4)));

    float froth = 0.3;
    float lace = 0.2;
    float chunks = 0.5;

    if (foamPotential > 0.015) {

        SampleFoamTexture(absolute, g.shoreDir, g.alongDir, time, pixel, froth, lace, chunks);

    }

    // 1. Crisp, irregular breaking crest lip (feathered & frothy, never a flat solid band) plus streaming aerated wake behind it.
    float lipFroth = smoothstep(0.18, 0.78, wave.breaker * (0.55 + 0.85 * froth) + (chunks - 0.45) * 0.35);
    float wakeFroth = wave.foamTrail * smoothstep(0.22, 0.82, chunks * 0.55 + lace * 0.68) * 0.68;
    float breakerFoam = max(lipFroth * 0.86, wakeFroth);

    // 2. Delicate residual foam lace floating across the shallow surf zone between breaking waves.
    float residualLace = surfBand * lace * (0.28 + 0.42 * chunks) * (0.4 + 0.5 * wave.energy);

    // 3. Physical moving sandy-beach swash edge: crisp bubbly leading lip during rush-in, thin lacy draining veins during backwash.
    float slopePerPx = depthStep / pixel;
    float rimWidth = clamp(slopePerPx * max(1.8, 1.5 * pixel), 0.035, 0.42);
    float baseRim = exp(-max(depth, 0.0) / rimWidth) * min(1.8 / pixel, 1.0);
    float swashFoam = 0.0;

    if (depth < 1.35) {

        float rushingIn = smoothstep(-0.25, 0.45, swashVelocity);
        float sheetDepth = mix(0.08, 0.24 + 0.12 * swellHeight, g.beach * exposure);

        // Crisp aerated white lip right along the moving depth=0 swash front, stronger as the bore rushes up the sand.
        float frontLip = exp(-max(depth, 0.0) / mix(0.035, 0.095, rushingIn)) * g.beach * smoothstep(0.14, 0.70, froth * 0.72 + lace * 0.48) * mix(0.48, 0.92, rushingIn);
        // Trailing lacy bubble sheet & receding backwash veins behind the leading lip.
        float backwashVeins = exp(-max(depth, 0.0) / max(sheetDepth * 1.4, 0.08)) * lace * (0.38 + 0.52 * chunks) * mix(0.75, 0.55, rushingIn);

        swashFoam = max(baseRim * (0.28 + 0.55 * froth), max(frontLip, backwashVeins) * exposure);
        swashFoam = max(swashFoam, baseRim * 0.22 * (0.35 + 0.65 * lace));

    }

    // 4. Steep rocky cliff splash & surging whitewater collar.
    float cliffSplash = 0.0;

    if (g.cliff > 0.05 && offshore < 16.0) {

        float impact = 0.5 + 0.5 * sin(time * 0.78 + ShoreNoise2(absolute * 0.08 + time * 0.03) * 6.2832);
        float band = exp(-max(offshore, 0.0) / (2.2 + 2.8 * swellHeight * impact));

        cliffSplash = g.cliff * exposure * band * smoothstep(0.24, 0.82, froth * 0.75 + impact * 0.35) * 0.88;

    }

    float combinedFoam = clamp(max(max(breakerFoam, residualLace), max(swashFoam, cliffSplash)), 0.0, 0.94);

    // High-contrast 3D foam lumpiness so foam reads as textured bubbly turbulence rather than flat grey-white paint.
    float rollerSlope = clamp(dot(wave.slope, g.shoreDir), -1.0, 1.0);
    float foamRelief = mix(0.80, 1.15, 0.5 + 0.5 * rollerSlope) * mix(0.82, 1.12, chunks);

    vec2 turbSlope = vec2(froth - 0.5, chunks - 0.5) * (0.14 * surfBand + 0.28 * wave.breaker) * detailFade;

    surf.slope = (wave.slope * detailFade + turbSlope) * smoothstep(0.02, 0.22, depth);
    surf.foam = combinedFoam;
    surf.foamShade = mix(1.0, foamRelief, clamp(breakerFoam + cliffSplash * 0.7, 0.0, 1.0));
    surf.crest = wave.crest * detailFade;
    surf.turbidity = clamp((surfBand * 0.55 + wave.breaker * 0.42) * g.beach, 0.0, 1.0);
    surf.roughnessBoost = clamp(surfBand * 0.12 + wave.breaker * 0.22 + cliffSplash * 0.18, 0.0, 0.32);

    return surf;

}
