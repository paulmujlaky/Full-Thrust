// Reflections, local ambient, the moon and soft shadows; included by common.glsl. Mirrors LightingUniforms in Rendering/Lighting/LightingUniforms.cs.

layout(set = 0, binding = 16) uniform Lighting {

    // xyz toward the brightest moon or planet in the sky, w the cosine of its angular radius.
    vec4 moonDirection;

    // rgb its light above the atmosphere in lux, for its phase; w 1 when it is the key light, which the shadow maps follow, instead of the sun.
    vec4 moonIlluminance;

    // Starlight, airglow and skyglow in lux, the same the whole night side over: rgb on a surface facing up, then on one facing down.
    vec4 nightSkyUp;
    vec4 nightSkyDown;

    // x the exposure last frame's images were captured with, y its reciprocal, z 1 when they hold a frame.
    vec4 history;

    // x 1 traces screen-space reflections, y their most steps, z thickness as a share of distance, w roughness past which they are skipped.
    vec4 reflection;

    // x 1 when the local probe holds a capture, y its finest size, z its mip count, w distance it stores for open sky.
    vec4 probe;

    // x 1 when the irradiance harmonics are valid, y their strength, z and w the distances over which they give way to the sky model.
    vec4 irradiance;

    // x 1 for contact-hardening shadows, y tangent of the key light's angular radius, z contact shadow reach in metres at 1 m, w its steps (0 off).
    vec4 shadowFilter;

    // x 1 when the green channel of the occlusion image holds this frame's key light visibility.
    vec4 shadowMask;

    // Per point light: x 1 when its shadow is a single map along its beam.
    vec4 lightShadowModes[8];

} lighting;

// Irradiance harmonics of the local probe, already convolved with the cosine lobe, in lux; written by probe_sh.comp.
layout(set = 0, binding = 21) uniform IrradianceHarmonics {

    vec4 coefficients[9];

} harmonics;

// Nearest scene depth (reverse-Z, so the largest value) over each cell; mip 0 is the prepass depth.
layout(set = 0, binding = 17) uniform sampler2D hiZDepth;

// Last frame's resolved colour, pre-exposed by lighting.history.x.
layout(set = 0, binding = 18) uniform sampler2D previousScene;

// Last frame's colour at half resolution and below, for glossy reflections and the probe.
layout(set = 0, binding = 19) uniform sampler2D scenePyramid;

// Octahedral radiance around the camera, pre-exposed by lighting.history.x, with the distance to what it saw in alpha.
layout(set = 0, binding = 20) uniform sampler2D localProbe;

// The sun cascades as raw depth, for the blocker search of soft shadows.
layout(set = 0, binding = 22) uniform sampler2DArray shadowDepth;

layout(set = 0, binding = 23) uniform sampler2D screenVelocity;

layout(set = 0, binding = 24) uniform sampler2D cloudDistance;
layout(set = 0, binding = 43) uniform sampler2D pastCloudDistance;

// Passes that draw into the velocity image read their reflections' motion from a copy taken before, named here.
#ifndef REFLECTION_VELOCITY
#define REFLECTION_VELOCITY screenVelocity
#endif

float InterleavedNoise(vec2 pixel) {

    return fract(52.9829189 * fract(dot(pixel, vec2(0.06711056, 0.00583715))));

}

// Frame-varying noise, so temporal accumulation averages the pattern away.
float TemporalNoise(vec2 pixel) {

    return InterleavedNoise(pixel + vec2(5.588238, 3.354543) * mod(frame.exposure.w * 60.0, 64.0));

}

// Local frame of the probe: y is the camera's up, so the sky fills the centre of the map and the fold sits below the horizon.
mat3 ProbeBasis() {

    vec3 up = frame.ambientUp.xyz;
    vec3 side = abs(up.z) < 0.9 ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0);
    vec3 east = normalize(cross(side, up));

    return mat3(east, up, cross(east, up));

}

vec2 SignNotZero(vec2 v) {

    return vec2(v.x >= 0.0 ? 1.0 : -1.0, v.y >= 0.0 ? 1.0 : -1.0);

}

// Octahedral map with y up, in [0, 1].
vec2 OctahedralUv(vec3 local) {

    local /= abs(local.x) + abs(local.y) + abs(local.z);

    vec2 p = local.xz;

    if (local.y < 0.0) {

        p = (1.0 - abs(p.yx)) * SignNotZero(p);

    }

    return p * 0.5 + 0.5;

}

// The unnormalised point on the octahedron; its length cubed is the inverse of the texel's solid angle density.
vec3 OctahedralPoint(vec2 uv) {

    vec2 p = uv * 2.0 - 1.0;
    vec3 n = vec3(p.x, 1.0 - abs(p.x) - abs(p.y), p.y);
    float t = max(-n.y, 0.0);

    n.x += n.x >= 0.0 ? -t : t;
    n.z += n.z >= 0.0 ? -t : t;

    return n;

}

vec3 ProbeDirection(vec2 uv) {

    return ProbeBasis() * normalize(OctahedralPoint(uv));

}

vec4 SampleProbe(vec3 direction, float lod) {

    return textureLod(localProbe, OctahedralUv(direction * ProbeBasis()), lod);

}

// GGX lobe width against the probe's texel angle; the map is about 4 / size radians per texel.
float ProbeLod(float roughness) {

    float a = max(roughness * roughness, 0.004);

    return clamp(log2(a * 1.5 * lighting.probe.y * 0.25), 0.0, lighting.probe.z - 1.0);

}

// Radiance from the probe along a ray from p, corrected for parallax with the distance it stored: p is seldom at the camera.
vec3 ProbeRadiance(vec3 p, vec3 r, float roughness) {

    vec3 offset = p - frame.cameraPosition.xyz;
    vec3 direction = r;

    // Blurry lobes hide the parallax error, so only sharp ones pay for the correction.
    if (dot(offset, offset) > 0.25 && roughness < 0.5) {

        float t = SampleProbe(r, 1.0).a;

        for (int i = 0; i < 2; i++) {

            vec3 q = offset + r * t;
            float reach = length(q);

            direction = q / max(reach, 1e-3);
            t = max(t + SampleProbe(direction, 1.0).a - reach, 0.0);

        }

        direction = normalize(offset + r * t);

    }

    return SampleProbe(direction, ProbeLod(roughness)).rgb * lighting.history.y;

}

// Irradiance at a normal from the probe's harmonics (Ramamoorthi and Hanrahan 2001).
vec3 ProbeIrradiance(vec3 n) {

    vec3 e = harmonics.coefficients[0].rgb * 0.282095
        + (harmonics.coefficients[1].rgb * n.y + harmonics.coefficients[2].rgb * n.z + harmonics.coefficients[3].rgb * n.x) * 0.488603
        + (harmonics.coefficients[4].rgb * (n.x * n.y) + harmonics.coefficients[5].rgb * (n.y * n.z) + harmonics.coefficients[7].rgb * (n.x * n.z)) * 1.092548
        + harmonics.coefficients[6].rgb * (0.315392 * (3.0 * n.z * n.z - 1.0))
        + harmonics.coefficients[8].rgb * (0.546274 * (n.x * n.x - n.y * n.y));

    return max(e, vec3(0.0));

}

// How far the camera's probe speaks for a point: fully near it, giving way to the sky model further out.
float ProbeWeight(vec3 p) {

    if (lighting.irradiance.x < 0.5) {

        return 0.0;

    }

    return 1.0 - smoothstep(lighting.irradiance.z, lighting.irradiance.w, length(p - frame.cameraPosition.xyz));

}

// Moonlight is lost against any daylight, so it is only worth adding where the sun has set; the test needs the body's centre, which only an atmosphere gives.
bool MoonlightMatters(vec3 p) {

    return AtmosphereEnabled() && dot(lighting.moonIlluminance.rgb, vec3(1.0)) > 0.0 && dot(PlanetRelative(p), frame.sunDirection.xyz) < 0.0;

}

// The night's sky at a point: starlight, airglow and skyglow, and air lit by the moon where it stands above this point's horizon.
vec3 NightIrradiance(vec3 p, vec3 n) {

    vec3 up = normalize(PlanetRelative(p));
    vec3 night = mix(lighting.nightSkyDown.rgb, lighting.nightSkyUp.rgb, dot(n, up) * 0.5 + 0.5);

    if (!MoonlightMatters(p)) {

        return night;

    }

    return night + AtmosphereIrradianceFrom(p, n, lighting.moonDirection.xyz, lighting.moonIlluminance.rgb);

}

// Pixel coordinates and reverse-Z depth of a world point in this frame's jittered projection, which the depth buffer used.
vec3 ScreenPoint(vec3 p) {

    vec4 clip = frame.viewProjection * vec4(p, 1.0);

    return vec3((clip.xy / clip.w * 0.5 + 0.5) * frame.viewport.xy, clip.z / clip.w);

}

float LinearDepth(float depth) {

    return frame.projection[3][2] / max(depth, 1e-12);

}

// Hierarchical-Z screen-space reflection (after Uludag 2014): rgb radiance in lux per steradian, a its confidence.
vec4 ScreenReflection(vec3 p, vec3 r, float roughness) {

    if (lighting.reflection.x < 0.5 || lighting.history.z < 0.5 || roughness > lighting.reflection.w) {

        return vec4(0.0);

    }

    vec3 forward = -vec3(frame.view[0][2], frame.view[1][2], frame.view[2][2]);
    float near = frame.projection[3][2];
    float viewZ = dot(p - frame.cameraPosition.xyz, forward);
    float toward = dot(r, forward);

    // Rays back towards the camera would reflect faces the screen never saw.
    float facing = smoothstep(-0.3, 0.1, toward);

    if (facing <= 0.0 || viewZ <= near * 2.0) {

        return vec4(0.0);

    }

    float reach = toward < 0.0 ? (viewZ - near * 2.0) / -toward : viewZ * 64.0 + 1000.0;
    vec3 start = ScreenPoint(p);
    vec3 end = ScreenPoint(p + r * reach);
    vec3 delta = end - start;

    // Clip the segment to the viewport.
    vec2 size = frame.viewport.xy;
    vec2 exit = mix((size - start.xy) / delta.xy, -start.xy / delta.xy, lessThan(delta.xy, vec2(0.0)));

    exit = mix(exit, vec2(1e9), lessThan(abs(delta.xy), vec2(1e-6)));
    delta *= clamp(min(exit.x, exit.y), 0.0, 1.0);

    float span = max(abs(delta.x), abs(delta.y));

    if (span < 1.0) {

        return vec4(0.0);

    }

    int maxLevel = min(textureQueryLevels(hiZDepth) - 1, 7);
    int steps = int(lighting.reflection.y);
    int level = 0;
    float t = (1.0 + TemporalNoise(start.xy)) / span;
    bool hit = false;

    for (int i = 0; i < steps && t < 1.0; i++) {

        vec3 q = start + delta * t;
        float cellSize = exp2(float(level));
        vec2 cell = floor(q.xy / cellSize);
        float sceneDepth = texelFetch(hiZDepth, ivec2(cell), level).r;

        vec2 boundary = (cell + step(0.0, delta.xy)) * cellSize;
        vec2 crossing = (boundary - start.xy) / delta.xy;

        crossing = mix(crossing, vec2(1e9), lessThan(abs(delta.xy), vec2(1e-6)));

        float leave = min(crossing.x, crossing.y) + 0.02 / span;

        if (q.z > sceneDepth) {

            float plane = delta.z < 0.0 ? (sceneDepth - start.z) / delta.z : 1e9;

            if (plane < leave) {

                t = max(plane, t);
                level = max(level - 1, 0);

            } else {

                t = leave;
                level = min(level + 1, maxLevel);

            }

            continue;

        }

        if (level > 0) {

            level--;
            continue;

        }

        // Behind the nearest surface here: a hit if within its thickness, else the ray passed behind it.
        float rayDistance = LinearDepth(q.z);
        float sceneDistance = LinearDepth(sceneDepth);

        if (rayDistance - sceneDistance < 0.25 + sceneDistance * lighting.reflection.z) {

            hit = true;
            t = clamp(t, 0.0, 1.0);
            break;

        }

        t = leave;

    }

    if (!hit) {

        return vec4(0.0);

    }

    vec2 uv = (start.xy + delta.xy * t) * frame.viewport.zw;
    vec2 previous = uv - texture(REFLECTION_VELOCITY, uv).rg;
    vec2 edge = smoothstep(vec2(0.0), vec2(0.06), previous) * smoothstep(vec2(0.0), vec2(0.06), 1.0 - previous);

    // Glossy rays read the pyramid at the width their lobe has spread to by the hit.
    float travel = length(delta.xy * t);
    float cone = travel * roughness * roughness * 1.2;
    vec3 sharp = textureLod(previousScene, previous, 0.0).rgb;
    vec3 blurred = textureLod(scenePyramid, previous, max(log2(max(cone, 1.0)) - 1.0, 0.0)).rgb;
    vec3 radiance = mix(sharp, blurred, smoothstep(1.0, 4.0, cone)) * lighting.history.y;

    float fade = 1.0 - smoothstep(lighting.reflection.w * 0.7, lighting.reflection.w, roughness);

    return vec4(radiance, edge.x * edge.y * facing * fade * (1.0 - smoothstep(0.85, 1.0, t)));

}

// Moonlight reaching a point through the atmosphere, in lux.
vec3 MoonIlluminanceAt(vec3 p) {

    vec3 light = lighting.moonIlluminance.rgb;

    if (!AtmosphereEnabled() || dot(light, light) <= 0.0) {

        return light;

    }

    vec3 q = PlanetRelative(p);
    float r = length(q);
    float zenith = dot(q / r, lighting.moonDirection.xyz);
    float sinHorizon = BottomRadius() / max(r, BottomRadius());
    float cosHorizon = -sqrt(max(1.0 - sinHorizon * sinHorizon, 0.0));
    float angularRadius = acos(lighting.moonDirection.w);

    return light * Transmittance(r, zenith) * smoothstep(-angularRadius, angularRadius, zenith - cosHorizon);

}

// The light the shadow maps follow: the sun, or at night the moon.
vec3 KeyLightDirection() {

    return lighting.moonIlluminance.w > 0.5 ? lighting.moonDirection.xyz : frame.sunDirection.xyz;

}

vec3 KeyIlluminanceAt(vec3 p) {

    return lighting.moonIlluminance.w > 0.5 ? MoonIlluminanceAt(p) : SunIlluminanceAt(p);

}

// The light the shadow maps do not follow still reaches what it can see, unshadowed: the moon on the night side from a camera in daylight, or the sun beyond the terminator from a moonlit night. Only an atmosphere gives the horizon that keeps it off the far side.
vec3 SecondaryIlluminanceAt(vec3 p, out vec3 direction) {

    if (lighting.moonIlluminance.w > 0.5) {

        direction = frame.sunDirection.xyz;

        return AtmosphereEnabled() ? SunIlluminanceAt(p) : vec3(0.0);

    }

    direction = lighting.moonDirection.xyz;

    return MoonlightMatters(p) ? MoonIlluminanceAt(p) : vec3(0.0);

}

// Contact shadows matter where cascade texels are coarse against what they shade: near the camera.
const float ContactShadowRange = 80.0;

// Short screen-space ray towards the key light, for the contact shadows the maps are too coarse to resolve.
float ContactShadow(vec3 p, vec3 normal) {

    int steps = int(lighting.shadowFilter.w);

    if (steps <= 0) {

        return 1.0;

    }

    vec3 l = KeyLightDirection();
    float distance = length(p - frame.cameraPosition.xyz);

    if (dot(normal, l) <= 0.0 || distance > ContactShadowRange) {

        return 1.0;

    }

    float reach = lighting.shadowFilter.z * clamp(distance, 2.0, 40.0);
    vec3 start = p + normal * (0.01 + distance * 0.001);
    vec3 first = ScreenPoint(start);
    float jitter = TemporalNoise(first.xy);
    float occlusion = 0.0;

    for (int i = 0; i < steps; i++) {

        float t = (float(i) + jitter) / float(steps);
        vec3 s = ScreenPoint(start + l * (reach * t * t));

        if (any(lessThan(s.xy, vec2(0.0))) || any(greaterThanEqual(s.xy, frame.viewport.xy))) {

            break;

        }

        float sampleDistance = LinearDepth(s.z);
        float sceneDistance = LinearDepth(texelFetch(hiZDepth, ivec2(s.xy), 0).r);
        float depth = sampleDistance - sceneDistance;

        // Occluded by something in front, but not by a far wall the ray merely passes in front of.
        if (depth > sampleDistance * 0.002 && depth < reach * 2.0 + sampleDistance * 0.01) {

            occlusion = 1.0;
            break;

        }

    }

    return 1.0 - occlusion * (1.0 - smoothstep(ContactShadowRange * 0.6, ContactShadowRange, distance));

}

// Roughness past which a reflection no longer takes the local probe's specular.
const float ProbeGlossy = 0.35;

// The environment's light along r: screen-space reflections over the local probe over the given sky, the last two dimmed by visibility.
vec3 SpecularEnvironment(vec3 p, vec3 r, float roughness, vec3 sky, float visibility, float local) {

    // The probe sees from the camera, so only a glossy lobe gains from it: a rough one took its trees and hills at grazing angles while ground past its reach took the open horizon, and the ground's sheen changed with distance.
    local *= lighting.probe.x > 0.5 ? 1.0 - smoothstep(ProbeGlossy, ProbeGlossy + 0.2, roughness) : 0.0;

    if (local > 0.0) {

        sky = mix(sky, ProbeRadiance(p, r, roughness), local);

    }

    vec4 traced = ScreenReflection(p, r, roughness);

    return mix(sky * visibility, traced.rgb, traced.a);

}

// For surfaces that shade their own specular, such as water: reflected radiance along r, with sky the analytic fallback.
vec3 SceneReflection(vec3 p, vec3 r, float roughness, vec3 sky) {

    return SpecularEnvironment(p, r, roughness, sky, 1.0, ProbeWeight(p));

}
