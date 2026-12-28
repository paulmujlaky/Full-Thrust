// After Overclock.js (MIT), wind-waves-wgsl.js and foam-web-wgsl.js.
// Patches that hide a tile's repeats, and the net that floating foam lies in, whose texels hold normal numbers so that a threshold whitens the same share at any mip.

// Must match OceanWaves.WebLayer and SeaPatches.Period.
const float WebLayer = 12.0;
const int PatchPeriod = 1024;

// The three patches round a point: where in the lattice, and the share of each. Most points have but one. Shares add up by their squares, as waves that know nothing of each other do.
struct TilePatches {

    ivec2 base;
    ivec2 first;
    vec3 share;

};

// Tiles to the lattice of patches; must match SeaPatches.Skew.
vec2 PatchSkew(vec2 tiles) {

    return vec2(tiles.x - 0.57735027 * tiles.y, 1.1547005 * tiles.y);

}

TilePatches PatchesAt(vec2 lattice) {

    vec2 corner = floor(lattice);
    vec2 f = lattice - corner;
    bool upper = f.x + f.y > 1.0;
    vec3 w = upper ? vec3(f.x + f.y - 1.0, 1.0 - f.y, 1.0 - f.x) : vec3(1.0 - f.x - f.y, f.x, f.y);
    vec3 near = max(w - max(w.x, max(w.y, w.z)) + 0.17, vec3(0.0));

    return TilePatches(ivec2(corner), ivec2(upper), near * inversesqrt(dot(near, near)));

}

// Where in the tile patch k begins.
vec2 PatchShift(TilePatches patches, int k) {

    uvec2 v = uvec2((patches.base + (k == 0 ? patches.first : ivec2(2 - k, k - 1))) & (PatchPeriod - 1));
    uint h = v.x * 374761393u + v.y * 668265263u;

    h = (h ^ (h >> 13u)) * 1274126177u;
    h ^= h >> 16u;

    return vec2(h & 0xFFFFu, h >> 16u) / 65536.0;

}

// Share of a normal distribution under x, and the number a share lies under (Winitzki); must match FoamWeb.
float ShareBelow(float x) {

    float u = 0.5 * x * x;

    return 0.5 + 0.5 * sign(x) * sqrt(1.0 - exp(-u * (1.27324 + 0.147 * u) / (1.0 + 0.147 * u)));

}

float NormalNumber(float share) {

    float s = clamp(share, 0.0001, 0.9999);
    float l = log(4.0 * s * (1.0 - s));
    float a = 4.33075 + 0.5 * l;

    return sign(s - 0.5) * sqrt(2.0 * max(sqrt(max(a * a - 6.802721 * l, 0.0)) - a, 0.0));

}

// How much of a pixel is white where a share of the water round it is, whose number here is n, and how thick the foam lies there, 0 to 1. hidden is the variance of the numbers the pixel spans, soft how soft the edges are.
vec2 WebCover(float share, float n, float hidden, float soft) {

    if (share < 0.0003) {

        return vec2(0.0);

    }

    float line = NormalNumber(share);
    float cover = ShareBelow((line * sqrt(1.0 + soft * soft) - n) * inversesqrt(hidden + soft * soft));

    return vec2(cover, mix(smoothstep(0.0, 1.2, line - n), 0.35, hidden));

}

// The web at offset from a far origin, both in tiles: lace, streaks drawn out along y, lumps, and the variance of the lace that the pixel hides, much the same as that of the streaks. A sum of the two would lose the threads to rounding.
vec4 WebAt(vec2 origin, vec2 offset, vec2 dx, vec2 dy) {

    vec2 lattice = PatchSkew(origin);
    TilePatches patches = PatchesAt(fract(lattice) + PatchSkew(offset));
    vec2 at = fract(origin) + offset;
    vec4 web = vec4(0.0);

    patches.base += ivec2(floor(lattice));

    for (int k = 0; k < 3; k++) {

        float share = patches.share[k];

        if (share > 0.0) {

            vec4 t = textureGrad(oceanWaves, vec3(at + PatchShift(patches, k), WebLayer), dx, dy);

            web += share * vec4(t.xyz, share * max(t.w - t.x * t.x, 0.0));

        }

    }

    return web;

}

// The same without patches, for finer copies whose repeats nobody sees by themselves.
vec4 WebPlain(vec2 origin, vec2 offset, vec2 dx, vec2 dy) {

    vec4 t = textureGrad(oceanWaves, vec3(fract(origin) + offset, WebLayer), dx, dy);

    return vec4(t.xyz, max(t.w - t.x * t.x, 0.0));

}
