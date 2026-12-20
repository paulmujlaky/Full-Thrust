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

const float ShoreGravity = 9.81;

// Slope of the nominal beach each train's phase is integrated over. Crests then follow the contours of distance offshore, as refraction turns real ones, and crowd towards the waterline as the water shoals, while bumps in the bed (bars, holes, the bathymetry's own noise) never fold the phase into knots.
const float ShoreNominalSlope = 0.025;

// Waves break once their height reaches this share of the water depth (McCowan 1894).
const float BreakerIndex = 0.78;

// Depth in metres at which the open sea's swell hands over to the shore trains, as DepthGains takes the longest cascade away.
const float ShoreHandover = 12.0;

// The swell trains reaching a shore: periods in seconds, their share of the sea's swell height, and phase seeds.
const vec2 ShorePeriods = vec2(10.8, 7.6);
const vec2 ShoreShares = vec2(0.85, 0.45);
const vec2 ShoreSeeds = vec2(0.17, 0.61);

// Waves in a set: every seventh or so stands taller, and the set travels with the crests.
const float ShoreSetLength = 7.0;

// Phase across the shore at offshore metres x, for a train of angular frequency omega, and the local wavenumber: shallow-water waves run at sqrt(g h), so over a slope h = s x the phase is the integral of omega / sqrt(g s x). On the beach itself it holds the waterline's value, so the swash rises along the shore as one sheet.
float ShorePhase(float x, float omega, out float k) {

    float reach = max(x, 0.0) + 1.5;
    float speed = sqrt(ShoreGravity * ShoreNominalSlope);

    k = omega / (speed * sqrt(reach));

    return 2.0 * omega * sqrt(reach) / speed;

}

// A fixed along-shore offset of the phase, in radians: crests bend gently with the coast's small bays and points and some sections run ahead of others. It never moves with time, or the crests would wobble in place as the old drifting warp made them.
float ShoreAlongPhase(vec2 absolute) {

    return (ShoreNoise2(absolute * (1.0 / 95.0)) - 0.5) * 3.2 + (ShoreNoise2(absolute * (1.0 / 33.0) + 7.1) - 0.5) * 1.1;

}

// The height of waves in a set at this phase, relative to the train's mean.
float ShoreSet(float phase, float seed) {

    return 0.7 + 0.3 * cos(phase / ShoreSetLength + seed * 19.0);

}

// One swell train over the shoaling bed: its crests crowd as the water shallows, rise by Green's law until the depth breaks them, lean forward and peak as they steepen, and run on to the beach as a bore of foam. spacing is the mesh's or the pixel's metres, past which the train fades rather than aliasing.
void AccumulateShoreTrain(float offshore, float depth, float along, ShoreGeometry g, float swell, int train, float time, float spacing, inout ShoreDisplacementResult outWave) {

    float period = ShorePeriods[train];
    float seed = ShoreSeeds[train];
    float omega = 6.2831853 / period;
    float k;
    float phase = omega * time + ShorePhase(offshore, omega, k) + along + seed * 6.2831853;
    float wavelength = 6.2831853 / k;

    // Faded in as the open sea's swell gives way, out where the mesh or the pixel can no longer draw the train.
    float handover = 1.0 - smoothstep(ShoreHandover * 0.7, ShoreHandover * 1.2, depth);
    float reachFade = 1.0 - smoothstep(ShoreZoneReach * 0.7, ShoreZoneReach, offshore);
    float resolved = 1.0 - smoothstep(wavelength * 0.1, wavelength * 0.25, spacing);
    float fade = handover * reachFade * resolved;

    if (fade <= 0.0) {

        return;

    }

    // Green's law from the handover depth: height grows with the fourth root of the depth's fall, until the breaker index caps it.
    float h = max(depth, 0.02);
    float offered = swell * ShoreShares[train] * ShoreSet(phase, seed) * pow(ShoreHandover / max(h, 0.5), 0.25);
    float limit = BreakerIndex * h;
    float height = min(offered, limit) * fade;
    float breaking = smoothstep(0.85, 1.15, offered / limit) * reachFade;

    // Steep shallow waves are peaked with long flat troughs (cnoidal), and lean shoreward before they break.
    float nonlinear = clamp(height / h, 0.0, 1.0);
    float lean = 0.55 * smoothstep(0.15, 0.7, nonlinear);
    float peak = mix(1.0, 3.0, smoothstep(0.1, 0.6, nonlinear));
    float sinPhase = sin(phase);
    float psi = phase - lean * (1.0 - cos(phase));
    float dPsi = 1.0 - lean * sinPhase;
    float lifted = 0.5 + 0.5 * cos(psi);
    float shape = pow(lifted, peak);

    // The profile's mean over a period, so the mean water level stays put as the crests sharpen.
    float mean = 0.5 / (1.0 + 0.33 * (peak - 1.0));
    float rise = height * (shape - mean);
    float dRise = height * peak * pow(max(lifted, 1e-4), peak - 1.0) * (-0.5 * sin(psi)) * dPsi * k;

    // Gerstner's orbital shift pinches the crests further, held below folding.
    float surge = min(0.5 * height * 1.1, 0.55 / k) * sin(psi);

    // Distance to the nearest crest in periods: negative on its shoreward face, positive behind it.
    float fraction = fract(psi / 6.2831853);
    float fromCrest = fraction < 0.5 ? fraction : fraction - 1.0;

    // The plunging lip runs along the face just ahead of the crest; whitewater streams behind it once the wave has broken, wider as the bore runs on.
    float lip = breaking * exp(-pow((fromCrest + 0.02) / 0.045, 2.0));
    float wake = breaking * smoothstep(-0.01, 0.03, fromCrest) * (1.0 - smoothstep(0.1, 0.42, fromCrest));
    float glow = smoothstep(0.55, 0.95, shape) * nonlinear * (1.0 - 0.6 * breaking) * fade;

    outWave.shift.y += rise;
    outWave.shift.xz += g.shoreDir * surge;

    // Distance offshore grows seaward, against shoreDir.
    outWave.slope -= g.shoreDir * dRise;
    outWave.crest = max(outWave.crest, clamp(glow, 0.0, 1.0));
    outWave.breaker = max(outWave.breaker, clamp(lip, 0.0, 1.0));
    outWave.foamTrail = max(outWave.foamTrail, clamp(wake, 0.0, 1.0));
    outWave.energy = max(outWave.energy, breaking * ShoreSet(phase, seed));

}

// The swash over a gentle beach: each bore that reaches the waterline rushes up the sand as one sheet and drains back more slowly, in step with the primary train's crests. Lifts the sea's vertices above the sand during the run-up and below sea level in the backwash, which bares wet sand.
void EvaluateSwashMotion(float offshore, float along, ShoreGeometry g, float exposure, float swell, float time, out float swashLift, out float swashVelocity, out float swashSurge) {

    float zone = smoothstep(-18.0, -9.0, offshore) * (1.0 - smoothstep(3.0, 14.0, offshore));
    float gain = g.beach * exposure * zone;

    swashLift = 0.0;
    swashVelocity = 0.0;
    swashSurge = 0.0;

    if (gain <= 0.002) {

        return;

    }

    float omega = 6.2831853 / ShorePeriods.x;
    float k;
    float phase = omega * time + ShorePhase(0.0, omega, k) + along + ShoreSeeds.x * 6.2831853;

    // The bore reaches the sand as its crest does: up over a fifth of the period, back over the rest.
    float fraction = fract(phase / 6.2831853 + 0.02);
    float rush = smoothstep(0.0, 0.2, fraction);
    float drain = smoothstep(0.2, 1.0, fraction);
    float level = rush - drain;

    // Run-up grows with the breaking swell and with the set.
    float runup = clamp(0.18 + 0.22 * swell * ShoreSet(phase, ShoreSeeds.x), 0.15, 0.8) * gain;

    swashLift = runup * (1.15 * level - 0.25);
    swashVelocity = mix(1.0, -0.45, smoothstep(0.14, 0.32, fraction));
    swashSurge = runup * 0.6 * level;

}

// The sea's swell height reaching a coast, in metres: the wind's sea with what the storms add.
float ShoreSwell(float wind) {

    float stormBoost = 1.0 + 0.45 * LocalStorm().w + 0.2 * LocalWeather().x;

    return clamp((0.55 + 0.075 * wind) * stormBoost, 0.55, 2.8);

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

    if (offshore >= ShoreZoneReach || offshore < -18.0 || exposure < 0.02) {

        return res;

    }

    ShoreGeometry g = SampleShoreGeometry(plane, bed);
    float along = ShoreAlongPhase(AnchoredPlane(plane));
    float swell = ShoreSwell(wind) * mix(0.3, 1.0, exposure);
    float depth = max(bed.x, 0.0);

    if (offshore > -2.0) {

        AccumulateShoreTrain(offshore, depth, along, g, swell, 0, time, spacing, res);
        AccumulateShoreTrain(offshore, depth, along, g, swell, 1, time, spacing, res);

    }

    float swashLift;
    float swashVelocity;
    float swashSurge;

    EvaluateSwashMotion(offshore, along, g, exposure, swell, time, swashLift, swashVelocity, swashSurge);

    // The sheet is a few centimetres deep, so a mesh too coarse for it only blurs the waterline: it keeps its full rise to a metre or so of spacing.
    float sheetFade = 1.0 - smoothstep(6.0, 20.0, spacing);

    res.shift.y += swashLift * sheetFade;
    res.shift.xz += g.shoreDir * (swashSurge * sheetFade);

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
    float along = ShoreAlongPhase(absolute);
    float swellHeight = ShoreSwell(wind) * mix(0.3, 1.0, exposure);
    float detailFade = 1.0 - smoothstep(3.5, 24.0, pixel);

    ShoreDisplacementResult wave;

    wave.shift = vec3(0.0);
    wave.slope = vec2(0.0);
    wave.crest = 0.0;
    wave.breaker = 0.0;
    wave.foamTrail = 0.0;
    wave.energy = 0.0;

    if (offshore < ShoreZoneReach && offshore > -2.0 && exposure > 0.02) {

        // The pixel's footprint, not the mesh's, decides which trains the shading still resolves.
        AccumulateShoreTrain(offshore, max(depth, 0.0), along, g, swellHeight, 0, time, pixel, wave);
        AccumulateShoreTrain(offshore, max(depth, 0.0), along, g, swellHeight, 1, time, pixel, wave);

    }

    float swashLift;
    float swashVelocity;
    float swashSurge;

    EvaluateSwashMotion(offshore, along, g, exposure, swellHeight, time, swashLift, swashVelocity, swashSurge);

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
