// Wind-driven waves from the FFT cascades in oceanWaves; what a pixel cannot resolve folds into roughness so the glint survives from orbit.

// Must match OceanWaves.Patches, ReferenceWind, ResolvedShare and CopyTurn.
const vec3 WavePatches = vec3(287.3, 41.71, 6.317);
const float ReferenceWind = 10.0;
const float ResolvedShare = 0.75;
const float WaveCopyTurn = 0.55;

// Must match OceanWaves.Levels.
const int WaveLevels = 9;

// Must match OceanWaves.Size and Cascades; the cascades' heights follow their slopes in the array.
const int WaveSize = 256;
const int WaveCascades = 3;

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

    // -1 in the troughs to 1 on the crests of the waves a pixel resolves, against the height a sea this windy runs to.
    float swell;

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

// How the cascades lie over a stretch of sea: each one's gain for the wind there, and the two lookups turned apart whose mix hides every patch's period.
struct WaveLayout {

    vec3 gains;
    mat2 toA;
    mat2 toB;

    // Shares of each lookup, scaled together so the mix keeps the variance.
    float shareA;
    float shareB;

};

WaveLayout LayWaves(vec2 plane, float wind, float fetch) {

    WaveLayout w;

    // The cascades hold the reference sea; slopes and heights scale with the square root of the slope variance.
    float amplitude = sqrt(SlopeVariance(wind) / SlopeVariance(ReferenceWind));

    // A sea's dominant wave grows with the square of the wind and needs fetch: longer cascades wait for both.
    float dominant = 10.0 + 0.9 * wind * wind;
    vec3 grown = vec3(fetch * fetch * smoothstep(WaveShortest.x, WaveShortest.x * 4.0, dominant), fetch * smoothstep(WaveShortest.y, WaveShortest.y * 4.0, dominant), 1.0);

    vec2 heading = frame.waves[2].xy;
    vec2 turned = vec2(heading.x * cos(WaveCopyTurn) - heading.y * sin(WaveCopyTurn), heading.y * cos(WaveCopyTurn) + heading.x * sin(WaveCopyTurn));
    vec2 absolute = plane + vec2(frame.waves[0].w, frame.waves[1].w);
    vec2 field = textureLod(cloudNoise, vec3(absolute * (1.0 / 1700.0), 0.37), 0.0).rg;
    float shareA = smoothstep(0.25, 0.75, field.x);
    float keep = inversesqrt(shareA * shareA + (1.0 - shareA) * (1.0 - shareA));

    w.toA = mat2(heading.x, -heading.y, heading.y, heading.x);
    w.toB = mat2(turned.x, -turned.y, turned.y, turned.x);
    w.shareA = shareA * keep;
    w.shareB = (1.0 - shareA) * keep;

    // Wave groups: the longest cascade swells and fades over a few hundred metres.
    w.gains = amplitude * grown * vec3(0.7 + 0.6 * field.y, 1.0, 1.0);

    return w;

}

bool WavesFramed() {

    return frame.waves[2].w > 0.5 && int(frame.waves[2].z) == TerrainSlot();

}

// Metres the sea stands above its mean, each cascade read at the level a mesh this coarse can carry, so vertices never alias a wave; the shortest cascade is always finer than any vertex.
float WaveHeight(vec2 plane, vec3 up, float spacing, float fetch) {

    if (!WavesFramed()) {

        return 0.0;

    }

    WaveLayout w = LayWaves(plane, SeaWind(up) * mix(0.6, 1.0, fetch), fetch);
    float height = 0.0;

    for (int c = 0; c < 2; c++) {

        float level = log2(max(2.0 * spacing * float(WaveSize) / WavePatches[c], 1.0));

        if (level >= float(WaveLevels - 1)) {

            continue;

        }

        vec4 origin = frame.waves[3 + c];
        float layer = float(c + WaveCascades);
        float a = textureLod(oceanWaves, vec3(origin.xy + w.toA * plane / WavePatches[c], layer), level).r;
        float b = textureLod(oceanWaves, vec3(origin.zw + w.toB * plane / WavePatches[c], layer), level).r;

        height += (w.shareA * a + w.shareB * b) * w.gains[c];

    }

    return height;

}

// A terrain vertex, at body-fixed position and depth metres under the water, heaved by the swell; shallows and lakes, shoaled or sheltered, stay flat.
vec3 HeaveSea(vec3 position, float depth) {

    if (depth <= 4.0) {

        return position;

    }

    vec3 world = (pc.model * vec4(position, 1.0)).xyz;
    vec3 fromOrigin = transpose(mat3(pc.model)) * world;
    vec2 plane = vec2(dot(fromOrigin, frame.waves[0].xyz), dot(fromOrigin, frame.waves[1].xyz));
    vec3 up = normalize(pc.center.xyz + position);

    // The quadtree keeps vertices within about a fiftieth of their distance apart.
    float spacing = distance(world, frame.cameraPosition.xyz) / 50.0;

    return position + up * WaveHeight(plane, up, spacing, 1.0) * smoothstep(4.0, 12.0, depth);

}

// plane: body-fixed metres along waves[0] and waves[1] from the floating origin, with its screen derivatives; position: body-fixed detail coordinates; up: the body-fixed vertical.
OceanSurface Ocean(vec2 plane, vec2 planeDx, vec2 planeDy, vec3 position, vec3 up, float time, float metresPerPixel, float fetch) {

    OceanSurface o;

    o.wind = SeaWind(up) * mix(0.6, 1.0, fetch);
    o.crest = 0.0;
    o.swell = 0.0;

    float variance = SlopeVariance(o.wind);
    float coverage = WhitecapCoverage(o.wind) * fetch;

    if (metresPerPixel >= 40.0 || !WavesFramed()) {

        o.normal = up;
        o.roughness = pow(0.04 * 0.04 + variance, 0.25);
        o.foam = coverage;

        return o;

    }

    vec3 east = frame.waves[0].xyz;
    vec3 north = frame.waves[1].xyz;
    vec2 heading = frame.waves[2].xy;
    float sea = clamp((o.wind - 2.0) / 15.0, 0.0, 1.0);
    WaveLayout w = LayWaves(plane, o.wind, fetch);

    vec2 slope = vec2(0.0);
    float folds = 0.0;
    float lost = 0.0;
    float height = 0.0;

    for (int c = 0; c < 3; c++) {

        float gain = w.gains[c];

        // A patch smaller than a pixel leaves only its slope variance, read from its last level.
        if (metresPerPixel >= WavePatches[c] * 0.5) {

            lost += texelFetch(oceanWaves, ivec3(0, 0, c), WaveLevels - 1).a * gain * gain;

            continue;

        }

        // Explicit gradients keep the filter anisotropic along grazing views, and defined inside the loop.
        vec2 dx = planeDx / WavePatches[c];
        vec2 dy = planeDy / WavePatches[c];
        vec4 origin = frame.waves[3 + c];
        vec2 uvA = origin.xy + w.toA * plane / WavePatches[c];
        vec2 uvB = origin.zw + w.toB * plane / WavePatches[c];
        vec4 a = textureGrad(oceanWaves, vec3(uvA, float(c)), w.toA * dx, w.toA * dy);
        vec4 b = textureGrad(oceanWaves, vec3(uvB, float(c)), w.toB * dx, w.toB * dy);

        // Slopes come back from each lookup's turned frame to the plane's.
        slope += (w.shareA * (transpose(w.toA) * a.xy) + w.shareB * (transpose(w.toB) * b.xy)) * gain;

        // The filter averaged away the slopes the pixel spans; what it hid comes back as roughness (LEAN mapping).
        float hidden = w.shareA * w.shareA * max(a.w - dot(a.xy, a.xy), 0.0) + w.shareB * w.shareB * max(b.w - dot(b.xy, b.xy), 0.0);

        lost += hidden * gain * gain;

        if (c < 2) {

            folds += (w.shareA * (1.0 - a.z) + w.shareB * (1.0 - b.z)) * gain;

            float layer = float(c + WaveCascades);

            height += (w.shareA * textureGrad(oceanWaves, vec3(uvA, layer), w.toA * dx, w.toA * dy).r + w.shareB * textureGrad(oceanWaves, vec3(uvB, layer), w.toB * dx, w.toB * dy).r) * gain;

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

    // Half the significant height of a grown sea, about 0.022 wind squared (Pierson and Moskowitz).
    o.swell = clamp(height / (0.2 + 0.011 * o.wind * o.wind), -1.0, 1.0);

    return o;

}

// Surf on an exposed shore, offshore in metres from the waterline: breakers parallel to the beach march up it, whitewater trailing each, with swash lace at the waterline. x foam, y how stirred the water is.
vec2 SurfFoam(float offshore, float depth, float exposure, vec3 position, float time, float wind, float metresPerPixel) {

    float swell = exposure * mix(0.45, 1.0, smoothstep(3.0, 12.0, wind));
    float zone = swell * (1.0 - smoothstep(35.0, 60.0 + 50.0 * swell, offshore));

    if (zone <= 0.0) {

        return vec2(0.0);

    }

    // Bends the lines along the shore, so sets arrive unevenly and never as ruled stripes.
    float warp = texture(cloudNoise, position * (1.0 / 256.0) + vec3(0.13, 0.71, 0.29)).r * 3.0 + texture(cloudNoise, position * (1.0 / 64.0)).g;
    // The fine lace averages out to grey once a pixel spans its holes, rather than sparkling.
    float fine = mix(texture(cloudNoise, position * (1.0 / 12.0) + vec3(0.0, time * 0.01, 0.0)).a, 0.5, smoothstep(0.5, 3.0, metresPerPixel));
    float lace = smoothstep(0.35, 0.75, fine * 0.6 + texture(cloudNoise, position * (1.0 / 40.0)).b * 0.6);

    // A phase rising with time carries each crest shoreward; the bore's foam trails seaward behind it.
    float f = fract(offshore / 16.0 + warp + time / 9.0);
    float whitewater = smoothstep(0.0, 0.02, f) * exp(-6.0 * f);
    float breakers = zone * (whitewater * (0.55 + 0.45 * lace) + 0.2 * lace);
    float swash = swell * (1.0 - smoothstep(0.05, 0.4, depth)) * (0.35 + 0.65 * lace) * (0.65 + 0.35 * sin(time * 0.8 + warp * 4.0));
    float drawn = 1.0 - smoothstep(2.0, 12.0, metresPerPixel);

    return vec2(mix(0.3 * zone, max(breakers, swash), drawn), zone);

}
