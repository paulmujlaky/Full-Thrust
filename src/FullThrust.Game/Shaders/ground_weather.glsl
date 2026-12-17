// Land wetness, rain puddles with animated drop/wind ripples, biome snow dusting, and arid dust film.

vec2 PuddleHash2(vec2 p) {

    uvec2 q = uvec2(ivec2(floor(p))) * uvec2(1664525u, 1013904223u);

    q.x ^= q.y * 2246822519u;
    q.y ^= q.x * 3266489917u;
    q ^= q >> 15u;

    return vec2(q & 0xFFFFu) / 65535.0;

}

// Expanding concentric raindrop ripple rings in 2D local puddle coordinates; returns tangent-space height slope (dH/dx, dH/dy).
vec2 PuddleDropLayer(vec2 coord, float time, float rate, float scale) {

    vec2 p = coord * scale;
    vec2 cell = floor(p);
    vec2 frac = p - cell;
    vec2 slope = vec2(0.0);

    for (int y = -1; y <= 1; y++) {

        for (int x = -1; x <= 1; x++) {

            vec2 neighbor = cell + vec2(float(x), float(y));
            vec2 rnd = PuddleHash2(neighbor);

            // Only a fraction of cells fire per cycle, scaled by live rain rate.
            float cycle = 0.85 + 0.75 * rnd.x;
            float phase = fract(time / cycle + rnd.y);
            float spawnRoll = fract(rnd.x * 13.7 + floor(time / cycle + rnd.y) * 0.371);

            if (spawnRoll > rate) {

                continue;

            }

            vec2 center = vec2(float(x), float(y)) + 0.18 + 0.64 * PuddleHash2(neighbor + floor(time / cycle + rnd.y) * 19.0);
            vec2 delta = frac - center;
            float dist = length(delta);
            float radius = phase * 1.05;
            float ringDist = dist - radius;

            // Two-crest capillary wave packet that widens and decays as it spreads, so rings from neighbouring cells overlap and interfere.
            float spreadWidth = mix(150.0, 60.0, phase);
            float envelope = exp(-ringDist * ringDist * spreadWidth) * (1.0 - phase) * (1.0 - phase) * smoothstep(0.0, 0.05, phase) * smoothstep(0.01, 0.06, dist);

            if (envelope > 1e-4) {

                float wave = cos(ringDist * mix(46.0, 30.0, phase)) * envelope;

                slope += (delta / max(dist, 1e-3)) * wave;

            }

            // The impact crater and rebound jet, for the first instant of each drop.
            float crown = exp(-dist * dist * 900.0) * (1.0 - smoothstep(0.0, 0.12, phase));

            slope += delta * crown * 60.0;

        }

    }

    return slope;

}

// Applies dynamic biome ground weather to a terrain surface: wetness darkening, pooling puddles with drop & wind ripples, fresh snow dusting, and dust film.
void ApplyGroundWeather(
    inout Surface s,
    inout vec3 n,
    vec3 worldPos,
    vec3 detailPos,
    vec3 up,
    vec3 bodyUp,
    mat3 modelBasis,
    float tilt,
    float reliefD,
    float patchy,
    float shore,
    float forestShare,
    float snowWeight,
    float sandWeight,
    float rockWeight,
    float metresPerPixel,
    bool weathered) {

    if (!weathered) {

        return;

    }

    float wetness = WeatherWetness();
    float puddleFill = WeatherPuddleFill();
    float snowCover = WeatherSnowCover();
    float dustFilm = WeatherDustFilm();

    // Spatial variation from the weather map so puddles and wetness form naturally beneath rain patches.
    float localRain = LocalWeather().w;
    float rainTime = weather.keyframe.y;
    float puddleScale = max(weather.keyframe.z, 0.25);

    // 1. Dynamic snow dusting: strictly gated to freezing terrain (or local Blizzard override region) so warm ground never turns white.
    if (snowCover > 0.02 && shore > 0.15) {

        float localTemp = ClimateLayer0(bodyUp).g;
        float coldGround = 1.0 - smoothstep(-2.0, 2.5, localTemp);
        float forcedBlizzard = step(0.5, WeatherSnowFraction()) * (1.0 - smoothstep(20000.0, 80000.0, length(worldPos - frame.cameraPosition.xyz)));
        float snowAllowed = max(coldGround, forcedBlizzard);

        if (snowAllowed > 0.01) {

            float snowNoise = DetailNoise(18.0, 73.0, metresPerPixel) * 0.6 + DetailNoise(4.5, 91.0, metresPerPixel) * 0.4;
            float slopeHold = 1.0 - smoothstep(0.14, 0.34, tilt - 0.05 * snowNoise);
            float dustMask = smoothstep(0.54 - 0.44 * snowCover, 0.80 - 0.34 * snowCover, snowNoise - 0.35 * reliefD) * slopeHold * (1.0 - 0.55 * forestShare);
            float freshSnow = clamp(dustMask * snowCover * snowAllowed * (1.0 - snowWeight), 0.0, 1.0);

            if (freshSnow > 0.005) {

                s.albedo = mix(s.albedo, vec3(0.84, 0.88, 0.93), freshSnow * 0.9);
                s.roughness = mix(s.roughness, 0.48, freshSnow * 0.75);

            }

        }

    }

    // 2. Arid desert dust film during sandstorms.
    if (dustFilm > 0.02 && shore > 0.2) {

        float dustNoise = DetailNoise(36.0, 51.0, metresPerPixel) * 0.65 + DetailNoise(8.0, 67.0, metresPerPixel) * 0.35;
        float settle = (1.0 - smoothstep(0.16, 0.42, tilt)) * dustFilm * (0.45 + 0.55 * dustNoise) * (1.0 - wetness);

        s.albedo = mix(s.albedo, vec3(0.42, 0.31, 0.20), settle * 0.45);
        s.roughness = mix(s.roughness, max(s.roughness, 0.92), settle * 0.6);

    }

    // 3. Rain wetness and land puddles.
    if (wetness <= 0.01 || shore < 0.25) {

        return;

    }

    // Pools grow and merge as they fill, until the heaviest rain leaves sheet water on flat ground; the larger ones stay visible further out.
    float flood = smoothstep(0.35, 1.0, puddleFill);
    float rainFade = 1.0 - smoothstep(mix(1.2, 3.0, flood), mix(12.0, 40.0, flood), metresPerPixel);
    float drySandDrain = 1.0 - 0.65 * sandWeight;
    float snowSuppress = 1.0 - smoothstep(0.15, 0.55, snowWeight);
    float effectiveWet = wetness * snowSuppress * (1.0 - 0.35 * forestShare);

    // Porous soil, grass, and gravel darken strongly when soaked; smooth rock glosses over.
    float porosity = clamp(mix(0.82, 0.38, rockWeight) * (1.0 - 0.3 * sandWeight), 0.2, 0.95);
    float dampMottle = 0.75 + 0.25 * DetailNoise(22.0, 11.0, metresPerPixel);
    float damp = clamp(effectiveWet * dampMottle, 0.0, 1.0);

    s.albedo *= mix(1.0, mix(0.82, 0.46, porosity), damp);
    s.roughness = mix(s.roughness, min(s.roughness, 0.24), damp * 0.72 * rainFade);

    if (puddleFill <= 0.02 || rainFade <= 0.01) {

        return;

    }

    // Puddles pool only on flat or gently sloped terrain hollows, never on steep hillsides; the soft edge keeps the mesh's facets out of their outlines.
    float flatness = 1.0 - smoothstep(0.015, 0.16, tilt);

    if (flatness <= 0.005) {

        return;

    }

    // Fixed basins that only fill: the rising water line spreads the pools and, past the middle, joins them into standing sheets. Rescaling the basins with the fill instead reshaped every puddle as it filled or drained.
    float macroWavelength = 40.0 / puddleScale;
    float midWavelength = 11.0 / puddleScale;
    float macroBasin = DetailNoise(macroWavelength, 3.0, metresPerPixel) - 0.5;
    float midBasin = DetailNoise(midWavelength, 17.0, metresPerPixel) - 0.5;
    float fineBasin = DetailNoise(2.4 / puddleScale, 43.0, metresPerPixel) - 0.5;
    // Summed value noise huddles round its mean, so the field is stretched back out before the fill threshold cuts it, by as much as the octaves a pixel still resolves have lost; otherwise each octave's fade with distance drew a ring where pools grew or shrank.
    float macroShown = 0.45 * (1.0 - smoothstep(0.25 * macroWavelength, 0.5 * macroWavelength, metresPerPixel));
    float midShown = 0.38 * (1.0 - smoothstep(0.25 * midWavelength, 0.5 * midWavelength, metresPerPixel));
    float stretch = 1.6 * 0.589 / max(sqrt(macroShown * macroShown + midShown * midShown), 0.2);
    float basinField = 0.5 + (macroBasin * 0.45 + midBasin * 0.38) * stretch + fineBasin * 0.12 - reliefD * 0.4 - patchy * 0.12;

    float puddleSupply = clamp(puddleFill * flatness * snowSuppress * drySandDrain * (1.0 - 0.35 * forestShare), 0.0, 1.0);
    float threshold = mix(0.76, 0.53, puddleSupply) - 0.2 * flood * puddleSupply;
    float puddleDepth = clamp((basinField - threshold) / 0.15, 0.0, 1.0);
    float puddle = smoothstep(0.0, 0.6, puddleDepth) * rainFade;

    // Dark saturated water-line rim clinging around every puddle perimeter.
    float wetRim = smoothstep(-0.14, 0.04, basinField - threshold) * (1.0 - puddle) * puddleSupply * rainFade;

    s.albedo *= 1.0 - 0.34 * wetRim;
    s.roughness = mix(s.roughness, 0.18, wetRim * 0.8);

    if (puddle <= 0.005) {

        return;

    }

    // Level water normal with animated raindrop ripple rings and subtle wind-blown capillary ripples.
    vec3 waterNormal = up;
    float rippleFade = 1.0 - smoothstep(0.1, 1.1, metresPerPixel);

    if (rippleFade > 0.01) {

        vec3 sideBody = normalize(cross(bodyUp, abs(bodyUp.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
        vec3 fwdBody = cross(bodyUp, sideBody);
        vec2 localPlane = vec2(dot(detailPos, sideBody), dot(detailPos, fwdBody));
        vec3 sideAxis = normalize(modelBasis * sideBody);
        vec3 fwdAxis = normalize(modelBasis * fwdBody);
        vec2 rippleSlope = vec2(0.0);

        float dropRate = clamp(localRain * (1.0 - WeatherSnowFraction()) * (1.0 - WeatherDustFraction()), 0.0, 1.0);

        // Heavy rain lands hundreds of drops a square metre a second: three sizes of cell keep every patch of water busy.
        if (dropRate > 0.03) {

            float busy = clamp(dropRate * 1.3, 0.0, 1.0);

            rippleSlope += PuddleDropLayer(localPlane, rainTime, busy, 3.4) * 0.07;
            rippleSlope += PuddleDropLayer(localPlane + vec2(17.3, 9.1), rainTime * 1.18, busy * 0.9, 1.8) * 0.085;

            if (rippleFade > 0.5) {

                rippleSlope += PuddleDropLayer(localPlane + vec2(-5.7, 31.4), rainTime * 0.93, busy * 0.8, 0.95) * 0.07;

            }

        }

        vec3 windVec = WeatherWind();
        float windSpeed = length(windVec);

        if (windSpeed > 2.5) {

            vec2 windDir = normalize(vec2(dot(windVec, sideAxis), dot(windVec, fwdAxis)) + vec2(1e-4, 0.0));
            float phase1 = dot(localPlane, windDir) * 14.0 - rainTime * (3.0 + windSpeed * 0.28);
            float phase2 = dot(localPlane, vec2(-windDir.y, windDir.x)) * 8.5 + dot(localPlane, windDir) * 19.0 - rainTime * 4.2;
            float windGain = clamp((windSpeed - 2.5) / 14.0, 0.0, 1.0) * 0.018 * puddleDepth;

            rippleSlope += windDir * (sin(phase1) + 0.5 * cos(phase2)) * windGain;

        }

        rippleSlope *= rippleFade * puddle;
        waterNormal = normalize(up - sideAxis * rippleSlope.x - fwdAxis * rippleSlope.y);

    }

    // Submerged puddle floor darkens from water absorption while surface reflects sky, clouds, and lightning crisply.
    s.albedo = mix(s.albedo, s.albedo * vec3(0.56, 0.58, 0.60), puddle * (0.55 + 0.45 * puddleDepth));
    s.reflectance = mix(s.reflectance, 0.02, puddle);
    s.roughness = mix(s.roughness, mix(0.065, 0.022, puddleDepth), puddle);
    n = normalize(mix(n, waterNormal, puddle));

}
