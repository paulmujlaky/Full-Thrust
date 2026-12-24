// Cube-map geometry for fields that live on the sphere, and the winds and warmth the weather simulation keeps in them.

const float StormCount = 6.0;

// Metres of each of the two layers of air at rest, and the light gravity that gives their waves 177 and 53 m/s.
const float LayerDepth = 5000.0;
const float LayerGravity = 3.4;
const float LayerDensity = 0.7;

struct TropicalStorm {

    // xyz unit centre on the body, w intensity: 0 asleep, 1 a category five.
    vec4 centre;

    // xyz velocity in m/s, w age in seconds.
    vec4 motion;

    // x radius of the strongest wind in metres, y seed, z radius of the whole storm in metres, w how far its bands have turned in radians.
    vec4 shape;

};

// Face order and orientation of a Vulkan cube map; uv runs from -1 to 1, and past it on to the neighbouring faces.
vec3 CubeDirection(int face, vec2 uv) {

    vec3 cube = face == 0 ? vec3(1.0, -uv.y, -uv.x)
        : face == 1 ? vec3(-1.0, -uv.y, uv.x)
        : face == 2 ? vec3(uv.x, 1.0, uv.y)
        : face == 3 ? vec3(uv.x, -1.0, -uv.y)
        : face == 4 ? vec3(uv.x, -uv.y, 1.0)
        : vec3(-uv.x, -uv.y, -1.0);

    return normalize(cube);

}

vec2 CubeUv(ivec2 texel, int size) {

    return (vec2(texel) + 0.5) * 2.0 / float(size) - 1.0;

}

// The face a direction meets, and where on it.
int CubeFace(vec3 p, out vec2 uv) {

    vec3 a = abs(p);

    if (a.x >= a.y && a.x >= a.z) {

        uv = vec2(p.x > 0.0 ? -p.z : p.z, -p.y) / a.x;

        return p.x > 0.0 ? 0 : 1;

    }

    if (a.y >= a.z) {

        uv = vec2(p.x, p.y > 0.0 ? p.z : -p.z) / a.y;

        return p.y > 0.0 ? 2 : 3;

    }

    uv = vec2(p.z > 0.0 ? p.x : -p.x, -p.y) / a.z;

    return p.z > 0.0 ? 4 : 5;

}

// The four neighbours of a texel, some way off along the axes of its face, and the vectors that turn differences between them into gradients along the ground.
struct Stencil {

    vec3 centre;

    vec3 east;
    vec3 west;
    vec3 north;
    vec3 south;

    vec3 across;
    vec3 along;

};

Stencil StencilAt(ivec3 texel, int size, float radius, float texels) {

    vec2 uv = CubeUv(texel.xy, size);
    float step = 2.0 * texels / float(size);

    Stencil s;

    s.centre = CubeDirection(texel.z, uv);
    s.east = CubeDirection(texel.z, uv + vec2(step, 0.0));
    s.west = CubeDirection(texel.z, uv - vec2(step, 0.0));
    s.north = CubeDirection(texel.z, uv + vec2(0.0, step));
    s.south = CubeDirection(texel.z, uv - vec2(0.0, step));

    vec3 a = (s.east - s.west) * radius;
    vec3 b = (s.north - s.south) * radius;
    float area = dot(s.centre, cross(a, b));

    s.across = cross(b, s.centre) / area;
    s.along = cross(s.centre, a) / area;

    return s;

}

Stencil StencilAt(ivec3 texel, int size, float radius) {

    return StencilAt(texel, size, radius, 1.0);

}

// A vector lying along the ground at one point carried to another along the great circle between them.
vec3 Transport(vec3 v, vec3 from, vec3 to) {

    return v - (from + to) * (dot(v, to) / (1.0 + dot(from, to)));

}

vec3 EastAt(vec3 up) {

    return normalize(cross(vec3(0.0, 1.0, 0.0), up) + vec3(0.0, 0.0, 1e-5));

}

// Warmth of the air in Celsius from how thick the upper layer stands: warm air is deep.
float AirTemperature(float upperDepth) {

    return 28.0 - 53.0 * clamp((1.55 - upperDepth / LayerDepth) / 1.1, -0.1, 1.2);

}

// Vapour a column holds when saturated, as a share of what it holds at 28 C (Clausius-Clapeyron).
float SaturationHumidity(float celsius) {

    return exp(0.065 * (celsius - 28.0));

}

uvec3 SphereHash(uvec3 v) {

    v = v * 1664525u + 1013904223u;

    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;

    v ^= v >> 16u;

    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;

    return v;

}

vec3 SphereRandom(ivec3 cell, uint seed) {

    return vec3(SphereHash(uvec3(cell + 4096) + uvec3(seed * 7919u, 0u, seed * 104729u)) & 0xFFFFFu) / float(0xFFFFF);

}

// Gradient noise over about -1 to 1.
float SphereNoise(vec3 p, uint seed) {

    ivec3 i = ivec3(floor(p));
    vec3 f = p - vec3(i);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);

    float sum = 0.0;

    for (int k = 0; k < 8; k++) {

        ivec3 corner = ivec3(k & 1, (k >> 1) & 1, k >> 2);
        vec3 gradient = SphereRandom(i + corner, seed) * 2.0 - 1.0;
        vec3 w = mix(1.0 - u, u, vec3(corner));

        sum += dot(gradient, f - vec3(corner)) * w.x * w.y * w.z;

    }

    return sum * 1.6;

}
