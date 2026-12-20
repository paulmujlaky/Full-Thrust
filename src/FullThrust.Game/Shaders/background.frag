#version 450

#include "common.glsl"

layout(location = 0) in vec2 vUv;

// Mirrors BackgroundPush in Rendering/BackgroundPass.cs.
layout(push_constant) uniform Push {

    // x star brightness scale, y Milky Way brightness scale, z angular size of a pixel in radians, w faintest magnitude.
    vec4 params;

} pc;

layout(location = 0) out vec4 outColor;

// Illuminance of a magnitude 0 star, in lux.
const float ZeroMagnitudeLux = 2.54e-6;

// Ecliptic world frame (Y north, X towards the equinox) to J2000 equatorial (Z north).
const float Obliquity = 0.40910518;

// How much deeper than physical the sky's cloud-shadow shafts are drawn: a little, so crepuscular rays read through haze without the shadowed air going darker than the clouds casting it.
const float ShaftStrength = 1.1;

// How much further the strongest shafts are deepened than faint ones.
const float ShaftBoost = 0.5;

// The least of the sky's brightness the shafts leave: light scattered beyond the shadow still reaches the eye, so even beside the sun a shaded sky never goes black.
const float ShaftFloor = 0.45;

// The shafts' table has one texel per several pixels: a cubic B-spline through it draws the beams as smooth fans where a bilinear read drew them as diamonds.
vec3 SmoothShafts(vec2 uv) {

    vec2 size = vec2(textureSize(skyShafts, 0));
    vec2 position = uv * size - 0.5;
    vec2 base = floor(position);
    vec2 f = position - base;
    vec2 f2 = f * f;
    vec2 f3 = f2 * f;
    vec2 w0 = (1.0 - 3.0 * f + 3.0 * f2 - f3) / 6.0;
    vec2 w1 = (4.0 - 6.0 * f2 + 3.0 * f3) / 6.0;
    vec2 w2 = (1.0 + 3.0 * f + 3.0 * f2 - 3.0 * f3) / 6.0;
    vec2 w3 = f3 / 6.0;
    vec2 g0 = w0 + w1;
    vec2 g1 = w2 + w3;
    vec2 h0 = (base - 0.5 + w1 / g0) / size;
    vec2 h1 = (base + 1.5 + w3 / g1) / size;

    return (texture(skyShafts, h0).rgb * g0.x + texture(skyShafts, vec2(h1.x, h0.y)).rgb * g1.x) * g0.y
        + (texture(skyShafts, vec2(h0.x, h1.y)).rgb * g0.x + texture(skyShafts, h1).rgb * g1.x) * g1.y;

}

// The sky with the light cloud shadows took from its air: the sky's own colour, dimmed by the share of its brightness the shadows took. The lost light comes from a fine per-column march and the sky from a coarse table that smears the Mie peak round the sun, so their colours never quite agree: subtracting channel by channel turned the air behind a sunlit cloud purple, and holding the shares in order turned it blue.
vec3 ShadowedSky(vec3 sky, vec3 lost) {

    const vec3 Luma = vec3(0.2126, 0.7152, 0.0722);

    float taken = dot(lost, Luma) / max(dot(sky, Luma), 1e-12);

    // Strong shadows are deepened most: a faint shaft stays a hint, while a low sun behind towering cloud throws beams that read across the whole sky.
    float deepened = taken * ShaftStrength * (1.0 + ShaftBoost * smoothstep(0.08, 0.4, taken));

    // Easing towards the floor, as one minus the shadow at first: a hard limit stood flat grey patches beside the sun.
    return sky * (ShaftFloor + (1.0 - ShaftFloor) * exp(-deepened / (1.0 - ShaftFloor)));

}

uvec3 Pcg3(uvec3 v) {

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

vec3 Random3(uvec3 seed) {

    return vec3(Pcg3(seed) & 0xFFFFFFu) / 16777215.0;

}

vec3 ToEquatorial(vec3 world) {

    vec3 ecliptic = vec3(world.x, -world.z, world.y);
    float c = cos(Obliquity);
    float s = sin(Obliquity);

    return vec3(ecliptic.x, ecliptic.y * c - ecliptic.z * s, ecliptic.y * s + ecliptic.z * c);

}

vec3 FromRaDec(float raDeg, float decDeg) {

    float ra = radians(raDeg);
    float dec = radians(decDeg);

    return vec3(cos(dec) * cos(ra), cos(dec) * sin(ra), sin(dec));

}

// Cube-face cell coordinates for a direction: face index and position on it in [0, 1).
vec3 CubeFace(vec3 d) {

    vec3 a = abs(d);

    if (a.x >= a.y && a.x >= a.z) {

        return vec3(d.x > 0.0 ? 0.0 : 1.0, vec2(d.y, d.z) / a.x * 0.5 + 0.5);

    }

    if (a.y >= a.z) {

        return vec3(d.y > 0.0 ? 2.0 : 3.0, vec2(d.x, d.z) / a.y * 0.5 + 0.5);

    }

    return vec3(d.z > 0.0 ? 4.0 : 5.0, vec2(d.x, d.y) / a.z * 0.5 + 0.5);

}

vec3 FromCubeFace(float face, vec2 uv) {

    vec2 p = uv * 2.0 - 1.0;

    if (face < 0.5) return normalize(vec3(1.0, p.x, p.y));
    if (face < 1.5) return normalize(vec3(-1.0, p.x, p.y));
    if (face < 2.5) return normalize(vec3(p.x, 1.0, p.y));
    if (face < 3.5) return normalize(vec3(p.x, -1.0, p.y));
    if (face < 4.5) return normalize(vec3(p.x, p.y, 1.0));

    return normalize(vec3(p.x, p.y, -1.0));

}

// Blackbody-ish tint from a 0..1 temperature parameter, red dwarfs to blue giants.
vec3 StarColor(float t) {

    vec3 cool = vec3(1.0, 0.62, 0.38);
    vec3 sunlike = vec3(1.0, 0.93, 0.84);
    vec3 hot = vec3(0.68, 0.78, 1.0);

    return t < 0.6 ? mix(cool, sunlike, t / 0.6) : mix(sunlike, hot, (t - 0.6) / 0.4);

}

float GalacticLatitude(vec3 equatorial) {

    return asin(clamp(dot(equatorial, FromRaDec(192.85948, 27.12825)), -1.0, 1.0));

}

// Stars on three cube grids, one per magnitude range, with real-sky counts (N(<m) ~ 10^(0.47 m)).
vec3 Stars(vec3 equatorial) {

    vec3 sum = vec3(0.0);
    float pixel = pc.params.z;
    float plane = exp(-pow(GalacticLatitude(equatorial) / 0.35, 2.0));

    const float resolutions[3] = float[](24.0, 96.0, 384.0);
    const float occupancies[3] = float[](0.25, 0.27, 0.35);
    const float brightest[3] = float[](-1.5, 4.0, 7.0);
    const float faintest[3] = float[](4.0, 7.0, 10.0);

    vec3 face = CubeFace(equatorial);

    for (int layer = 0; layer < 3; layer++) {

        float resolution = resolutions[layer];
        vec2 cell = floor(face.yz * resolution);
        vec3 r = Random3(uvec3(uvec2(cell), uint(face.x) * 7u + uint(layer) * 131u));

        float occupancy = occupancies[layer] * (layer == 0 ? 1.0 : 0.6 + 0.8 * plane);

        if (r.x > occupancy) {

            continue;

        }

        float low = pow(10.0, 0.47 * brightest[layer]);
        float high = pow(10.0, 0.47 * faintest[layer]);
        float magnitude = log(mix(low, high, r.y)) / (0.47 * log(10.0));

        if (magnitude > pc.params.w) {

            continue;

        }

        vec2 jitter = 0.2 + 0.6 * Random3(uvec3(uvec2(cell), uint(layer) + 977u)).xy;
        vec3 star = FromCubeFace(face.x, (cell + jitter) / resolution);

        float angle = acos(clamp(dot(star, equatorial), -1.0, 1.0));
        float sigma = pixel * 0.5;
        float weight = exp(-0.5 * angle * angle / (sigma * sigma)) / (6.2831853 * sigma * sigma);

        float lux = ZeroMagnitudeLux * pow(10.0, -0.4 * magnitude);

        sum += StarColor(r.z) * lux * weight;

    }

    return sum * pc.params.x;

}

float ValueNoise3(vec3 p) {

    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    uvec3 c = uvec3(ivec3(i) + 4096);

    float n000 = Random3(c).x;
    float n100 = Random3(c + uvec3(1, 0, 0)).x;
    float n010 = Random3(c + uvec3(0, 1, 0)).x;
    float n110 = Random3(c + uvec3(1, 1, 0)).x;
    float n001 = Random3(c + uvec3(0, 0, 1)).x;
    float n101 = Random3(c + uvec3(1, 0, 1)).x;
    float n011 = Random3(c + uvec3(0, 1, 1)).x;
    float n111 = Random3(c + uvec3(1, 1, 1)).x;

    return mix(mix(mix(n000, n100, u.x), mix(n010, n110, u.x), u.y), mix(mix(n001, n101, u.x), mix(n011, n111, u.x), u.y), u.z);

}

float Fbm(vec3 p) {

    float sum = 0.0;
    float amplitude = 0.5;

    for (int i = 0; i < 5; i++) {

        sum += ValueNoise3(p) * amplitude;
        p *= 2.03;
        amplitude *= 0.5;

    }

    return sum;

}

// The Milky Way: a diffuse band about the galactic plane, brightest towards the centre, crossed by dust lanes.
vec3 MilkyWay(vec3 equatorial) {

    float latitude = GalacticLatitude(equatorial);
    float toCentre = dot(equatorial, FromRaDec(266.405, -28.936)) * 0.5 + 0.5;

    float band = exp(-pow(latitude / (0.12 + 0.1 * toCentre), 2.0));
    float bulge = exp(-pow(latitude / 0.22, 2.0)) * pow(toCentre, 6.0);

    float clouds = Fbm(equatorial * 6.0);
    float dust = smoothstep(0.45, 0.75, Fbm(equatorial * 11.0 + 3.1)) * exp(-pow(latitude / 0.05, 2.0));

    // About 2e-4 cd/m2 at its brightest, which is how dim the real band is.
    float luminance = 2.0e-4 * (band * (0.35 + 0.65 * clouds) + bulge * 1.5) * (1.0 - 0.8 * dust);

    return luminance * mix(vec3(0.75, 0.82, 1.0), vec3(1.0, 0.88, 0.72), toCentre) * pc.params.y;

}

// Solar disc with limb darkening, normalised so the disc delivers the sun's illuminance.
vec3 SunDisc(vec3 direction) {

    float cosRadius = frame.sunDirection.w;
    float cosAngle = dot(direction, frame.sunDirection.xyz);

    if (cosAngle < cosRadius) {

        return vec3(0.0);

    }

    float solidAngle = 6.2831853 * (1.0 - cosRadius);
    float radius = acos(cosRadius);
    float r = acos(clamp(cosAngle, -1.0, 1.0)) / max(radius, 1e-6);
    float mu = sqrt(max(1.0 - r * r, 0.0));
    float limb = (1.0 - 0.6 * (1.0 - mu)) / (1.0 - 0.6 / 3.0);

    return frame.sunIlluminance.rgb / solidAngle * limb;

}

void main() {

    vec3 direction = ViewDirection(vUv * 2.0 - 1.0);
    vec3 equatorial = ToEquatorial(direction);

    vec3 sky = vec3(0.0);
    vec3 transmittance = vec3(1.0);

    if (AtmosphereEnabled()) {

        vec3 origin = PlanetRelative(frame.cameraPosition.xyz);
        float r = length(origin);
        bool ground = HitsGround(origin, direction);

        // The same altitude weight that hands the ground's haze from froxels to a per-pixel march hands the sky from its table to one, so sky and haze agree at every height.
        float marched = frame.aerialPerspective.w;

        if (marched < 1.0) {

            sky = SkyViewLuminance(origin, direction, frame.sunDirection.xyz);

        }

        if (marched > 0.0) {

            sky = mix(sky, IntegrateScattering(origin, direction, frame.sunDirection.xyz, 32, 1e12, CameraHaze()).luminance, marched);

        }

        if (r < TopRadius()) {

            if (frame.aerialPerspective.z > 0.5) {

                // Near a low sun the froxels resolve the Mie peak better than the table, so what shadows take can exceed it. Shafts are deepened past the physical share so crepuscular rays read through haze.
                sky = ShadowedSky(sky, max(SmoothShafts(vUv), vec3(0.0)));

            }

            // Under a moon's shadow the sky overhead goes dark while low, long paths reach the lit air beyond it.
            if (EclipseNear()) {

                sky *= EclipseSky(origin, direction);

            }

        }

        // From space a ray grazing the limb crosses the air symmetrically about its lowest point, twice the path from there to the top.
        float along = dot(origin, direction);
        float lowest = sqrt(max(r * r - along * along, 0.0));
        vec3 limb = along < 0.0 ? Transmittance(lowest, 0.0) : vec3(1.0);

        transmittance = ground ? vec3(0.0) : (r < TopRadius() ? Transmittance(r, along / r) : limb * limb);

        sky *= frame.sunIlluminance.rgb;

        // Under overcast or storm decks, soften the clear-sky horizon band so it never gleams brighter than the clouds and fog meeting it.
        if (frame.cloudShell.w > 0.0 && r < frame.cloudWeather.x) {

            vec3 camBody = QuaternionRotate(frame.cloudRotation, frame.cameraPosition.xyz - frame.cloudShell.xyz);
            float overcast = OvercastAmount(WeatherSystems(camBody), StormSystems(camBody));

            if (overcast > 0.01) {

                float underCloud = 1.0 - smoothstep(frame.cloudShell.w, mix(frame.cloudShell.w, frame.cloudWeather.x, 0.45), r);
                vec3 up = origin / r;
                vec3 diffuseHorizon = AtmosphereIrradiance(frame.cameraPosition.xyz, up) / PI;
                float horizonBand = 1.0 - smoothstep(-0.02, 0.25, dot(direction, up));

                sky = mix(sky, diffuseHorizon * 0.92, overcast * underCloud * horizonBand * 0.85);

            }

        }

        // After dusk the moon lights the same air: a full moon gives a blue sky some four hundred thousand times fainter than day.
        float sunElevation = dot(origin / r, frame.sunDirection.xyz);

        if (sunElevation < 0.1 && dot(weather.moonIlluminance.rgb, vec3(1.0)) > 0.0) {

            sky += IntegrateScattering(origin, direction, weather.moonDirection.xyz, 10, 1e12, CameraHaze()).luminance * weather.moonIlluminance.rgb;

        }

        vec3 glow = Airglow(origin, direction, BottomRadius());

        sky += glow * (r < TopRadius() ? transmittance : vec3(1.0));

    }

    vec3 radiance = sky + (Stars(equatorial) + MilkyWay(equatorial) + SunDisc(direction)) * transmittance;

    // Ground fog hides the sky near the horizon and dims it overhead; rays out of the layer see a finite amount of it.
    radiance = ApplyFog(radiance, frame.cameraPosition.xyz + direction * 1.0e6, 1.0);

    outColor = vec4(Expose(radiance), 1.0);

}
