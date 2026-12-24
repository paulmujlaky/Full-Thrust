// What scouts find out ahead of the rays: one goes ahead of every square of rays, and marks the stretches of their way in which any of them may meet cloud, so that none has to look for it in clear air. Shared by cloud_scout.comp and cloud_march.comp. Needs common.glsl and cloud_history.glsl.

// Rays across the square behind each of the last scouts. Mirrors Rendering/Clouds/CloudRenderer.cs.
const int ScoutSpan = 4;

// Stretches a way is cut into. They grow with distance from the eye, once it is far past this many metres.
const int Stretches = 96;
const float EvenStretches = 3000.0;

// Craft and pad structures nearer than this never cut a ray short: the resolve would smear their outline over the sky behind, and the composite sorts out what stands before what.
const float NearScene = 3000.0;

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

// rgb a bit for each stretch that may hold cloud, a between which distances they lie.
layout(set = 1, binding = 6, rgba32ui) uniform uimage2D scouted;

// What a scout found, between two distances from the eye.
struct Way {

    float from;
    float to;

    // Doublings of distance in each stretch.
    float growth;

    uvec3 marks;

};

// The pixel a ray goes through this frame.
vec2 RayPixel(ivec2 ray) {

    return min((vec2(ray * pc.grid.z + pc.grid.xy) + 0.5) * VolumeScale(), frame.viewport.xy - 0.5);

}

vec3 RayDirection(vec2 pixel) {

    return ViewDirection(pixel * frame.viewport.zw * 2.0 - 1.0 + frame.jitter.xy);

}

// Metres across what a ray takes in at one metre: rather less than a texel of the resolved image, for what is finer still shows as it is resolved.
float RaySpread() {

    return RayWidth * VolumeScale() / (abs(frame.projection[1][1]) * frame.viewport.y);

}

// Between which distances a ray may meet cloud: from the top of them all to the ground, or to what else stands in its way. False where it passes the clouds by. The origin is the eye from the body's centre.
bool RayReach(vec3 origin, vec3 direction, vec2 pixel, out float from, out float to) {

    float near;
    float far;

    from = 0.0;
    to = 0.0;

    if (!RaySphere(origin, direction, frame.cloudWeather.x, near, far) || far <= 0.0) {

        return false;

    }

    float depth = texelFetch(sceneDepth, ivec2(pixel), 0).r;
    float scene = depth > 0.0 ? frame.projection[3][2] / depth / max(-(frame.view * vec4(direction, 0.0)).z, 1e-4) : 1e12;

    from = max(near, 0.0);
    to = min(far, scene < NearScene ? 1e12 : CloudReach(scene));

    if (RaySphere(origin, direction, frame.cloudWeather.z - 60.0, near, far) && near > 0.0) {

        to = min(to, near);

    }

    return true;

}

// Distances are kept to one part in a thousand, so they are taken a little too far apart.
uint PackReach(float from, float to) {

    return packHalf2x16(vec2(from * 0.999, to * 1.001) * 1e-3);

}

Way WayOf(uvec4 found) {

    vec2 reach = unpackHalf2x16(found.a) * 1000.0;

    return Way(reach.x, reach.y, max(log2((reach.y + EvenStretches) / (reach.x + EvenStretches)) / float(Stretches), 1e-6), found.rgb);

}

int StretchAt(Way way, float t) {

    return clamp(int(log2((t + EvenStretches) / (way.from + EvenStretches)) / way.growth), 0, Stretches - 1);

}

float StretchStart(Way way, int stretch) {

    return (way.from + EvenStretches) * exp2(way.growth * float(stretch)) - EvenStretches;

}

// Share of the way in which there may be cloud.
float ShareMarked(Way way) {

    ivec3 marked = bitCount(way.marks);

    return float(marked.x + marked.y + marked.z) / float(Stretches);

}

// Between which distances all the places lie where there may be cloud, the near one past the far one where there are none.
vec2 MarkedReach(Way way) {

    int first = Stretches;
    int last = -1;

    for (int i = 0; i < 3; i++) {

        first = way.marks[i] != 0u ? min(first, 32 * i + findLSB(way.marks[i])) : first;
        last = way.marks[i] != 0u ? 32 * i + findMSB(way.marks[i]) : last;

    }

    return vec2(StretchStart(way, first), StretchStart(way, last + 1));

}

// How far along a ray the next place lies where there may be cloud, from a distance on.
float Onward(Way way, float t) {

    int stretch = StretchAt(way, t);
    int word = stretch >> 5;
    uint left = way.marks[word] & (0xffffffffu << uint(stretch & 31));

    while (left == 0u && word < 2) {

        word++;
        left = way.marks[word];

    }

    if (left == 0u) {

        return 1e12;

    }

    int next = 32 * word + findLSB(left);

    return next > stretch ? max(StretchStart(way, next), t) : t;

}
