// Wind-driven waves from the FFT cascades in oceanWaves; what a pixel cannot resolve folds into roughness so the glint survives from orbit.

// Must match OceanWaves.Patches, ReferenceWind, ResolvedShare and CopyTurn.
const vec3 WavePatches = vec3(287.3, 41.71, 6.317);
const float ReferenceWind = 10.0;
const float ResolvedShare = 0.75;
const float WaveCopyTurn = 0.55;

// Shortest wave in each cascade (OceanSpectrum.Cascades): a quarter of the next patch, then OceanSpectrum.ShortestWave.
const vec3 WaveShortest = vec3(41.71 / 4.0, 6.317 / 4.0, 0.22);

// A lake's short fetch and sheltered shores raise only short, low waves.
const float LakeFetch = 0.35;

struct OceanSurface {

    vec3 normal;
    float roughness;

    // Share of the surface covered by whitecaps.
    float foam;

    // 0..1 where a steep crest stands between the eye and the light, which glows with light scattered through it.
    float crest;

    // Wind at ten metres, in m/s.
    float wind;

};

// Wind over the water at a body-fixed direction: calm between weather systems, a gale under them, with gusts a few hundred kilometres across.
float SeaWind(vec3 direction) {

    float storm = sqrt(WeatherSystems(direction).a);
    float gusts = texture(cloudNoise, direction * 19.0 + vec3(0.41, 0.17, 0.83)).r;
    float regional = texture(cloudNoise, direction * 3.1 + vec3(0.09, 0.63, 0.27)).g;

    return mix(2.0, 17.0, smoothstep(0.15, 1.05, 0.55 * storm + 0.45 * gusts + 0.35 * regional));

}

// Mean square slope of a wind sea (Cox and Munk 1954); must match OceanSpectrum.SlopeVariance.
float SlopeVariance(float wind) {

    return 0.003 + 0.00512 * wind;

}

// Whitecap coverage of the open sea (Monahan and O'Muircheartaigh 1980).
float WhitecapCoverage(float wind) {

    return min(3.84e-6 * pow(wind, 3.41), 0.35);

}

// plane: body-fixed metres along waves[0] and waves[1] from the floating origin; position: body-fixed detail coordinates; up: the body-fixed vertical.
OceanSurface Ocean(vec2 plane, vec3 position, vec3 up, float time, float metresPerPixel, float fetch) {

    OceanSurface o;

    o.wind = SeaWind(up) * mix(0.6, 1.0, fetch);
    o.crest = 0.0;

    float variance = SlopeVariance(o.wind);
    float coverage = WhitecapCoverage(o.wind) * fetch;
    bool framed = frame.waves[2].w > 0.5 && int(frame.waves[2].z) == TerrainSlot();

    if (metresPerPixel >= 40.0 || !framed) {

        o.normal = up;
        o.roughness = pow(0.04 * 0.04 + variance, 0.25);
        o.foam = coverage;

        return o;

    }

    vec3 east = frame.waves[0].xyz;
    vec3 north = frame.waves[1].xyz;
    vec2 absolute = plane + vec2(frame.waves[0].w, frame.waves[1].w);
    float sea = clamp((o.wind - 2.0) / 15.0, 0.0, 1.0);

    // The cascades hold the reference sea; slopes scale with the square root of the slope variance.
    float amplitude = sqrt(variance / SlopeVariance(ReferenceWind));

    // A sea's dominant wave grows with the square of the wind and needs fetch: longer cascades wait for both.
    float dominant = 10.0 + 0.9 * o.wind * o.wind;
    vec3 grown = vec3(fetch * fetch * smoothstep(WaveShortest.x, WaveShortest.x * 4.0, dominant), fetch * smoothstep(WaveShortest.y, WaveShortest.y * 4.0, dominant), 1.0);

    // Two lookups per cascade, turned apart and mixed by a slow field that keeps the variance: neither patch's period survives the mix.
    vec2 heading = frame.waves[2].xy;
    vec2 turned = vec2(heading.x * cos(WaveCopyTurn) - heading.y * sin(WaveCopyTurn), heading.y * cos(WaveCopyTurn) + heading.x * sin(WaveCopyTurn));
    mat2 toA = mat2(heading.x, -heading.y, heading.y, heading.x);
    mat2 toB = mat2(turned.x, -turned.y, turned.y, turned.x);
    vec2 field = texture(cloudNoise, vec3(absolute * (1.0 / 1700.0), 0.37)).rg;
    float shareA = smoothstep(0.25, 0.75, field.x);
    float shareB = 1.0 - shareA;
    float keep = inversesqrt(shareA * shareA + shareB * shareB);

    // Wave groups: the longest cascade swells and fades over a few hundred metres.
    float groups = 0.7 + 0.6 * field.y;

    vec2 slope = vec2(0.0);
    float folds = 0.0;
    float lost = 0.0;

    for (int c = 0; c < 3; c++) {

        float patchVariance = texelFetch(oceanWaves, ivec3(0, 0, c), 0).a * amplitude * amplitude * grown[c] * grown[c];

        // A wave needs about three pixels to be drawn; below that only its slope variance remains.
        float resolved = 1.0 - smoothstep(0.12, 0.3, metresPerPixel / WaveShortest[c]);

        lost += patchVariance * (1.0 - resolved * resolved);

        if (resolved <= 0.0) {

            continue;

        }

        vec4 origin = frame.waves[3 + c];
        float slice = (float(c) + 0.5) / 3.0;
        vec4 a = texture(oceanWaves, vec3(origin.xy + toA * plane / WavePatches[c], slice));
        vec4 b = texture(oceanWaves, vec3(origin.zw + toB * plane / WavePatches[c], slice));
        float gain = amplitude * grown[c] * resolved * (c == 0 ? groups : 1.0);

        // Slopes come back from each lookup's turned frame to the plane's.
        slope += (shareA * (transpose(toA) * a.xy) + shareB * (transpose(toB) * b.xy)) * keep * gain;

        if (c < 2) {

            folds += (shareA * (1.0 - a.z) + shareB * (1.0 - b.z)) * keep * gain;

        }

    }

    vec3 slope3 = east * slope.x + north * slope.y;

    slope3 -= up * dot(slope3, up);
    o.normal = normalize(up - slope3);

    // GGX alpha squared grows by the unresolved slope variance, plus ripples shorter than any cascade; roughness is the square root of alpha.
    o.roughness = pow(0.04 * 0.04 + lost + 0.5 * (1.0 - ResolvedShare) * variance, 0.25);

    // Whitecaps break where the choppy crests fold over, then trail downwind as streaks that fade.
    vec3 downwind = east * heading.x + north * heading.y;
    vec3 crosswind = cross(up, downwind);
    vec3 streakPosition = position - downwind * (time * 0.6);
    float streaks = texture(cloudNoise, (crosswind * dot(streakPosition, crosswind) * 3.0 + downwind * dot(streakPosition, downwind) * 0.5 + up * dot(streakPosition, up)) * (1.0 / 23.0)).r;
    float bubbles = texture(cloudNoise, position * (1.0 / 3.7) + vec3(time * 0.02)).a;
    float threshold = mix(0.95, 0.55, coverage / 0.35);
    float breaking = smoothstep(threshold, threshold + 0.3, folds * (0.8 + 0.4 * streaks)) * (0.35 + 0.65 * smoothstep(0.3, 0.7, bubbles));
    float drawn = 1.0 - smoothstep(4.0, 30.0, metresPerPixel);

    o.foam = mix(coverage, breaking * step(3.5, o.wind), drawn);
    o.crest = clamp(folds * sea * 1.2, 0.0, 1.0) * drawn;

    return o;

}
