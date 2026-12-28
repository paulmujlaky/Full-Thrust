// The shore's clock and the sheet of water its waves throw up the beach, shared by the sea and by the ground it washes over.
#include "foam_web.glsl"

layout(set = 0, binding = 31) uniform sampler2DArray oceanBed;

const float ShoreGravity = 9.81;

// Slope of the nominal beach a train's phase is counted over, and metres its waterline lies out: the bed maps hold how far the swell, bent by the real bed, runs ahead of that. Must match ShoreSwell.
const float ShoreNominalSlope = 0.04;
const float ShoreNominalReach = 1.5;

// First of the layers that say how the swell reaches a point and how it lies there, and what the maps' whole turns wrap at; must match OceanBathymetry.
const int ShoreSwellLayer = 2;
const int ShoreLieLayer = 4;
const float ShoreTurnWrap = 1024.0;

// The swell trains reaching a shore: periods in seconds, whole in the hour the clock wraps at, their share of the swell's height, and phase seeds.
const vec2 ShorePeriods = vec2(3600.0 / 333.0, 3600.0 / 474.0);
const vec2 ShoreShares = vec2(0.85, 0.4);
const vec2 ShoreSeeds = vec2(0.17, 0.61);

// Share of its period a wave takes to run up the sand; the rest it takes to drain.
const float Uprush = 0.3;

float ShoreHash2(ivec2 cell) {

    uvec2 v = uvec2(cell) * uvec2(1664525u, 1013904223u);

    v.x += v.y * 2246822519u;
    v.y += v.x * 3266489917u;
    v ^= v >> 16u;
    v.x += v.y * 668265263u;

    return float(v.x & 0xFFFFu) / 65535.0;

}

float ShoreNoise2(vec2 p) {

    ivec2 i = ivec2(floor(p));
    vec2 f = p - vec2(i);
    vec2 u = f * f * (3.0 - 2.0 * f);

    float a = ShoreHash2(i);
    float b = ShoreHash2(i + ivec2(1, 0));
    float c = ShoreHash2(i + ivec2(0, 1));
    float d = ShoreHash2(i + ivec2(1, 1));

    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);

}

// Phase across the nominal beach at offshore metres x, and the wavenumber there: shallow-water waves run at sqrt(g h), so over a slope h = s x the phase is the integral of omega / sqrt(g s x).
float ShorePhase(float x, float omega, out float k) {

    float reach = max(x, 0.0) + ShoreNominalReach;
    float speed = sqrt(ShoreGravity * ShoreNominalSlope);

    k = omega / (speed * sqrt(reach));

    return 2.0 * omega * sqrt(reach) / speed;

}

// Every crest has a height of its own, taller every seventh or so and uneven along its length, so that parts of it break before others.
float ShoreCrest(float turns, vec2 absolute, float seed) {

    float crest = floor(turns + 0.5);
    float own = smoothstep(0.2, 0.8, 0.7 * ShoreNoise2(absolute * (1.0 / 75.0) + vec2(crest * 7.31, crest * 3.17 + seed * 40.0)) + 0.3 * ShoreNoise2(absolute * (1.0 / 21.0) - vec2(crest * 2.7, crest * 5.9)));
    float set = 0.5 + 0.5 * cos(crest * (6.2831853 / 7.0) + seed * 19.0);

    return mix(0.4 + 0.8 * own + 0.3 * set, 0.95, smoothstep(0.3, 0.5, abs(turns - crest)));

}

// How far a crest runs ahead of its place in the train, in periods: each wanders its own way, or all would copy the line of the coast.
float ShoreWander(float crest, vec2 absolute, float seed) {

    vec2 own = vec2(crest * 4.13 + seed * 17.0, crest * 9.7);

    return 0.55 * (ShoreNoise2(absolute * (1.0 / 110.0) + own) - 0.5) + 0.08 * (ShoreNoise2(absolute * (1.0 / 40.0) - own) - 0.5);

}

// The sea's swell reaching a coast, in metres: the ocean's own, with what the wind and the storms add.
float ShoreSwell(float wind) {

    return clamp((0.85 + 0.016 * wind * wind) * (1.0 + 0.3 * weather.nearby.z), 0.85, 4.5);

}

// Metres a tile of the foam's web covers on a shore, and of the finer copy its threads are made of.
const float ShoreWebTile = 12.0;
const float ShoreFineTile = 2.8;

// Share of the water a shore's net of old foam whitens on average.
const float ShoreLace = 0.24;

// Webs of foam over water: froth is dense bubbles, lace the thin net they leave, chunks the patches they come in. As much of each from however far.
void SampleFoamTexture(vec2 anchor, vec2 plane, vec2 shoreDir, float time, float pixel, out float froth, out float lace, out float chunks) {

    // Foam sways with each wave. Laying it out along the shore, or carrying it on with time, would shear it apart wherever the coast turns.
    vec2 p = plane - shoreDir * sin(time * 6.2831853 / ShorePeriods.x);

    vec4 web = WebAt(anchor / ShoreWebTile, p / ShoreWebTile, vec2(pixel / ShoreWebTile, 0.0), vec2(0.0, pixel / ShoreWebTile));
    vec4 fine = vec4(0.0, 0.0, 0.0, 1.0);

    if (pixel < 0.6) {

        // The threads slide slowly over the patches, so the net never stands still.
        fine = WebPlain(anchor / ShoreFineTile + vec2(time * 0.02, time * -0.013), p / ShoreFineTile, vec2(pixel / ShoreFineTile, 0.0), vec2(0.0, pixel / ShoreFineTile));

    }

    chunks = clamp(0.5 + 0.125 * web.z, 0.0, 1.0);
    lace = WebCover(2.0 * ShoreLace * chunks, 0.6 * web.x + 0.8 * fine.x, 0.36 * web.w + 0.64 * fine.w, 0.25).x;
    froth = smoothstep(0.24, 0.8, chunks * 0.75 + 0.15 - 0.06 * (0.6 * web.x + 0.8 * fine.x));

}

// The bed round a ground point: metres of water over it, negative on land, openness, metres offshore and exposure to the swell; open sea past the maps.
vec4 ShoreBed(vec2 plane) {

    for (int i = 0; i < 2; i++) {

        vec4 map = frame.waves[10 + i];
        vec2 uv = (plane - map.xy) / max(map.z, 1.0) + 0.5;

        if (map.w > 0.5 && all(greaterThan(uv, vec2(0.02))) && all(lessThan(uv, vec2(0.98)))) {

            return textureLod(oceanBed, vec3(uv, float(i)), 0.0);

        }

    }

    return vec4(1e4, 1.0, 1e4, 1.0);

}

// How the swell reaches a point, bent by the bed on its way (ShoreSwell).
struct ShoreLie {

    // Turns each train runs ahead of its phase over the nominal beach, and its height against a straight coast's.
    vec2 lead;
    vec2 gains;

    // The way the long train runs, as long as its wavenumber is against the nominal beach's, and the sine by which the short one veers from it.
    vec2 run;
    float veer;

    // Fall of the bed away from the shore.
    float slope;

};

// The near map gives way to the far one, whose crests keep to the contours, over a strip where both lie still.
ShoreLie ShoreLieAt(vec2 plane) {

    float beyond = 1.0;

    for (int i = 0; i < 2; i++) {

        vec4 map = frame.waves[10 + i];
        vec2 uv = (plane - map.xy) / max(map.z, 1.0) + 0.5;
        float edge = 2.0 * max(abs(uv.x - 0.5), abs(uv.y - 0.5));

        if (map.w < 0.5 || edge >= (i == 0 ? 0.96 : 1.0)) {

            beyond = i == 0 && map.w > 0.5 ? smoothstep(0.96, 1.0, edge) : 1.0;
            continue;

        }

        vec4 swell = textureLod(oceanBed, vec3(uv, float(ShoreSwellLayer + i)), 0.0);
        vec4 lie = textureLod(oceanBed, vec3(uv, float(ShoreLieLayer + i)), 0.0);
        float turns = map.w - 1.0;
        float upper = floor(turns / ShoreTurnWrap);
        float shown = i == 0 ? 1.0 - smoothstep(0.92, 0.96, edge) : beyond;

        return ShoreLie(swell.xy + vec2(turns - upper * ShoreTurnWrap, upper), swell.zw * shown, lie.xy, lie.w, lie.z);

    }

    return ShoreLie(vec2(0.0), vec2(1.0), vec2(1.0, 0.0), 0.0, 0.008);

}

// Height above the sea that the highest of the waves reach up a beach (Stockdon et al. 2006).
float ShoreRunUp(float swell, float slope) {

    float energy = swell * 1.56 * ShorePeriods.x * ShorePeriods.x;

    return 1.1 * (0.35 * slope * sqrt(energy) + 0.5 * sqrt(energy * (0.563 * slope * slope + 0.004)));

}

struct Swash {

    // Metres the sheet stands above this point's sand along the vertical, negative where it does not reach.
    float over;

    // 1 rushing in to -1 draining away.
    float flow;

    float foam;

    // How wet the waves before have left the sand.
    float wet;

};

// How high the wave that arrived `back` waves ago climbs here: fingers of the sheet run ahead of the rest.
float SwashReach(float arrived, float back, vec2 absolute, float runUp) {

    float crest = arrived - back;
    vec2 own = vec2(crest * 5.3, crest * 2.9);

    float fingers = 0.22 * (ShoreNoise2(absolute * (1.0 / 8.0) + own) - 0.5) + 0.08 * (ShoreNoise2(absolute * (1.0 / 2.2) - own) - 0.5);

    return runUp * (clamp(0.95 * ShoreCrest(crest, absolute, ShoreSeeds.x) - 0.38, 0.2, 1.0) + fingers);

}

// The wash at a point `height` metres above the sea, where the long train runs `lead` turns ahead: each bore that reaches the waterline runs up the sand, slowing, and drains back, leaving a line of foam where it turned.
Swash SwashAt(vec2 absolute, float lead, float height, float heightStep, float pixel, float runUp, float time, float froth, float lace) {

    Swash s;

    float omega = 6.2831853 / ShorePeriods.x;
    float k;
    float turns = (omega * time + ShorePhase(0.0, omega, k)) / 6.2831853 + lead + ShoreSeeds.x;
    float arrived = floor(turns);
    float since = turns - arrived;

    float reach = SwashReach(arrived, 0.0, absolute, runUp);
    float rising = clamp(since / Uprush, 0.0, 1.0);
    float falling = clamp((since - Uprush) / (1.0 - Uprush), 0.0, 1.0);
    float level = reach * (1.0 - (1.0 - rising) * (1.0 - rising) - 1.2 * pow(falling, 1.6));

    s.over = level - height;
    s.flow = since < Uprush ? 1.0 - rising : -smoothstep(0.0, 0.3, falling);
    s.foam = 0.0;

    if (s.over > 0.0) {

        float edge = exp(-s.over / (0.014 + 0.03 * runUp + heightStep));
        float sheet = exp(-s.over / (0.3 * runUp + 0.02));

        // Thick and white while it rushes in, thinning to a net as it drains.
        s.foam = max(edge * mix(0.45, 1.0, max(s.flow, 0.0)) * smoothstep(0.1, 0.5, froth + 0.35 * lace), sheet * mix(0.3 * lace, 0.7 * froth, max(s.flow, 0.0)) * (1.0 - 0.7 * falling));

    }

    float highest = since < Uprush ? level : reach;
    float width = 0.006 + 0.008 * runUp;

    // Stranded foam is loose bubbles, fine as grit and full of gaps.
    float bubbles = mix(0.5, 0.55 * ShoreNoise2(absolute * 5.3) + 0.45 * ShoreNoise2(absolute * 17.0), 1.0 - smoothstep(0.05, 0.3, pixel));
    float stranded = 0.75 * smoothstep(0.35, 0.8, bubbles + 0.3 * (froth - 0.5));

    s.wet = 0.0;

    for (int back = 0; back < 3; back++) {

        float turned = back == 0 ? reach : SwashReach(arrived, float(back), absolute, runUp);
        float age = since + float(back) - Uprush;

        // A later wave that climbs further sweeps the line away.
        if (age > 0.0 && (back == 0 || turned > highest)) {

            float off = (height - turned) / (width + heightStep);

            s.foam = max(s.foam, exp(-off * off) * exp(-0.55 * age) * stranded * width / (width + heightStep));

        }

        highest = max(highest, turned);
        s.wet = max(s.wet, (1.0 - 0.17 * max(age, 0.0)) * (1.0 - smoothstep(-0.02, 0.05 + 0.05 * runUp + heightStep, height - (age > 0.0 ? turned : level))));

    }

    return s;

}
