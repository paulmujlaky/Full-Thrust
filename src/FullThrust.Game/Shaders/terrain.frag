#version 450

#include "common.glsl"
#include "terrain_push.glsl"
#include "terrain_materials.glsl"

layout(location = 0) in vec3 vWorldPosition;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec4 vSurface;
layout(location = 3) in vec3 vDetail;
layout(location = 4) in float vHeight;
layout(location = 5) in vec3 vUp;
layout(location = 6) in vec3 vBodyNormal;
layout(location = 7) in vec4 vWeights0;
layout(location = 8) in vec4 vWeights1;
layout(location = 9) in float vCanopy;
layout(location = 12) in vec3 vNear;
layout(location = 13) flat in uint vCover;
layout(location = 14) in float vAltitude;
layout(location = 15) in float vMorph;

layout(location = 0) out vec4 outColor;


// PCG-style integer hash; sine hashes lose precision and show grid artefacts at large cell indices.
float Hash(vec3 cell, float period) {

    uvec3 v = uvec3(ivec3(mod(cell, vec3(period))));

    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;

    return float(v.x & 0xFFFFFFu) / 16777215.0;

}

// Value noise with an integer period that divides DetailPeriod, so it tiles seamlessly.
float ValueNoise(vec3 p, float period) {

    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);

    float n000 = Hash(i, period);
    float n100 = Hash(i + vec3(1, 0, 0), period);
    float n010 = Hash(i + vec3(0, 1, 0), period);
    float n110 = Hash(i + vec3(1, 1, 0), period);
    float n001 = Hash(i + vec3(0, 0, 1), period);
    float n101 = Hash(i + vec3(1, 0, 1), period);
    float n011 = Hash(i + vec3(0, 1, 1), period);
    float n111 = Hash(i + vec3(1, 1, 1), period);

    return mix(mix(mix(n000, n100, u.x), mix(n010, n110, u.x), u.y), mix(mix(n001, n101, u.x), mix(n011, n111, u.x), u.y), u.z);

}

// Value noise over the body-fixed detail position at a wavelength in metres, settling to its mean once a pixel spans a quarter to a half of it, where it would only shimmer.
float DetailNoise(float wavelength, float offset, float metresPerPixel) {

    float fade = smoothstep(0.25 * wavelength, 0.5 * wavelength, metresPerPixel);

    return fade >= 1.0 ? 0.5 : mix(ValueNoise(vDetail / wavelength + offset, DetailPeriod / wavelength), 0.5, fade);

}

// Ground variation below the mesh resolution, from 128 m down to 4 m where detail textures take over; octaves fade under a pixel. x: soft variation about zero; y: the same octaves creased into ridges, in metres, each as steep as the last, which is what broken rock looks like at any range.
vec2 Detail(vec3 p) {

    float footprint = length(fwidth(p));
    vec2 sum = vec2(0.0);
    float amplitude = 0.5;
    float scale = 1.0 / 128.0;

    for (int octave = 0; octave < 6; octave++) {

        float fade = 1.0 - smoothstep(0.25, 0.5, footprint * scale);

        // Octaves only get finer, so once one is below a pixel the rest are too.
        if (fade <= 0.0) {

            break;

        }

        float noise = ValueNoise(p * scale, DetailPeriod * scale) - 0.5;

        sum += vec2(noise * amplitude, (0.25 - abs(noise)) / scale) * fade;
        amplitude *= 0.75;
        scale *= 2.0;

    }

    return sum;

}

// Relief between what the mesh carries and what Detail adds, in metres per unit of slope: a chunk's vertices drop everything shorter than a few of their spacings, and towards its far edge a few of its parent's.
float Relief(vec3 p, float spacing, float metresPerPixel) {

    float sum = 0.0;
    float wavelength = 4096.0;

    for (int octave = 0; octave < 5; octave++) {

        float carried = (1.0 - smoothstep(3.0, 6.0, wavelength / spacing)) * (1.0 - smoothstep(0.25, 0.5, metresPerPixel / wavelength));

        if (carried > 0.0) {

            sum += (ValueNoise(p / wavelength + 7.0 * float(octave), DetailPeriod / wavelength) - 0.5) * wavelength * carried;

        }

        wavelength *= 0.5;

    }

    return sum;

}

vec3 SrgbToLinear(vec3 c) {

    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c));

}

// Turns the city lattice against the town lattice, so their cells never line up into rows.
const mat3 Tilt = mat3(0.36, 0.48, -0.8, -0.8, 0.6, 0.0, 0.48, 0.64, 0.6);

// PCG4D (Jarzynski and Olano 2020): jitter and a lottery value for one lattice cell.
vec4 CellRandom(vec3 cell, uint seed) {

    uvec4 v = uvec4(uvec3(ivec3(cell)), seed);

    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.w;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v.w += v.y * v.z;
    v ^= v >> 16u;
    v.x += v.y * v.w;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v.w += v.y * v.z;

    return vec4(v & 0xFFFFFFu) / 16777215.0;

}

// Mean light of Places per unit of chance: the integral of one place's profile over the rank-size law.
const float PlacesMean = 0.010;

// Roads out of each place: their lit width in metres, brightness against a village core, and how many leave it.
const float RoadWidth = 30.0;
const float RoadLight = 0.2;
const int Roads = 3;

// The place lighting a pixel most: its lattice random values, the pixel's offset from it in the tangent plane in cells, and its glow there.
struct Nearest {

    vec4 random;
    vec2 offset;
    float glow;

};

// Places on a jittered lattice, q in cells on a sphere spanned locally by east and north: sizes follow a rank-size law, so most are villages and only a few grow large.
float Places(vec3 q, vec3 east, vec3 north, float footprint, float roadWidth, float chance, float warp, float ragged, uint seed, inout Nearest nearest) {

    vec3 base = floor(q - 0.5);
    float sphere = length(q);
    float light = 0.0;
    float width = max(roadWidth, footprint);

    for (int i = 0; i < 8; i++) {

        vec3 cell = base + vec3(i & 1, (i >> 1) & 1, i >> 2);
        vec4 r = CellRandom(cell, seed);
        vec3 centre = normalize(cell + r.xyz) * sphere;

        // A place drops onto the surface and belongs to the cell it lands in, so every cell the surface crosses can hold one.
        if (r.w >= chance || floor(centre) != cell) {

            continue;

        }

        // Zipf's law: the share of places larger than a size falls as one over that size.
        float size = 0.03 / max(r.w / chance, 0.03);
        float radius = 0.3 * sqrt(size);

        // Kept within half a cell even when warped, so the eight nearest cells hold every place that reaches this pixel.
        float spread = min(sqrt(radius * radius + footprint * footprint), 0.3);
        float t = distance(q, centre) * (0.6 + 0.8 * warp) / spread;

        // A dense core inside a dimmer sprawl whose edge frays into fingers and gaps.
        float profile = 0.55 * exp(-8.0 * t * t) + 0.45 * (1.0 - smoothstep(0.35, 0.75, t + (ragged - 0.5) * 0.9));

        float glow = (0.3 + 0.7 * size) * radius * radius / (spread * spread) * profile * 2.0;

        // Roads leave along hashed headings, lit for a stretch towards the neighbours; they end within half a cell, so the search still finds them.
        vec3 offset = q - centre;
        vec2 level = vec2(dot(offset, east), dot(offset, north));
        float roads = 0.0;

        for (int k = 0; k < Roads; k++) {

            // Each road gets its own heading, length and traffic, so no place wears a regular star.
            float heading = 6.2831853 * fract(r.x * 7.31 + float(k) * (0.27 + 0.2 * r.z));
            float end = 0.2 + 0.25 * fract(r.y * 5.3 + float(k) * 0.618);
            float traffic = 0.5 + fract(r.z * 9.1 + float(k) * 0.41);
            vec2 along = vec2(cos(heading), sin(heading));
            float reach = dot(level, along);
            float across = level.x * along.y - level.y * along.x;

            roads += traffic * exp(-across * across / (width * width)) * smoothstep(radius * 0.4, radius, reach) * (1.0 - smoothstep(end * 0.6, end, reach));

        }

        glow += roads * RoadLight * (0.4 + 0.6 * sqrt(size)) * roadWidth / width;
        light += glow;

        if (glow > nearest.glow) {

            nearest.random = r;
            nearest.offset = level;
            nearest.glow = glow;

        }

    }

    // Once places shrink below a pixel their light averages out rather than sparkling.
    return mix(light, chance * PlacesMean, smoothstep(0.2, 0.37, footprint));

}

// Street grid of the place lighting this pixel most, turned to its own heading: lit streets between blocks that are dark or bright, averaging one.
float Streets(Nearest place, float metresPerCell, vec4 streets, float metresPerPixel, uint seed) {

    float block = streets.y * (0.75 + 0.5 * place.random.z);
    float fade = smoothstep(block * 0.2, block * 0.6, metresPerPixel);

    if (fade >= 1.0 || place.glow <= 0.0) {

        return 1.0;

    }

    float angle = 1.5707963 * place.random.y;
    vec2 local = mat2(cos(angle), sin(angle), -sin(angle), cos(angle)) * place.offset * metresPerCell / block;
    float edge = min(0.5 - abs(fract(local.x) - 0.5), 0.5 - abs(fract(local.y) - 0.5)) * block;
    float soft = max(metresPerPixel, 1.0) * 0.5;
    float street = 1.0 - smoothstep(streets.z * 0.5 - soft, streets.z * 0.5 + soft, edge);

    // Parks and yards stay dark, busy blocks glow; the streets take the rest so the whole still averages one.
    float lot = 0.6 * CellRandom(vec3(floor(local), 0.0), seed + 104729u).x;
    float share = 2.0 * streets.z / block;
    float lamps = (1.0 - 0.3 * (1.0 - share)) / share;

    return mix(mix(lot, lamps, street), 1.0, fade);

}

// Mean light of Farms per unit of chance.
const float FarmsMean = 2.5e-4;

// Lone farmsteads on a lattice of their own, q in cells: one yard light each, spread over the pixel and averaged out from afar.
float Farms(vec3 q, float footprint, float chance, uint seed) {

    if (footprint > 0.37) {

        return chance * FarmsMean;

    }

    vec3 base = floor(q - 0.5);
    float sphere = length(q);
    float light = 0.0;

    for (int i = 0; i < 8; i++) {

        vec3 cell = base + vec3(i & 1, (i >> 1) & 1, i >> 2);
        vec4 r = CellRandom(cell, seed);
        vec3 centre = normalize(cell + r.xyz) * sphere;

        if (r.w >= chance || floor(centre) != cell) {

            continue;

        }

        float radius = 0.025;
        float spread = min(sqrt(radius * radius + footprint * footprint), 0.4);
        float t = distance(q, centre) / spread;

        light += radius * radius / (spread * spread) * exp(-4.0 * t * t) * (0.25 + 0.5 * r.w / chance);

    }

    return mix(light, chance * FarmsMean, smoothstep(0.2, 0.37, footprint));

}

// Night-side city lights in cd/m2: settled regions from untiled noise, villages and towns on one lattice, cities on a coarser tilted one.
vec3 CityLights(vec3 direction, vec3 detail, float height, float metresPerPixel, float radiansPerPixel, vec4 settlements, vec4 streets, float luminance) {

    // Towns favour wet lowlands and coasts, and shun ice, bare rock and the high deserts.
    float habitable = clamp(vWeights0.x + 0.3 * vWeights0.y + 0.8 * vWeights0.w - vWeights1.y - 0.5 * vWeights1.x, 0.0, 1.0);
    float lowland = exp(-max(height, 0.0) / 900.0);
    float temperate = 1.0 - smoothstep(0.82, 0.92, abs(direction.y));
    float livable = habitable * lowland * temperate;

    if (livable <= 0.0) {

        return vec3(0.0);

    }

    vec3 d = direction * 3.0;
    float region = ValueNoise(d, DetailPeriod) * 0.5 + ValueNoise(Tilt * d * 2.7, DetailPeriod) * 0.3 + ValueNoise(d * 7.9 + 31.0, DetailPeriod) * 0.2;

    // The fbm's spread is about 0.1, so this threshold leaves roughly the settled share above it.
    float threshold = 0.5 + (0.5 - settlements.z) * 0.26;
    float settled = smoothstep(threshold - 0.06, threshold + 0.06, region) * livable;

    if (settled <= 0.0) {

        return vec3(0.0);

    }

    uint seed = uint(settlements.w);
    vec3 towns = direction * settlements.x;
    vec3 cities = Tilt * direction * settlements.y;

    float townWarp = ValueNoise(towns * 1.7, DetailPeriod) * 0.6 + ValueNoise(towns * 6.3 + 11.0, DetailPeriod) * 0.4;
    float cityWarp = ValueNoise(cities * 2.3, DetailPeriod) * 0.5 + ValueNoise(cities * 7.1 + 17.0, DetailPeriod) * 0.3 + ValueNoise(cities * 23.0 + 3.0, DetailPeriod) * 0.2;

    // Frayed edges down to a couple of hundred metres, settling to their mean once a pixel spans them.
    float ragged = 0.5;

    if (metresPerPixel < 1200.0) {

        ragged = mix(ValueNoise(towns * 19.0, DetailPeriod) * 0.6 + ValueNoise(towns * 47.0 + 7.0, DetailPeriod) * 0.4, 0.5, smoothstep(150.0, 1200.0, metresPerPixel));

    }

    // Places crowd into corridors a few hundred kilometres long, leaving thin country between them.
    float crowding = settled * (0.3 + 1.4 * ValueNoise(Tilt * direction * 24.0 + 5.0, DetailPeriod));

    // The tangent plane here; the city lattice sees it through the same tilt as its cells.
    vec3 east = normalize(cross(vec3(0.0, 1.0, 0.0), direction));
    vec3 north = cross(direction, east);

    Nearest town = Nearest(vec4(0.0), vec2(0.0), 0.0);
    Nearest city = Nearest(vec4(0.0), vec2(0.0), 0.0);

    float townLight = Places(towns, east, north, radiansPerPixel * settlements.x, RoadWidth * settlements.x / streets.x, min(0.7 * crowding, 1.0), townWarp, ragged, seed, town);
    float cityLight = 2.5 * Places(cities, Tilt * east, Tilt * north, radiansPerPixel * settlements.y, RoadWidth * settlements.y / streets.x, 0.5 * crowding, cityWarp, ragged, seed + 7919u, city);

    city.glow *= 2.5;

    float grid = city.glow > town.glow ? Streets(city, streets.x / settlements.y, streets, metresPerPixel, seed) : Streets(town, streets.x / settlements.x, streets, metresPerPixel, seed);
    float districts = mix(0.3 + 1.4 * texture(cloudNoise, detail * (1.0 / 16384.0) + vec3(0.23, 0.91, 0.57)).b, 1.0, smoothstep(300.0, 2500.0, metresPerPixel));
    float farms = Farms(direction * streets.w, radiansPerPixel * streets.w, min(0.6 * crowding, 1.0), seed + 15485863u);

    float density = (townLight + cityLight) * grid * districts + farms;
    vec3 sodium = vec3(1.0, 0.62, 0.3);

    return mix(sodium, vec3(1.0, 0.9, 0.75), smoothstep(0.4, 1.2, density)) * density * luminance;

}

const int Picks = 3;

void main() {

    TerrainBody body = terrain.bodies[TerrainSlot()];

    vec3 n = normalize(vNormal);
    vec3 v = normalize(frame.cameraPosition.xyz - vWorldPosition);
    vec3 macro = SrgbToLinear(vSurface.rgb);

    // Derivatives are taken here, in uniform control flow, for the texture fetches inside branches below.
    vec3 detailDx = dFdx(vDetail);
    vec3 detailDy = dFdy(vDetail);
    float metresPerPixel = length(abs(detailDx) + abs(detailDy));
    vec3 bodyUp = normalize(transpose(mat3(pc.model)) * normalize(vUp));
    float radiansPerPixel = length(fwidth(bodyUp));
    bool ocean = body.deepWater.w > 0.5;

    // Relief the mesh is too coarse to carry, as a height whose screen slope tilts the shading normal.
    vec2 variation = Detail(vDetail);
    float d = variation.x;
    vec2 reliefSlope = vec2(dFdx(d), dFdy(d));
    vec2 ruggedSlope = vec2(dFdx(variation.y), dFdy(variation.y));
    float broad = Relief(vDetail, pc.morph.w * (1.0 + vMorph), metresPerPixel);
    vec2 broadSlope = vec2(dFdx(broad), dFdy(broad));
    vec3 worldDx = dFdx(vWorldPosition);
    vec3 worldDy = dFdy(vWorldPosition);

    // Signed metres above the nearest water, from the vertices: the builder keeps it exact where the shore crosses them, so the waterline is smooth between them.
    float shore = vHeight;

    // Metres of ground between here and the waterline, from how steeply the ground falls towards it: read from the interpolated normal, since the height's own screen slope is constant over each triangle and flipped whole triangles in and out of the wet strip.
    float upright = dot(n, normalize(vUp));
    float shoreReach = max(shore, 0.0) * max(upright, 0.05) / max(sqrt(max(1.0 - upright * upright, 0.0)), 1e-3);

    // A lake's mesh is its level surface, above the sea; under the sea the mesh is the floor.
    bool lake = ocean && shore < 0.0 && vAltitude > 1.5;

    // Under the sea the ground is its floor, which the water pass colours and lights through the water.
    if (ocean && shore < 0.0 && !lake) {

        outColor = vec4(0.0, 0.0, 0.0, SeaFloorMark);

        return;

    }

    // A lake's surface is left to the water pass, with its muddy bed and depth.
    if (lake) {

        outColor = vec4(mix(macro, vec3(0.07, 0.055, 0.035), 0.8), LakeMark + LakeMarkSpan * min(-shore / LakeMarkDepth, 1.0));

        return;

    }

    float weights[8] = float[](vWeights0.x, vWeights0.y, vWeights0.z, vWeights0.w, vWeights1.x, vWeights1.y, vWeights1.z, vWeights1.w);
    int layers[8] = int[](body.layers0.x, body.layers0.y, body.layers0.z, body.layers0.w, body.layers1.x, body.layers1.y, body.layers1.z, body.layers1.w);

    // Under forest the floor is the cover's own ground, such as litter, with patches of the channels showing through.
    float forestShare = clamp(vCanopy, 0.0, 1.0);
    int groundSlot = GroundSlot(body, vCover);

    if (groundSlot >= 0 && forestShare > 0.0) {

        float patches = DetailNoise(24.0, 41.0, metresPerPixel) * 0.65 + DetailNoise(6.0, 5.0, metresPerPixel) * 0.35;
        float laid = forestShare * mix(0.4, 1.0, smoothstep(0.35, 0.6, patches));

        for (int c = 0; c < 8; c++) {

            weights[c] *= 1.0 - laid;

        }

        weights[groundSlot] += laid;

    }

    float mottled = 0.0;

    for (int c = 0; c < 8; c++) {

        mottled += weights[c];

    }

    // Rock and broken ground stand metres proud; turf and sand lie nearly smooth.
    vec3 geometric = normalize(vNormal);
    float steep = smoothstep(0.2, 0.55, 1.0 - dot(geometric, normalize(vUp)));
    float rocky = clamp(max((weights[4] * 1.5 + weights[2] * 0.5 + weights[1] * 0.2 + weights[6] * 0.4 + weights[7] * 0.6) / max(mottled, 1e-4), steep), 0.0, 1.0);
    float reliefMetres = mix(0.35, 3.5, rocky) * (1.0 - 0.8 * forestShare);
    vec3 r1 = cross(worldDy, geometric);
    vec3 r2 = cross(geometric, worldDx);
    float area = dot(worldDx, r1);
    float broadMetres = (0.015 + 0.1 * rocky) * (1.0 - 0.5 * forestShare);
    // Any sloping open ground is broken, not only what the palette calls rock: level fields stay smooth.
    float broken = max(rocky, smoothstep(0.03, 0.2, 1.0 - dot(geometric, normalize(vUp)))) * (1.0 - 0.8 * forestShare);
    vec2 creases = ruggedSlope * (0.3 * broken);
    vec2 slopes = reliefSlope * reliefMetres + creases + broadSlope * broadMetres;
    float tangentScale = sign(area) / max(abs(area), 1e-9);
    vec3 reliefGradient = (r1 * slopes.x + r2 * slopes.y) * tangentScale;

    // Where the ground stands steep the soil and snow slide off and leave crag. The slope is the mesh's own: the shading relief would lay the rock down in blotches.
    float crag = layers[4] >= 0 && body.deepWater.w > -0.5 ? smoothstep(0.2, 0.6, 1.0 - dot(geometric, normalize(vUp)) + 0.15 * d) * (1.0 - 0.7 * forestShare) : 0.0;

    for (int c = 0; c < 8; c++) {

        weights[c] = weights[c] / max(mottled, 1e-4) * (1.0 - crag) + (c == 4 ? crag : 0.0);

    }

    macro = mix(macro, body.palette[4].rgb, crag);

    // The heaviest channels that have a detail material; the rest keep the palette colour.
    int pick[Picks] = int[](-1, -1, -1);
    float pickWeight[Picks] = float[](0.0, 0.0, 0.0);

    for (int c = 0; c < 8; c++) {

        float w = weights[c];

        if (layers[c] < 0 || w < 0.04 || w <= pickWeight[Picks - 1]) {

            continue;

        }

        int slot = Picks - 1;

        while (slot > 0 && w > pickWeight[slot - 1]) {

            pick[slot] = pick[slot - 1];
            pickWeight[slot] = pickWeight[slot - 1];
            slot--;

        }

        pick[slot] = c;
        pickWeight[slot] = w;

    }

    vec3 bodyNormal = normalize(vBodyNormal);
    vec3 albedo = vec3(0.0);
    vec3 normalOffset = vec3(0.0);
    float roughness = 0.0;
    float occlusion = 0.0;
    float covered = 0.0;
    float fade = 0.0;
    float parallaxShadow = 1.0;

    // Any pick whose broadest level still shows keeps detail on; gating on the heaviest alone cut the others off in a ring around the camera.
    float visible = 0.0;

    for (int i = 0; i < Picks; i++) {

        visible = pick[i] >= 0 ? max(visible, MaterialReach(body, pick[i], metresPerPixel)) : visible;

    }

    if (visible > 0.0) {

        vec3 position = vNear;
        vec3 toCamera = transpose(mat3(pc.model)) * v;
        int first = pick[0];
        float firstScale = first < 4 ? body.tileScale0[first] : body.tileScale1[first - 4];
        int firstLayer = first < 4 ? body.layers0[first] : body.layers1[first - 4];
        float viewCosine = max(dot(toCamera, bodyNormal), 0.05);

        // Parallax occlusion on the heaviest material, where its relief would shift by more than about a pixel.
        float reliefDepth = body.palette[first].w;
        float parallaxPixels = reliefDepth * sqrt(1.0 - viewCosine * viewCosine) / viewCosine / metresPerPixel;
        float strength = TileFade(metresPerPixel, firstScale) * smoothstep(0.5, 2.0, parallaxPixels);

        if (strength > 0.0) {

            int axis = MajorAxis(bodyNormal);
            vec2 gx = PlaneCoords(detailDx, axis);
            vec2 gy = PlaneCoords(detailDy, axis);
            vec2 start = PlaneCoords(vNear, axis);
            vec2 perDepth = -PlaneCoords(toCamera, axis) / viewCosine;
            float mean = body.inverseMean[first].w;
            float depth = reliefDepth * strength;
            int steps = int(clamp(parallaxPixels, 4.0, 12.0));
            float stride = depth / float(steps);

            // The mesh sits at the material's mean height; the ray enters at the relief's top and stops at its floor.
            float ray = (mean - 1.0) * depth;
            float gap = -1e-4;
            float hit = mean * depth;

            for (int k = 1; k <= steps; k++) {

                float next = ray + stride;
                float h = HexHeight(firstLayer, start + perDepth * next, gx, gy, firstScale);
                float nextGap = next - (mean - h) * depth;

                if (nextGap >= 0.0) {

                    hit = mix(ray, next, gap / (gap - nextGap));

                    break;

                }

                ray = next;
                gap = nextGap;

            }

            vec2 landed = start + perDepth * hit;
            float landedHeight = mean - hit / max(depth, 1e-6);
            vec3 toSun = transpose(mat3(pc.model)) * frame.sunDirection.xyz;
            float sunCosine = dot(toSun, bodyNormal);

            position += FromPlane(landed - start, axis);

            // Self-shadowing: relief standing between the landing point and the sun, nearer obstacles counting more.
            if (sunCosine > 0.0 && landedHeight < 0.98) {

                vec2 perRise = PlaneCoords(toSun, axis) / max(sunCosine, 0.05);
                float blocked = 0.0;

                for (int k = 1; k <= 4; k++) {

                    float rise = (1.0 - landedHeight) * depth * float(k) / 4.0;
                    float h = HexHeight(firstLayer, landed + perRise * rise, gx, gy, firstScale);

                    blocked = max(blocked, (h - landedHeight - rise / depth) * (1.0 - float(k) / 5.0));

                }

                parallaxShadow = 1.0 - clamp(blocked * 5.0, 0.0, 1.0) * strength;

            }

        }

        DetailSample samples[Picks];
        float heightWeight[Picks];
        float top = 0.0;

        for (int i = 0; i < Picks; i++) {

            heightWeight[i] = 0.0;

            if (pick[i] < 0) {

                continue;

            }

            float materialFade;
            float scale = pick[i] < 4 ? body.tileScale0[pick[i]] : body.tileScale1[pick[i] - 4];

            samples[i] = SampleMaterial(body, pick[i], position, detailDx, detailDy, bodyNormal, metresPerPixel, materialFade);
            fade = max(fade, materialFade);

            // Heights sharpen transitions at the fine level only, so the broad copies never print.
            float contrast = 0.45 * TileFade(metresPerPixel, scale);
            float breakup = (DetailNoise(32.0, float(pick[i]) * 17.0, metresPerPixel) - 0.5) * 0.5;

            heightWeight[i] = pickWeight[i] + samples[i].height * contrast + breakup * contrast;
            top = max(top, heightWeight[i]);
            covered += pickWeight[i];

        }

        float total = 0.0;

        // Height blending: the material standing proud of the others wins near a transition.
        for (int i = 0; i < Picks; i++) {

            heightWeight[i] = pick[i] < 0 ? 0.0 : max(heightWeight[i] - top + 0.25, 0.0);
            total += heightWeight[i];

        }

        for (int i = 0; i < Picks; i++) {

            if (heightWeight[i] <= 0.0) {

                continue;

            }

            float w = heightWeight[i] / total;

            // The texture's variation about its mean, over the palette colour: detail averages back to the vertex colours at a distance.
            albedo += w * body.palette[pick[i]].rgb * samples[i].albedo;
            normalOffset += w * samples[i].normal;
            roughness += w * samples[i].roughness;
            occlusion += w * samples[i].occlusion;

        }

    }

    float detail = fade * clamp(covered, 0.0, 1.0);

    Surface s;

    s.albedo = mix(macro, albedo, detail);
    s.metallic = 0.0;
    s.roughness = mix(vSurface.a, roughness, detail);
    s.occlusion = mix(1.0, occlusion, detail);
    s.emissive = vec3(0.0);
    s.reflectance = 0.04;
    s.geometricNormal = normalize(vNormal);

    // Grass, stones and soil hide the ground from a light skimming in below about ten degrees.
    s.relief = 0.18;

    // Airless dust scatters light back the way it came, which flattens the disc and brightens it at full phase.
    s.regolith = body.deepWater.w < -0.5 ? 1.0 : 0.0;

    if (detail > 0.0) {

        n = normalize(mat3(pc.model) * normalize(bodyNormal + normalOffset * detail));

    }

    n = normalize(n - reliefGradient);

    s.albedo *= 1.0 + 0.6 * d;
    s.roughness = clamp(s.roughness + 0.1 * d, 0.3, 1.0);

    // Body-fixed kilometres bridge the gap between the vertex colours and metre-scale detail; the noise volume is mip-mapped, so it settles with distance.
    vec3 regional = bodyUp * (body.streets.x / 52000.0);
    vec3 distortion = texture(cloudNoise, regional * 0.09).gba - 0.5;
    float geology = ValueNoise(regional + distortion * 1.7, DetailPeriod) - 0.5;
    float localTone = ValueNoise(regional * 4.7 + distortion * 2.3, DetailPeriod) - 0.5;

    localTone *= 1.0 - smoothstep(1400.0, 6000.0, metresPerPixel);
    geology *= 1.0 - smoothstep(9000.0, 40000.0, metresPerPixel);

    float tone = geology + 0.52 * localTone;

    s.albedo *= exp2(tone * vec3(0.85, 0.72, 0.6) * 0.6);
    s.albedo *= mix(vec3(1.0), exp2(tone * vec3(0.6, -0.12, -0.45) * 0.6), vWeights0.x);

    // Forest takes the colour its crowns and shade average to: partly under the scatter trees, so the ground between them matches the forest beyond, then fully past their reach.
    float canopyReach = body.canopy.w > 0.0 && pc.detail.w <= 0.0 ? -pc.detail.w : 0.0;
    float beyond = canopyReach > 0.0 ? smoothstep(0.3 * canopyReach, canopyReach, length(frame.cameraPosition.xyz - vWorldPosition)) : 1.0;

    if (body.canopy.w > 0.0 && forestShare > 0.0) {

        float canopy = forestShare * beyond;

        // Crown-sized lumps, lit on top and dark between, until they shrink below a pixel.
        float lumps = DetailNoise(8.0, 0.0, metresPerPixel) * 0.6 + DetailNoise(4.0, 7.0, metresPerPixel) * 0.4;
        float resolved = 1.0 - smoothstep(3.0, 12.0, metresPerPixel);
        float shading = mix(1.0, 0.45 + 1.1 * smoothstep(0.3, 0.75, lumps), resolved);

        s.albedo = mix(s.albedo, body.canopy.rgb * shading, canopy);
        s.roughness = mix(s.roughness, 0.9, canopy);

        // Crowns shade the gaps between them, which a flat surface cannot.
        s.occlusion *= mix(1.0, 0.7, canopy);

    }

    // Traffic, blast and runoff wear the ground round the paved slab to gravel and dirt, so the slab does not meet lawn along a ruled edge.
    if (body.pad.w > 0.0) {

        vec3 offset = (bodyUp - body.site.xyz) * body.streets.x;
        vec2 local = vec2(dot(offset, body.pad.xyz), dot(offset, cross(body.site.xyz, body.pad.xyz)));
        float outside = max(abs(local.x), abs(local.y)) - body.pad.w;

        if (outside < 40.0) {

            float ragged = DetailNoise(8.0, 0.0, metresPerPixel) * 0.65 + DetailNoise(2.0, 3.0, metresPerPixel) * 0.35;
            float worn = 1.0 - smoothstep(0.0, 6.0 + 22.0 * ragged, outside + 4.0 * ragged);
            vec3 gravel = vec3(0.2, 0.18, 0.145) * (0.7 + 0.6 * ragged);

            // Grime washed off the slab darkens its first metres.
            gravel *= mix(0.6, 1.0, smoothstep(0.0, 3.0, outside));

            s.albedo = mix(s.albedo, gravel, 0.9 * worn);
            s.roughness = mix(s.roughness, 0.95, worn);

        }

    }

    // Wet ground just above the waterline is darker and glossier, unless trees stand on it.
    if (ocean && shore >= 0.0 && shore < 0.8) {

        // Only the strip the water reaches: low flats far from it are dry ground, and a strip thinner than a pixel is no mirror.
        float wet = (1.0 - smoothstep(0.0, 0.8, shore)) * (1.0 - smoothstep(4.0, 12.0, shoreReach)) * (1.0 - smoothstep(2.0, 8.0, metresPerPixel)) * (1.0 - forestShare);

        s.albedo *= 1.0 - 0.45 * wet;
        s.roughness = mix(s.roughness, 0.4, wet);

    }

    // Lights come on as the sun sinks through civil twilight at this spot.
    if (body.shallowWater.w > 0.0 && shore > 0.0) {

        vec3 up = normalize(vUp);
        float night = 1.0 - smoothstep(-0.1, 0.03, dot(up, frame.sunDirection.xyz));

        if (night > 0.0) {

            s.emissive += CityLights(bodyUp, vDetail, shore, metresPerPixel, radiansPerPixel, body.settlements, body.streets, body.shallowWater.w) * night;

        }

    }

    if (pc.detail.w > 0.0) {

        float level = pc.detail.w - 1.0;

        s.albedo = 0.5 + 0.5 * cos(6.2831 * (level / 7.0 + vec3(0.0, 0.33, 0.67)));

    }

    // From far off ground holds no mirror: leaves, grains and stones scatter every glint a smooth distant surface would throw.
    s.roughness = mix(s.roughness, max(s.roughness, 0.92), smoothstep(0.5, 6.0, metresPerPixel));

    // Specular anti-aliasing: normals that vary within a pixel widen its highlight instead of sparkling.
    vec3 normalChange = fwidth(n);

    s.roughness = sqrt(clamp(s.roughness * s.roughness + min(dot(normalChange, normalChange) * 2.0, 0.4), 0.0, 1.0));

    s.occlusion *= ScreenOcclusion(gl_FragCoord.xy, s.albedo);
    s.albedo *= CascadeTint(vWorldPosition);

    float shadow = SunShadow(vWorldPosition, normalize(vNormal)) * parallaxShadow;
    vec3 radiance = ShadeSurface(s, vWorldPosition, n, v, shadow);

    outColor = SceneOutput(radiance, vWorldPosition, gl_FragCoord.xy);

}
