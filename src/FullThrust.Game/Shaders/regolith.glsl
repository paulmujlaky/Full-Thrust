// The Moon's ground finer than its mesh: measured heights and colour, and the made craters of RegolithField.cs, which this mirrors.

struct GroundPatch {

    vec4 up;
    vec4 east;
    vec4 north;
    vec4 reach;

};

// Mirrors GroundMapUniforms in Terrain/GroundMaps.cs.
layout(set = 3, binding = 0) uniform GroundMaps {

    uvec4 body;
    vec4 heights;
    GroundPatch patches[2];

} ground;

layout(set = 3, binding = 1) uniform samplerCube groundShade;
layout(set = 3, binding = 2) uniform samplerCube groundTint;
layout(set = 3, binding = 3) uniform samplerCube groundHeights;
layout(set = 3, binding = 4) uniform sampler2D groundPatch0;
layout(set = 3, binding = 5) uniform sampler2D groundPatch1;

const float RegolithLargest = 2048.0;

// Octaves the mesh can carry; the shader alone goes on to the ones after.
const int RegolithMeshed = 11;
const int RegolithOctaves = 17;

const float RegolithHighland[RegolithMeshed] = float[](0.2, 0.55, 0.85, 0.95, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0);
const float RegolithMare[RegolithMeshed] = float[](0.03, 0.13, 0.4, 0.75, 0.95, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0);

const float RegolithCrisp[RegolithMeshed] = float[](1.0, 1.0, 0.95, 0.85, 0.7, 0.58, 0.5, 0.45, 0.42, 0.4, 0.4);

// The cube face a direction falls on, by its axes: its normal, then the way u and v grow. Mirrors CubeSphere.cs.
struct CubeFace {

    vec3 normal;
    vec3 across;
    vec3 along;

};

CubeFace FaceOf(vec3 d) {

    vec3 a = abs(d);

    if (a.x >= a.y && a.x >= a.z) {

        float s = d.x >= 0.0 ? 1.0 : -1.0;

        return CubeFace(vec3(s, 0.0, 0.0), vec3(0.0, 0.0, -s), vec3(0.0, 1.0, 0.0));

    }

    if (a.y >= a.z) {

        float s = d.y >= 0.0 ? 1.0 : -1.0;

        return CubeFace(vec3(0.0, s, 0.0), vec3(1.0, 0.0, 0.0), vec3(0.0, 0.0, -s));

    }

    float s = d.z >= 0.0 ? 1.0 : -1.0;

    return CubeFace(vec3(0.0, 0.0, s), vec3(s, 0.0, 0.0), vec3(0.0, 1.0, 0.0));

}

// Where a cube map stores a face's point: its texels stand at even angles, not even steps of the tangent.
vec3 FacePoint(CubeFace face, vec2 uv) {

    return face.normal + face.across * uv.x + face.along * uv.y;

}

// Slope of a cubic B-spline through a height map in units a texel, from eight bilinear reads; READ takes texel coordinates.
#define SPLINE_SLOPE(READ, position, slope) { \
    vec2 cell = floor((position) - 0.5); \
    vec2 t = (position) - 0.5 - cell; \
    vec2 r = 1.0 - t; \
    vec2 w0 = r * r * r / 6.0; \
    vec2 w1 = (4.0 - 6.0 * t * t + 3.0 * t * t * t) / 6.0; \
    vec2 w3 = t * t * t / 6.0; \
    vec2 w2 = 1.0 - w0 - w1 - w3; \
    vec2 lowShare = w0 + w1; \
    vec2 low = cell - 0.5 + w1 / lowShare; \
    vec2 high = cell + 1.5 + w3 / max(1.0 - lowShare, 1e-6); \
    vec2 g0 = 0.5 * r * r; \
    vec2 g1 = t * (2.0 - 1.5 * t); \
    vec2 g2 = r * (2.0 - 1.5 * r); \
    vec2 g3 = 0.5 * t * t; \
    vec2 fall = cell - 0.5 + g1 / (g0 + g1); \
    vec2 climb = cell + 1.5 + g3 / (g2 + g3); \
    vec2 share = g0 + g1; \
    float acrossSlope = mix(READ(vec2(climb.x, high.y)) - READ(vec2(fall.x, high.y)), READ(vec2(climb.x, low.y)) - READ(vec2(fall.x, low.y)), lowShare.y) * share.x; \
    float alongSlope = mix(READ(vec2(high.x, climb.y)) - READ(vec2(high.x, fall.y)), READ(vec2(low.x, climb.y)) - READ(vec2(low.x, fall.y)), lowShare.x) * share.y; \
    slope = vec2(acrossSlope, alongSlope); \
}

// Rise in metres a metre of the global height map at a unit direction, as a body-fixed vector.
vec3 MeasuredSlope(vec3 d, float metresPerPixel) {

    CubeFace face = FaceOf(d);
    float depth = dot(d, face.normal);
    vec2 tangent = vec2(dot(d, face.across), dot(d, face.along)) / depth;
    vec2 uv = atan(tangent) * (4.0 / PI);
    float size = ground.heights.z;
    float lod = log2(max(metresPerPixel / ground.heights.y, 1e-3)) + 0.5;
    vec2 slope = vec2(0.0);

    if (lod < 1.0) {

        vec2 position = (uv * 0.5 + 0.5) * size;

#define READ_CUBE(p) textureLod(groundHeights, FacePoint(face, (p) * (2.0 / size) - 1.0), 0.0).r
        SPLINE_SLOPE(READ_CUBE, position, slope)

    }

    if (lod > 0.0) {

        float level = max(lod, 0.0);
        float step = exp2(level) * 2.0 / size;
        vec2 wide = vec2(
            textureLod(groundHeights, FacePoint(face, uv + vec2(step, 0.0)), level).r - textureLod(groundHeights, FacePoint(face, uv - vec2(step, 0.0)), level).r,
            textureLod(groundHeights, FacePoint(face, uv + vec2(0.0, step)), level).r - textureLod(groundHeights, FacePoint(face, uv - vec2(0.0, step)), level).r) / (step * size);

        slope = mix(slope, wide, clamp(lod, 0.0, 1.0));

    }

    // From texels to angles to metres along the ground.
    vec2 steps = slope * (0.5 * size * ground.heights.x * 4.0 / PI) / (1.0 + tangent * tangent) / (depth * terrain.bodies[ground.body.x].shallowWater.w);

    return (face.across - face.normal * tangent.x) * steps.x + (face.along - face.normal * tangent.y) * steps.y;

}

float ReadPatch(int index, vec2 uv, float lod) {

    return index == 0 ? textureLod(groundPatch0, uv, lod).r : textureLod(groundPatch1, uv, lod).r;

}

// The same for a patch, at a place in metres east and north of its middle.
vec3 PatchSlope(int index, vec2 place, float metresPerPixel) {

    GroundPatch patch_ = ground.patches[index];
    vec2 size = 2.0 * patch_.reach.xy / patch_.east.w;
    vec2 position = vec2(place.x + patch_.reach.x, patch_.reach.y - place.y) / patch_.east.w;
    float lod = log2(max(metresPerPixel / patch_.east.w, 1e-3)) + 0.5;
    vec2 slope = vec2(0.0);

    if (lod < 1.0) {

#define READ_PATCH(p) ReadPatch(index, (p) / size, 0.0)
        SPLINE_SLOPE(READ_PATCH, position, slope)

    }

    if (lod > 0.0) {

        float level = max(lod, 0.0);
        float step = exp2(level);
        vec2 wide = vec2(
            ReadPatch(index, (position + vec2(step, 0.0)) / size, level) - ReadPatch(index, (position - vec2(step, 0.0)) / size, level),
            ReadPatch(index, (position + vec2(0.0, step)) / size, level) - ReadPatch(index, (position - vec2(0.0, step)) / size, level)) / (2.0 * step);

        slope = mix(slope, wide, clamp(lod, 0.0, 1.0));

    }

    slope *= patch_.reach.z / patch_.east.w;

    return patch_.east.xyz * slope.x - patch_.north.xyz * slope.y;

}

// What the octaves finer than the mesh add under a pixel.
struct Regolith {

    vec3 slope;

    // Sunlight the craters' own rims let through.
    float light;

    // Fresh ejecta, and the ground's patchiness about zero.
    float ejecta;
    float tone;

};

uint RegolithMix(uint h) {

    h ^= h >> 15u;
    h *= 0x2C1B3C6Du;
    h ^= h >> 12u;
    h *= 0x297A2D39u;

    return h ^ (h >> 15u);

}

// One octave of craters and rolling ground, mirroring RegolithField.Apply. Near is the point on the reference sphere within its page of NearDetailPeriod metres, page that page's number; sun is the way to the light, its upright share apart.
void RegolithOctave(int octave, vec3 near, ivec3 page, vec3 up, float radius, float mare, float strength, vec3 sun, float sunRise, inout Regolith sum) {

    float cell = RegolithLargest * 4.0 * exp2(-float(octave));
    vec3 offset = near;
    ivec3 first;

    // The first octave's cells span two pages.
    if (octave == 0) {

        offset += vec3(page & 1) * NearDetailPeriod;
        first = page >> 1;

    } else {

        first = page << (octave - 1);

    }

    vec3 q = offset / cell - 0.5;
    vec3 base = floor(q);
    vec3 f = q - base;
    uvec3 id = uvec3(first + ivec3(base));

    vec3 fade = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec3 fadeSlope = 30.0 * f * f * (f - 1.0) * (f - 1.0);
    int known = min(octave, RegolithMeshed - 1);
    float density = mix(RegolithHighland[known], RegolithMare[known], mare);
    float rolling = octave == 0 ? 0.0 : octave == 1 ? 0.5 : 1.0;
    float roll = rolling * mix(0.024, 0.009, mare);
    vec4 value = vec4(0.0);
    vec3 slope = vec3(0.0);
    float bend = cell / (2.0 * radius);

    for (int c = 0; c < 8; c++) {

        uvec3 corner = uvec3(c & 1, (c >> 1) & 1, c >> 2);
        vec3 at = vec3(corner);
        uint h = (id.x + corner.x) * 0x9E3779B1u ^ (id.y + corner.y) * 0x85EBCA77u ^ (id.z + corner.z) * 0xC2B2AE3Du ^ (uint(octave) * 0x27D4EB2Fu + ground.body.z);

        h = RegolithMix(h);

        uint k = RegolithMix(h * 0x9E3779B9u + 0x7F4A7C15u);
        float own = float(((h ^ k) >> 22u) & 1023u) * (2.0 / 1023.0) - 1.0;
        vec3 weight = mix(1.0 - fade, fade, at);
        vec3 turn = mix(-fadeSlope, fadeSlope, at);

        value += own * vec4(turn.x * weight.y * weight.z, weight.x * turn.y * weight.z, weight.x * weight.y * turn.z, weight.x * weight.y * weight.z);

        vec3 delta = f - at + 0.5 - vec3(h & 1023u, (h >> 10u) & 1023u, (h >> 20u) & 1023u) / 1023.0;
        float rise = dot(delta, up);
        vec3 across = delta - up * rise;
        float distance2 = dot(across, across);
        float size = 0.125 + 0.125 * float(k & 1023u) / 1023.0;
        float x2 = distance2 / (size * size);

        if (x2 >= 4.0) {

            continue;

        }

        float presence = (1.0 - smoothstep(0.18, 0.25, abs(distance2 * bend - rise))) * smoothstep(0.0, 0.08, 1.08 * density - float((k >> 21u) & 2047u) / 2047.0);

        if (presence <= 0.0) {

            continue;

        }

        float fresh = float((k >> 10u) & 2047u) / 2047.0;
        float state = fresh * fresh * fresh * fresh * RegolithCrisp[known];
        float depth = size * (0.05 + 0.33 * state);
        float rim = size * (0.008 + 0.07 * state);
        float x = sqrt(x2);
        float outside = max(2.0 - x, 0.0);

        // Profile's slope over x, which the distance vector then takes back.
        float steep = x2 < 1.0 ? (depth + rim) * mix(4.0 - 4.0 * x2, 2.0, state) : -3.0 * rim * outside * outside / x;

        slope += across * (steep * presence / (size * size));
        sum.ejecta = max(sum.ejecta, strength * presence * smoothstep(0.92, 1.0, fresh) * (1.0 - 0.5 * x));

        // The rim towards the sun stands over the bowl: how far below its shade line this point lies.
        if (x2 < 1.0 && sunRise > 0.0) {

            vec3 place = across / size;
            float b = dot(place, sun);
            float reach = sqrt(max(1.0 - x2 + b * b, 0.0)) - b;
            float soft = x2 * (2.0 - x2);
            float height = (depth + rim) * mix(soft, x2, state) - depth;
            float clear = (height + reach * size * sunRise - rim) / size + 0.012;

            sum.light *= mix(1.0, smoothstep(-0.012, 0.012, clear), strength * presence);

        }

    }

    sum.slope += (slope + value.xyz * roll) * strength;
    sum.tone += value.w * strength * 0.5;

}
