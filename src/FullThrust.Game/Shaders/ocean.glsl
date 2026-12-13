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

// How much of each cascade's breaking shows as foam: whitecaps are the long waves' crests, which the short ones only fleck.
const vec4 WhitecapShare = vec4(1.0, 0.9, 0.3, 0.0);

// A lake's short fetch and sheltered shores raise only short, low waves.
const float LakeFetch = 0.35;

// Florida's lakes and lagoons drain swamps: tannins stain them dark tea over a bed of mud, the bed gone within a metre or two.
const vec3 TanninStain = vec3(0.45, 0.85, 1.7);
const vec3 TanninDeep = vec3(0.010, 0.012, 0.006);
const vec3 TanninShallow = vec3(0.030, 0.028, 0.014);
const vec3 Mud = vec3(0.07, 0.055, 0.035);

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

// Wind over the water at a body-fixed direction: calm between weather systems, a gale under them, with gusts a few hundred kilometres across.
float SeaWind(vec3 direction) {

    float storm = sqrt(WeatherSystems(direction).a);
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

    s.foam = mix(WhitecapCoverage(wind) * fetch, foam, resolved);
    s.crest = clamp(folds * 1.5, 0.0, 1.0) * resolved;

    return s;

}

// How much swell reaches a shore this exposed in this wind, 0 to 1.
float SurfSwell(float exposure, float wind) {

    return exposure * mix(0.45, 1.0, smoothstep(3.0, 12.0, wind));

}

// The surf zone's share at offshore metres from the waterline: wider on a shore the swell reaches.
float SurfZone(float offshore, float swell) {

    return swell * (1.0 - smoothstep(35.0, 60.0 + 50.0 * swell, offshore));

}

// Bends the lines along the shore, so sets arrive unevenly and never as ruled stripes.
float SurfWarp(vec3 position) {

    return SeaNoise(vec3(position.xz * (1.0 / 256.0), 0.29)) + 0.5 * SeaNoise(vec3(position.xz * (1.0 / 64.0), 0.71));

}

// A phase rising with time carries each crest shoreward: 0 at a crest, rising seaward behind it to 1 at the next.
float SurfPhase(float offshore, float warp, float time) {

    return fract(offshore / 16.0 + warp + time / 9.0);

}

// Metres a breaker lifts the water at a body-fixed position, depth deep: a steep shoreward face and a long seaward back, no higher than the water is deep.
float SurfHeight(float offshore, float depth, float exposure, vec3 position, float time, float wind) {

    float zone = SurfZone(offshore, SurfSwell(exposure, wind));

    if (zone <= 0.0) {

        return 0.0;

    }

    float f = SurfPhase(offshore, SurfWarp(position), time);
    float profile = f < 0.85 ? exp(-5.0 * f) : mix(exp(-4.25), 1.0, smoothstep(0.85, 1.0, f));

    return zone * min(0.45 * depth, 1.3) * profile;

}

// Surf on an exposed shore, offshore in metres from the waterline: breakers parallel to the beach march up it, whitewater trailing each, with swash lace at the waterline. x foam, y how stirred the water is.
vec2 SurfFoam(float offshore, float depth, float exposure, vec3 position, float time, float wind, float metresPerPixel) {

    float swell = SurfSwell(exposure, wind);
    float zone = SurfZone(offshore, swell);

    if (zone <= 0.0) {

        return vec2(0.0);

    }

    float warp = SurfWarp(position);

    // Spent foam lies in strands along a drifting net, in patches; the strands average out to grey once a pixel spans their holes, rather than sparkling. A warp finer than the net's cells bends its straight edges into the curling strands real foam leaves.
    vec2 cells = position.xz * (1.0 / 2.2);
    vec2 curl = vec2(SeaNoise(vec3(cells * 1.7, time * 0.07)), SeaNoise(vec3(cells * 1.7 + 23.1, time * 0.07 + 5.3))) - 0.5;
    float strands = exp(-7.0 * SeaCells(cells + curl * 0.9, time * 0.6));
    float fine = mix(strands, 0.2, smoothstep(0.5, 3.0, metresPerPixel));
    float lace = smoothstep(0.3, 0.75, fine * 0.7 + SeaNoise(vec3(position.xz * (1.0 / 40.0), time * 0.02)) * 0.6);

    // The bore's foam rides the crest and trails seaward behind it.
    float f = SurfPhase(offshore, warp, time);
    float whitewater = smoothstep(0.0, 0.02, f) * exp(-6.0 * f);
    float breakers = zone * (whitewater * (0.55 + 0.45 * lace) + 0.2 * lace);
    float swash = swell * (1.0 - smoothstep(0.05, 0.4, depth)) * (0.35 + 0.65 * lace) * (0.65 + 0.35 * sin(time * 0.8 + warp * 4.0));
    float drawn = 1.0 - smoothstep(2.0, 12.0, metresPerPixel);

    return vec2(mix(0.3 * zone, max(breakers, swash), drawn), zone);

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

// The sea floor at body-fixed plane metres, depth deep: sand near the shore, silt deeper down, with dark patches of seagrass on the flats.
vec3 Seabed(vec3 sand, float depth, vec2 plane, vec2 dx, vec2 dy) {

    float footprint = length(abs(dx) + abs(dy));

    // A broad warp bends the finer octave, so the patches wander like real meadows and never line up across the bay.
    vec2 warp = vec2(SeaNoise(vec3(plane * (1.0 / 3100.0), 0.11)), SeaNoise(vec3(plane * (1.0 / 3100.0), 0.89))) - 0.5;
    vec2 q = plane + warp * 900.0;
    float broad = SeaNoise(vec3(q * (1.0 / 1300.0), 0.37));
    float fine = mix(SeaNoise(vec3(q * (1.0 / 410.0), 0.83)), 0.5, smoothstep(60.0, 250.0, footprint));
    float meadow = smoothstep(0.58, 0.75, broad * 0.7 + fine * 0.3) * smoothstep(1.5, 3.0, depth) * (1.0 - smoothstep(12.0, 20.0, depth));
    vec3 bottom = mix(sand, vec3(0.16, 0.15, 0.12), smoothstep(4.0, 30.0, depth));

    return mix(bottom, vec3(0.035, 0.06, 0.03), meadow * 0.6);

}

// A matt bed lit by the key light and the sky as if no water stood over it; it reflects nothing the water above would not hide.
vec3 BedLight(vec3 albedo, vec3 p, vec3 n, float shadow, float occlusion) {

    vec3 key = lighting.moonIlluminance.w > 0.5 ? MoonIlluminanceAt(p) : SunIlluminanceAt(p);
    vec3 irradiance = AmbientIrradiance(p, n);
    vec3 sky = vec3(0.0);

    CloudOvercast(p, n, key, irradiance, sky);

    return albedo / PI * (key * max(dot(n, KeyLightDirection()), 0.0) * shadow + irradiance * EclipseSkylight(p) * occlusion);

}

// Light leaving water towards v: the sky, scene and sun reflected by Fresnel's share, the bed seen through the water column with light scattered within it, sunlight shining through thin crests, and foam. shadow is the key light's visibility at the surface.
vec3 ShadeWater(WaterSurface surface, WaterVolume volume, vec3 p, vec3 up, vec3 v, float shadow) {

    vec3 n = surface.normal;
    float roughness = clamp(surface.roughness, 0.03, 1.0);
    float nv = max(dot(n, v), 1e-4);
    vec3 l = KeyLightDirection();
    vec3 key = lighting.moonIlluminance.w > 0.5 ? MoonIlluminanceAt(p) : SunIlluminanceAt(p);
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

    float fresnel = FresnelSchlickRoughness(nv, f0, roughness).x;
    // The scene pyramid's coarse levels magnify into boxes under rough water: the scene stays sharp and the sky carries the blur.
    vec3 reflected = SceneReflection(p, r, min(roughness, 0.12), sky) * fresnel;

    // The sun's glint off every facet the pixel holds.
    float nl = max(dot(n, l), 0.0);
    vec3 h = normalize(l + v);
    vec3 glint = DistributionGgx(max(dot(n, h), 0.0), roughness) * VisibilitySmithGgx(nv, nl, roughness) * FresnelSchlick(max(dot(v, h), 0.0), f0) * nl * key * shadow;

    // Light entering the water: the key light along its refracted path, and the sky's.
    float sunHeight = max(dot(up, l), 0.0);
    vec3 entering = (key * sunHeight * shadow + irradiance) * (1.0 - WaterF0);
    vec3 down = refract(-l, up, 1.0 / WaterIor);
    float sunSlant = 1.0 / max(-dot(down, up), 0.2);

    vec3 extinction = ClearExtinction + TurbidExtinction * volume.turbidity + volume.stain;
    vec3 water = mix(volume.deepColor, volume.shallowColor, volume.turbidity);

    // The bed, dimmed by the water above it and along the view; the column glows by its scattering where the bed has faded.
    vec3 column = exp(-extinction * volume.path);
    vec3 lit = volume.bed + volume.bedAlbedo / PI * (key * sunHeight * shadow + irradiance);
    vec3 bed = lit * column * exp(-extinction * volume.depth * sunSlant);
    vec3 scattered = water / PI * entering * (1.0 - column);

    // Sunlight entering the back of a steep crest leaves its face as a green glow, thinned through a metre or so of water.
    float through = pow(max(dot(v, -l), 0.0), 3.0) * sunHeight;
    vec3 glow = key * shadow * (water * 6.0) * exp(-extinction * 1.5) * surface.crest * (0.3 + 4.0 * through) / PI;

    vec3 transmitted = (bed + scattered + glow) * (1.0 - fresnel);

    // Foam scatters like a matt white surface lying on the water.
    vec3 foam = vec3(0.8) / PI * (key * max(dot(up, l), 0.0) * shadow + irradiance);

    return mix(reflected + glint + transmitted, foam, clamp(surface.foam, 0.0, 1.0));

}
