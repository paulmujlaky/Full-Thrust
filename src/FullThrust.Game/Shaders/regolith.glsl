// The Moon's ground finer than its textures: measured colour, and the made craters of RegolithField.cs, which this mirrors.

struct GroundPatch {

    vec4 up;
    vec4 east;
    vec4 north;
    vec4 reach;

};

// Mirrors GroundMapUniforms in Terrain/GroundMaps.cs.
layout(set = 3, binding = 0) uniform GroundMaps {

    uvec4 body;
    GroundPatch patches[2];

} ground;

layout(set = 3, binding = 1) uniform samplerCube groundShade;
layout(set = 3, binding = 2) uniform samplerCube groundTint;

const float RegolithLargest = 2048.0;

// Octaves the textures can carry; the shader alone goes on to the ones after.
const int RegolithMeshed = 11;
const int RegolithOctaves = 17;

const float RegolithHighland[RegolithMeshed] = float[](0.0, 0.0, 0.3, 0.8, 0.95, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0);
const float RegolithMare[RegolithMeshed] = float[](0.0, 0.0, 0.12, 0.5, 0.9, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0);

const float RegolithCrisp[RegolithMeshed] = float[](1.0, 1.0, 0.95, 0.85, 0.7, 0.58, 0.5, 0.45, 0.42, 0.4, 0.4);
const float RegolithRolling[RegolithMeshed] = float[](0.0, 0.0, 0.35, 0.85, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0);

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

// What the octaves finer than the textures add under a pixel.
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
void RegolithOctave(int octave, vec3 near, ivec3 page, vec3 up, float radius, float mare, float rugged, float strength, vec3 sun, float sunRise, inout Regolith sum) {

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
    float roll = RegolithRolling[known] * rugged * mix(0.024, 0.009, mare);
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
        float state = fresh * fresh * fresh * RegolithCrisp[known];
        float depth = size * (0.045 + 0.335 * state);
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
