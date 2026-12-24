// Wind-driven waves from the FFT cascades in oceanWaves and the light water returns, shared by the ocean surface and the lakes; what a pixel cannot resolve folds into roughness so the glint survives from orbit.

// Must match OceanWaves.Patches, ResolvedShare and CopyTurn.
const vec4 WavePatches = vec4(5471.0, 389.3, 27.83, 1.987);
const float ResolvedShare = 0.85;
const float WaveCopyTurn = 0.55;

// Must match OceanWaves.Size, Levels and Cascades; each cascade's surface, displacement and last frame's displacement sit in that order of layer groups.
const int WaveSize = 256;
const int WaveLevels = 9;
const int WaveCascades = 4;
const int SurfaceLayer = 0;
const int DisplacementLayer = 4;
const int PreviousLayer = 8;

// The wavelength each cascade's energy centres on, which needs about a twelfth of it in depth to run unhindered.
const vec4 WaveTypical = vec4(160.0, 30.0, 2.5, 0.2);

// How much of each cascade's breaking shows as foam: mid-scale crests carry crisp heads instead of Cascade 0's 21 m blobs.
const vec4 WhitecapShare = vec4(0.58, 0.95, 0.48, 0.0);

// A lake's short fetch and sheltered shores raise only short, low waves.
const float LakeFetch = 0.35;


// Florida's lakes and lagoons drain swamps: tannins stain them dark tea over a bed of mud, the bed gone within a metre or two.
const vec3 TanninStain = vec3(0.45, 0.85, 1.7);
const vec3 TanninDeep = vec3(0.010, 0.012, 0.006);
const vec3 TanninShallow = vec3(0.030, 0.028, 0.014);

// Sand the breakers stir into the surf scatters light back pale green-tan.
const vec3 SurfSilt = vec3(0.055, 0.075, 0.06);

// Water's index of refraction, and the reflectance it gives at normal incidence.
const float WaterIor = 1.333;
const float WaterF0 = 0.02;

// Light lost per metre in clear sea water: absorption, red first, with a little scattering (Pope and Fry 1997, Smith and Baker 1981).
const vec3 ClearExtinction = vec3(0.40, 0.075, 0.045);

// What sediment stirred up in the surf and the shallows adds per metre.
const vec3 TurbidExtinction = vec3(0.55, 0.45, 0.5);

int OceanSlot() {

    return int(frame.waves[2].z);

}

// Fast 2D hash for crisp open-sea whitecap froth and wind-aligned spume streaks.
float OceanHash2(ivec2 cell) {

    uvec2 v = uvec2(cell) * uvec2(1664525u, 1013904223u);

    v.x += v.y * 2246822519u;
    v.y += v.x * 3266489917u;
    v ^= v >> 16u;
    v.x += v.y * 668265263u;

    return float(v.x & 0xFFFFu) / 65535.0;

}

float OceanNoise2(vec2 p) {

    ivec2 i = ivec2(floor(p));
    vec2 f = p - vec2(i);
    vec2 u = f * f * (3.0 - 2.0 * f);

    float a = OceanHash2(i);
    float b = OceanHash2(i + ivec2(1, 0));
    float c = OceanHash2(i + ivec2(0, 1));
    float d = OceanHash2(i + ivec2(1, 1));

    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);

}

// Integer hash of a lattice point (pcg3d): the sea's fine patterns come from it rather than from the tiling noise volume, whose period of a few metres prints a grid across the water.
uvec3 SeaHash(ivec3 cell) {

    uvec3 v = uvec3(cell) * 1664525u + 1013904223u;

    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;

    return v;

}

// Gradient noise about 0.5 at p in lattice cells, never repeating.
float SeaNoise(vec3 p) {

    ivec3 i = ivec3(floor(p));
    vec3 f = p - vec3(i);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float result = 0.0;

    for (int z = 0; z < 2; z++) {

        for (int y = 0; y < 2; y++) {

            for (int x = 0; x < 2; x++) {

                ivec3 corner = ivec3(x, y, z);
                vec3 gradient = vec3(SeaHash(i + corner) & 0xFFFFu) / 32767.5 - 1.0;
                vec3 w = mix(1.0 - u, u, vec3(corner));

                result += dot(gradient, f - vec3(corner)) * w.x * w.y * w.z;

            }

        }

    }

    return clamp(0.5 + 0.7 * result, 0.0, 1.0);

}

// A net of drifting cells, p in cells: how far p lies inside its cell from the nearest edge (F2 - F1), so the edges draw thin lines.
float SeaCells(vec2 p, float time) {

    ivec2 cell = ivec2(floor(p));
    vec2 f = p - vec2(cell);
    float first = 8.0;
    float second = 8.0;

    for (int y = -1; y <= 1; y++) {

        for (int x = -1; x <= 1; x++) {

            ivec2 offset = ivec2(x, y);
            vec3 h = vec3(SeaHash(ivec3(cell + offset, 7)) & 0xFFFFu) / 65535.0;

            // Each point circles its own centre, so the net writhes rather than slides.
            float phase = time * (0.7 + 0.6 * h.z);
            vec2 point = vec2(offset) + 0.5 + 0.32 * vec2(cos(phase + 6.2832 * h.x), sin(phase * 0.9 + 6.2832 * h.y));
            float d = length(point - f);

            second = d < first ? first : min(second, d);
            first = min(first, d);

        }

    }

    return second - first;

}

// A render-local direction in the sea's body frame.
vec3 OceanBodyDirection(vec3 world) {

    return QuaternionRotate(frame.waves[9], world);

}

// Body-frame metres along the wave frame's east and north from the floating origin.
vec2 WavePlane(vec3 world) {

    return vec2(dot(world, frame.waves[0].xyz), dot(world, frame.waves[1].xyz));

}

// Plane metres counted from the wave frame's anchor rather than the floating origin, so patterns hold still on the body.
vec2 AnchoredPlane(vec2 plane) {

    return plane + vec2(frame.waves[0].w, frame.waves[1].w);

}

// Wind over the water at a body-fixed direction: calm between weather systems, a gale under them, with gusts a few hundred kilometres across.
float SeaWind(vec3 direction) {

    float storm = sqrt(max(0.6 * textureLod(weatherMap, direction, 0.0).b, textureLod(stormMap, direction, 0.0).g));
    float gusts = textureLod(cloudNoise, direction * 19.0 + vec3(0.41, 0.17, 0.83), 0.0).r;
    float regional = textureLod(cloudNoise, direction * 3.1 + vec3(0.09, 0.63, 0.27), 0.0).g;

    return mix(2.0, 17.0, smoothstep(0.15, 1.05, 0.55 * storm + 0.45 * gusts + 0.35 * regional));

}

// The weather's wind at the camera, which the spectrum was built for, varying with the sea's regions away from it.
float OceanWind(vec3 bodyUp) {

    vec3 camera = OceanBodyDirection(frame.waves[7].xyz);

    return frame.waves[8].y * SeaWind(bodyUp) / SeaWind(camera);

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

    vec4 gains;
    mat2 toA;
    mat2 toB;

    // Shares of each lookup, scaled together so the mix keeps the variance.
    float shareA;
    float shareB;

};

WaveLayout LayWaves(vec2 plane, float wind, float fetch) {

    WaveLayout w;

    // The spectrum holds the sea at the camera's wind; slopes and heights scale with the square root of the slope variance.
    float amplitude = sqrt(SlopeVariance(wind) / SlopeVariance(max(frame.waves[8].y, 0.5)));

    // A short fetch raises only short waves.
    vec4 grown = vec4(fetch * fetch * fetch, fetch * fetch, fetch, 1.0);

    vec2 heading = frame.waves[2].xy;
    vec2 turned = vec2(heading.x * cos(WaveCopyTurn) - heading.y * sin(WaveCopyTurn), heading.y * cos(WaveCopyTurn) + heading.x * sin(WaveCopyTurn));
    vec2 absolute = plane + vec2(frame.waves[0].w, frame.waves[1].w);

    // Neither lookup ever stands alone: a single copy shows its patch's period as a grid, worst near a shore where only the short cascades are left.
    float shareA = clamp(0.5 + (SeaNoise(vec3(absolute * (1.0 / 1700.0), 0.37)) - 0.5) * 1.6, 0.2, 0.8);
    float groups = SeaNoise(vec3(absolute * (1.0 / 2300.0), 5.81));
    float keep = inversesqrt(shareA * shareA + (1.0 - shareA) * (1.0 - shareA));

    w.toA = mat2(heading.x, -heading.y, heading.y, heading.x);
    w.toB = mat2(turned.x, -turned.y, turned.y, turned.x);
    w.shareA = shareA * keep;
    w.shareB = (1.0 - shareA) * keep;

    // Wave groups: the swell rises and fades over a few kilometres.
    w.gains = amplitude * grown * vec4(0.7 + 0.6 * groups, 1.0, 1.0, 1.0);

    return w;

}

vec3 WaveUvA(WaveLayout w, vec2 plane, int c) {

    return vec3(frame.waves[3 + c].xy + w.toA * plane / WavePatches[c], float(c));

}

vec3 WaveUvB(WaveLayout w, vec2 plane, int c) {

    return vec3(frame.waves[3 + c].zw + w.toB * plane / WavePatches[c], float(c));

}

// Gain of each cascade over water depth metres deep, and exposure 0 to 1 to the open sea: long waves need deep water and an open fetch to reach a shore.
vec4 DepthGains(float depth, float exposure) {

    vec4 room = smoothstep(vec4(0.0), WaveTypical / 12.0, vec4(depth));

    return room * vec4(exposure, mix(0.25, 1.0, exposure), 1.0, 1.0);

}

// Displacement at plane along east, up and north in metres, from one layer group, each cascade read at the level a mesh this coarse can carry, so vertices never alias a wave.
vec3 WaveDisplacement(WaveLayout w, vec2 plane, float spacing, vec4 depthGains, int layer) {

    vec2 horizontal = vec2(0.0);
    float height = 0.0;

    for (int c = 0; c < WaveCascades; c++) {

        float level = log2(max(2.0 * spacing * float(WaveSize) / WavePatches[c], 1.0));
        float gain = w.gains[c] * depthGains[c];

        if (level >= float(WaveLevels - 1) || gain <= 0.0) {

            continue;

        }

        vec3 uvA = WaveUvA(w, plane, c);
        vec3 uvB = WaveUvB(w, plane, c);
        vec3 a = textureLod(oceanWaves, vec3(uvA.xy, uvA.z + float(layer)), level).xyz;
        vec3 b = textureLod(oceanWaves, vec3(uvB.xy, uvB.z + float(layer)), level).xyz;

        // Shifts come back from each lookup's turned frame to the plane's.
        horizontal += (w.shareA * (transpose(w.toA) * a.xz) + w.shareB * (transpose(w.toB) * b.xz)) * gain;
        height += (w.shareA * a.y + w.shareB * b.y) * gain;

    }

    return vec3(horizontal.x, height, horizontal.y);

}

struct WaterSurface {

    vec3 normal;
    float roughness;

    // Share of the surface white with foam from breaking crests.
    float foam;

    // 0 to 1 where crests crowd and sharpen, thin enough for light to shine through.
    float crest;

    // Subtle 3D relief shading multiplier for thick breaking surf rollers.
    float foamShade;

};

// The surface's normal, roughness and whitecaps at plane, filtered over the pixel's footprint (dx, dy); east, north and up in render-local axes.
WaterSurface SampleWaves(WaveLayout w, vec2 plane, vec2 dx, vec2 dy, vec4 depthGains, vec3 up, float wind, float fetch) {

    WaterSurface s;

    vec2 slope = vec2(0.0);
    float lost = 0.0;
    float folds = 0.0;
    float foam = 0.0;
    float footprint = sqrt(length(dx) * length(dy));
    float weightA = w.shareA / (w.shareA + w.shareB);

    for (int c = 0; c < WaveCascades; c++) {

        float gain = w.gains[c] * depthGains[c];

        if (gain <= 0.0) {

            continue;

        }

        // A patch smaller than a pixel leaves only its slope variance, read from its last level.
        if (footprint >= WavePatches[c] * 0.5) {

            lost += texelFetch(oceanWaves, ivec3(0, 0, SurfaceLayer + c), WaveLevels - 1).a * gain * gain;

            continue;

        }

        // Explicit gradients keep the filter anisotropic along grazing views, and defined inside the loop.
        vec2 ddx = dx / WavePatches[c];
        vec2 ddy = dy / WavePatches[c];
        vec3 uvA = WaveUvA(w, plane, c);
        vec3 uvB = WaveUvB(w, plane, c);
        vec4 a = textureGrad(oceanWaves, uvA, w.toA * ddx, w.toA * ddy);
        vec4 b = textureGrad(oceanWaves, uvB, w.toB * ddx, w.toB * ddy);

        slope += (w.shareA * (transpose(w.toA) * a.xy) + w.shareB * (transpose(w.toB) * b.xy)) * gain;

        // The filter averaged away the slopes the pixel spans; what it hid comes back as roughness (LEAN mapping).
        float hidden = w.shareA * w.shareA * max(a.w - dot(a.xy, a.xy), 0.0) + w.shareB * w.shareB * max(b.w - dot(b.xy, b.xy), 0.0);

        lost += hidden * gain * gain;

        // Only grown waves long enough to break as whitecaps leave foam; the shortest cascades, and a lake's stunted ones, only crowd their crests.
        if (c < 3 && gain > 0.5) {

            folds += (weightA * (1.0 - a.z) + (1.0 - weightA) * (1.0 - b.z)) * gain;

            float caps = weightA * textureGrad(oceanWaves, vec3(uvA.xy, uvA.z + float(DisplacementLayer)), w.toA * ddx, w.toA * ddy).w + (1.0 - weightA) * textureGrad(oceanWaves, vec3(uvB.xy, uvB.z + float(DisplacementLayer)), w.toB * ddx, w.toB * ddy).w;

            foam = 1.0 - (1.0 - foam) * (1.0 - clamp(caps * min(gain, 1.0) * WhitecapShare[c], 0.0, 1.0));

        }

    }

    vec3 slope3 = frame.waves[0].xyz * slope.x + frame.waves[1].xyz * slope.y;

    slope3 -= up * dot(slope3, up);
    s.normal = normalize(up - slope3);

    // GGX alpha squared grows by the unresolved slope variance, plus ripples shorter than any cascade; roughness is the square root of alpha.
    s.roughness = pow(0.02 * 0.02 + lost + 0.5 * (1.0 - ResolvedShare) * SlopeVariance(wind), 0.25);

    // Foam already averaged over the pixel holds the coverage; past the last cascade only the whitecap statistics remain.
    float resolved = 1.0 - smoothstep(WavePatches[2] * 0.2, WavePatches[1] * 0.5, footprint);
    float openFoam = foam;
    float openShade = 1.0;

    // Break up smooth FFT whitecap blobs into ragged aerated froth and downwind Langmuir spume streaks in rough seas.
    float detailFade = 1.0 - smoothstep(0.6, 12.0, footprint);
    float roughWind = smoothstep(7.5, 19.0, wind) * fetch;

    if (detailFade > 0.005 && (openFoam > 0.008 || roughWind > 0.02)) {

        vec2 absolute = AnchoredPlane(plane);
        vec2 windDir = frame.waves[2].xy;
        vec2 crossDir = vec2(-windDir.y, windDir.x);
        float time = frame.exposure.w;

        // Drift foam slowly downwind so breaking crests shed trailing bubble wakes and windrows.
        vec2 drifted = absolute - windDir * (time * (0.35 + 0.06 * wind));
        vec2 windFrame = vec2(dot(drifted, windDir), dot(drifted, crossDir));
        float fineFade = 1.0 - smoothstep(0.18, 2.2, footprint);

        float warp = (OceanNoise2(windFrame * vec2(0.08, 0.22) + vec2(3.1, 7.4)) - 0.5) * 4.2;
        vec2 frothP = windFrame + vec2(warp * 0.35, warp);

        float bubbleMid = OceanNoise2(frothP * vec2(0.32, 0.58) + vec2(11.3, 1.7));
        float bubbleFine = mix(0.5, OceanNoise2(frothP * vec2(1.35, 1.85) + vec2(5.2, 19.8)), fineFade);
        float ridge = pow(clamp(1.0 - abs(bubbleFine * 2.0 - 1.0), 0.0, 1.0), 2.8);
        float frothPattern = clamp(bubbleMid * 0.52 + bubbleFine * 0.32 + ridge * 0.36, 0.0, 1.0);

        // Carve crisp ragged breaking heads out of coarse FFT foam so whitecaps read as frothy turbulence, not blurry spots.
        float headFoam = smoothstep(0.24, 0.82, openFoam * (0.58 + 0.92 * frothPattern) - (1.0 - frothPattern) * 0.22);
        float laceTrail = smoothstep(0.10, 0.65, openFoam) * smoothstep(0.38, 0.86, ridge * 0.72 + bubbleMid * 0.42) * 0.52;
        float detailedCaps = max(headFoam * 0.92, laceTrail);

        // A breaking crest runs on downwind faster than the foam it sheds drifts, so a rough sea is streaked behind its whitecaps: the foam here is what cascade 1's crests shed on their way past, their whitecaps averaged over a stretch downwind by one lookup the anisotropic filter draws out along the wind. Ridges of stretched value noise drew thin lines across open water instead, kinked wherever its lattice showed.
        float spume = 0.0;
        float trailGain = w.gains[1] * depthGains[1];

        if (roughWind > 0.02 && trailGain > 0.5) {

            float trailLength = mix(6.0, 24.0, roughWind);
            vec2 behind = plane + windDir * (0.5 * trailLength);
            vec2 along = windDir * (trailLength / WavePatches[1]);
            vec2 across = crossDir * (max(footprint, 0.4) / WavePatches[1]);
            vec3 trailA = WaveUvA(w, behind, 1);
            vec3 trailB = WaveUvB(w, behind, 1);
            float shed = weightA * textureGrad(oceanWaves, vec3(trailA.xy, trailA.z + float(DisplacementLayer)), w.toA * along, w.toA * across).w + (1.0 - weightA) * textureGrad(oceanWaves, vec3(trailB.xy, trailB.z + float(DisplacementLayer)), w.toB * along, w.toB * across).w;

            // Windrows gather the foam into soft lanes along the wind, tens of metres apart.
            float windrow = smoothstep(0.3, 0.8, OceanNoise2(vec2(windFrame.x * 0.008, windFrame.y * 0.06 + warp * 0.05) + vec2(0.0, 23.7)));

            spume = roughWind * smoothstep(0.04, 0.4, shed * min(trailGain, 1.0)) * mix(0.45, 1.0, windrow) * (0.4 + 0.6 * frothPattern) * 0.55;

        }

        openFoam = mix(openFoam, clamp(max(detailedCaps, spume), 0.0, 0.95), detailFade);
        openShade = mix(1.0, mix(0.84, 1.12, frothPattern), detailFade * clamp(openFoam * 1.4, 0.0, 1.0));

    }

    s.foam = mix(WhitecapCoverage(wind) * fetch, openFoam, resolved);
    s.crest = clamp(folds * 1.5, 0.0, 1.0) * resolved;
    s.foamShade = openShade;

    return s;

}

// What lies under a stretch of water and how its light reaches the eye.
struct WaterVolume {

    // Radiance of the bed along the refracted view, lit as if no water stood over it; or its albedo, for the light to be worked out here.
    vec3 bed;
    vec3 bedAlbedo;

    // Metres the refracted view runs through water to the bed, and metres of water standing over the bed, which sunlight crosses on its way down.
    float path;
    float depth;

    // 0 for clear blue water to 1 for water clouded with sediment.
    float turbidity;

    // Extinction per metre from matter dissolved in the water: tannins steep a lake brown.
    vec3 stain;

    // Light the deep water sends back up per unit of light entering it: the body's deep and shallow water colours.
    vec3 deepColor;
    vec3 shallowColor;

};

// How a cascade's slope changes over stride metres east and north, from one lookup turned by to: the columns of the surface's curvature, read at the mip level that blurs the waves as much as the step.
mat2 SlopeChange(mat2 to, vec3 uv, float stride, float size, float level) {

    vec2 across = to * vec2(stride / size, 0.0);
    vec2 along = to * vec2(0.0, stride / size);
    vec2 here = textureLod(oceanWaves, uv, level).xy;
    vec2 east = textureLod(oceanWaves, vec3(uv.xy + across, uv.z), level).xy;
    vec2 north = textureLod(oceanWaves, vec3(uv.xy + along, uv.z), level).xy;
    mat2 back = transpose(to);

    return mat2(back * (east - here), back * (north - here)) / stride;

}

// Sunlight focused onto the bed by the waves themselves: each ray bends by the slope where it enters, so the surface above is a lens and the bed sees its curvature. Where a crest focuses at this depth the light crowds into the bright curved net real caustics draw, and spreads thin between. plane is where the sun's ray entered, depth the metres of water and slant the ray's length per metre of depth. The sun's disc and the pixel's footprint blur the lens through the mip level its slopes are read at, so the net fades to plain light rather than sparkling.
float Caustics(WaveLayout w, vec2 plane, vec4 depthGains, float depth, float slant, float metresPerPixel) {

    // Metres a ray shifts sideways per unit of slope on its way down.
    float reach = depth * slant * (1.0 - 1.0 / WaterIor);

    // The sun's disc, half a degree across and narrowed by refraction, smears each focus over this much of the bed.
    float blur = max(depth * slant * 0.007, metresPerPixel);

    mat2 curvature = mat2(0.0);

    // The longest swell bends too gently to focus anything.
    for (int c = 1; c < WaveCascades; c++) {

        float gain = w.gains[c] * depthGains[c];
        float texel = WavePatches[c] / float(WaveSize);
        float level = log2(max(blur / texel, 1.0));

        if (gain <= 0.0 || level >= float(WaveLevels - 1)) {

            continue;

        }

        float stride = texel * exp2(level);

        curvature += (w.shareA * SlopeChange(w.toA, WaveUvA(w, plane, c), stride, WavePatches[c], level) + w.shareB * SlopeChange(w.toB, WaveUvB(w, plane, c), stride, WavePatches[c], level)) * gain;

    }

    // The bed's patch of light over the surface's patch that sent it: under a crest at its focal depth it shrinks to a line.
    float spread = determinant(mat2(1.0) + reach * curvature);

    // The sun's disc keeps a focus finite; past it a caustic is as bright as a few times the plain light.
    return 1.0 / max(abs(spread), 0.15);

}

// Fresnel's share averaged over facets the pixel cannot resolve, whose slopes spread by sigma along the view (Bruneton, Neyret and Holzschuch 2010): tilted towards the eye, they keep a grazing view under a mirror's reflectance.
float MeanFresnel(float nv, float sigma) {

    float spread = pow(1.0 - nv, 5.0 * exp(-2.69 * sigma)) / (1.0 + 22.7 * pow(sigma, 1.5));

    return mix(WaterF0, 1.0, clamp(spread, 0.0, 1.0));

}

// Roughness past which the drawn sky is read no blurrier: a coarser texel would straddle the horizon and take in the sea below it.
const float DrawnSkyRoughness = 0.22;

// Camera height above the sea in metres past which its view of the sky no longer stands for the water's.
const float DrawnSkyHeight = 2500.0;

// The sky along r as the frame drew it, clouds and their sunlit edges included, from the camera's probe; a is the share of the lookup that is open sky. Sky lies far enough off that the camera's view of it serves water anywhere in sight.
vec4 DrawnSky(vec3 r, vec3 up, float roughness) {

    if (lighting.probe.x < 0.5 || frame.waves[7].w >= DrawnSkyHeight) {

        return vec4(0.0);

    }

    float lod = ProbeLod(min(roughness, DrawnSkyRoughness));
    float span = 4.0 / lighting.probe.y * exp2(lod);
    vec3 skyward = normalize(r + up * max(0.5 * span - dot(r, up), 0.0));
    vec4 drawn = SampleProbe(skyward, lod);

    // A camera among or above the clouds sees their tops, or space, where the water sees their bases.
    float below = 1.0 - smoothstep(DrawnSkyHeight * 0.4, DrawnSkyHeight, frame.waves[7].w);

    return vec4(drawn.rgb * lighting.history.y, smoothstep(0.5, 0.9, drawn.a / lighting.probe.w) * below);

}

// A light's glint off every facet the pixel holds, per lux of it.
vec3 WaterGlint(vec3 n, vec3 v, vec3 l, float roughness, vec3 f0) {

    float nl = max(dot(n, l), 0.0);
    vec3 h = normalize(l + v);

    return DistributionGgx(max(dot(n, h), 0.0), roughness) * VisibilitySmithGgx(max(dot(n, v), 1e-4), nl, roughness) * FresnelSchlick(max(dot(v, h), 0.0), f0) * nl;

}

// Light leaving water towards v: the sky, scene and sun reflected by Fresnel's share, the bed seen through the water column with light scattered within it, sunlight shining through thin crests, and foam. shadow is the key light's visibility at the surface.
vec3 ShadeWater(WaterSurface surface, WaterVolume volume, vec3 p, vec3 up, vec3 v, float shadow) {

    vec3 n = surface.normal;
    float roughness = clamp(surface.roughness, 0.03, 1.0);
    float nv = max(dot(n, v), 1e-4);
    vec3 l = KeyLightDirection();
    vec3 key = KeyIlluminanceAt(p);
    vec3 secondaryDirection;
    vec3 secondary = SecondaryIlluminanceAt(p, secondaryDirection);
    vec3 f0 = vec3(WaterF0);

    // Reflections from waves turned away from the eye would see the sea itself; they skim the horizon instead.
    vec3 r = reflect(-v, n);

    r = normalize(r + up * max(0.02 - dot(r, up), 0.0));

    vec3 irradiance = AmbientIrradiance(p, up);
    vec3 sky = EnvironmentRadiance(p, r, roughness);

    CloudOvercast(p, up, key, irradiance, sky);

    vec3 eclipse = EclipseSkylight(p);

    irradiance *= eclipse;
    sky = mix(sky, irradiance / PI, roughness * roughness) * eclipse;

    // The analytic sky knows no cloud near the horizon, so far water mirrored a pale clear band under a cloudy sunset.
    vec4 drawn = DrawnSky(r, up, roughness);

    sky = mix(sky, drawn.rgb, drawn.a);

    // Roughness squared is the GGX width, whose square is the unresolved slope variance over both axes.
    float fresnel = MeanFresnel(nv, roughness * roughness * 0.7071);
    // The scene pyramid's coarse levels magnify into boxes under rough water: the scene stays sharp and the sky carries the blur.
    // From far off nothing that stands by the water shows in it.
    vec3 reflected = (distance(p, frame.cameraPosition.xyz) < 60000.0 ? SceneReflection(p, r, min(roughness, 0.12), sky) : sky) * fresnel;

    // The sun's glint off every facet the pixel holds, and the moon's.
    vec3 glint = WaterGlint(n, v, l, roughness, f0) * key * shadow;

    if (dot(secondary, vec3(1.0)) > 0.0) {

        glint += WaterGlint(n, v, secondaryDirection, roughness, f0) * secondary;

    }

    // Active lightning bolts and nearby engine plumes glint across the ocean waves.
    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 toLight = frame.lightPositions[i].xyz - p;
        float distSq = dot(toLight, toLight) + frame.lightPositions[i].w * frame.lightPositions[i].w;
        vec3 pl = toLight * inversesqrt(max(dot(toLight, toLight), 1e-6));

        if (dot(up, pl) > 0.0 && !PointLightFaint(i, distSq)) {

            float beam = BeamWeight(i, pl);
            float pointRough = sqrt(clamp(roughness * roughness + frame.lightPositions[i].w * inversesqrt(distSq) * 0.5, 0.0, 1.0));

            glint += WaterGlint(n, v, pl, pointRough, f0) * frame.lightIntensities[i].rgb / distSq * beam;

        }

    }

    // Light entering the water: the key light along its refracted path, and the sky's.
    float sunHeight = max(dot(up, l), 0.0);
    vec3 overhead = key * sunHeight * shadow + secondary * max(dot(up, secondaryDirection), 0.0);
    vec3 entering = (overhead + irradiance) * (1.0 - WaterF0);
    vec3 down = refract(-l, up, 1.0 / WaterIor);
    float sunSlant = 1.0 / max(-dot(down, up), 0.2);

    vec3 extinction = ClearExtinction + TurbidExtinction * volume.turbidity + volume.stain;
    vec3 water = mix(volume.deepColor, volume.shallowColor, volume.turbidity);

    // The bed, dimmed by the water above it and along the view; the column glows by its scattering where the bed has faded.
    vec3 column = exp(-extinction * volume.path);
    vec3 lit = volume.bed + volume.bedAlbedo / PI * (overhead + irradiance);
    vec3 bed = lit * column * exp(-extinction * volume.depth * sunSlant);
    vec3 scattered = water / PI * entering * (1.0 - column);

    // Light entering the sunward back of a steep crest leaves its face as a green glow, thinned through a metre or so of water; a low sun lights those backs squarely, so the glow peaks looking towards it.
    vec3 back = normalize(2.0 * dot(n, up) * up - n);
    float entry = max(dot(back, l), 0.0) * (1.0 - FresnelSchlick(max(dot(back, l), 0.0), f0).x);
    float through = pow(max(dot(v, -l), 0.0), 4.0);
    vec3 glow = key * shadow * (water * 6.0) * exp(-extinction * 1.5) * surface.crest * entry * (0.3 + 6.0 * through) / PI;

    vec3 transmitted = (bed + scattered + glow) * (1.0 - fresnel);

    // Foam scatters softly with subtle 3D relief; thin frothy streaks let water glare shine through while thick heads stay crisp diffuse froth.
    float foamAlpha = clamp(surface.foam, 0.0, 1.0);
    vec3 foamTint = mix(vec3(0.76, 0.85, 0.86), vec3(0.90, 0.92, 0.94), smoothstep(0.18, 0.72, foamAlpha));
    vec3 foam = foamTint * surface.foamShade / PI * (overhead + irradiance);
    vec3 baseWater = reflected + transmitted;
    vec3 waterWithFoam = mix(baseWater, foam, foamAlpha) + glint * (1.0 - 0.82 * foamAlpha * foamAlpha);

    return waterWithFoam;

}

// A lake's level surface at p, depth metres over a bed of this albedo: short wind waves over tannin-stained water. plane and its derivatives come from the caller, taken where every pixel runs.
vec3 ShadeLake(vec2 plane, vec2 dx, vec2 dy, float depth, vec3 bedAlbedo, vec3 p, vec3 up, vec3 v) {

    float wind = OceanWind(OceanBodyDirection(up)) * mix(0.6, 1.0, LakeFetch);
    WaveLayout waves = LayWaves(plane, wind, LakeFetch);
    WaterSurface surface = SampleWaves(waves, plane, dx, dy, vec4(0.0, 1.0, 1.0, 1.0), up, wind, LakeFetch);
    float path = depth / max(-dot(refract(-v, up, 1.0 / WaterIor), up), 0.2);
    WaterVolume volume = WaterVolume(vec3(0.0), bedAlbedo, path, depth, 0.6, TanninStain, TanninDeep, TanninShallow);

    return ShadeWater(surface, volume, p, up, v, SunShadow(p, up));

}
