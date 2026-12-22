// Shared by scene shaders. Mirrors FrameUniforms in Rendering/FrameResources.cs.

layout(set = 0, binding = 0) uniform Frame {

    mat4 view;
    mat4 projection;
    mat4 viewProjection;
    mat4 inverseViewProjection;

    vec4 cameraPosition;

    vec4 sunDirection;
    vec4 sunIlluminance;

    vec4 ambientUp;
    vec4 skyIrradiance;
    vec4 groundIrradiance;

    vec4 exposure;

    // The sun's cascades, the planet-scale horizon map, then six cube faces for each point light.
    mat4 shadowViewProjection[53];
    vec4 shadowSplits;
    vec4 shadowTexel;

    // x cascade count (0 disables), y normal offset in texels, z filter radius in texels, w tints cascades.
    vec4 shadowParams;

    // x: 1 when the ambient occlusion image holds this frame's result.
    vec4 aoParams;

    // Atmosphere of the nearest body with one. Centre xyz and bottom radius w.
    vec4 atmosphereCenter;

    // x top radius, y Mie anisotropy, z 1 when enabled, w ozone half width.
    vec4 atmosphereShape;

    // Coefficients per metre at the surface; w holds the scale height, the ozone peak altitude, the boundary-layer aerosol multiple (mieExtinction) or its top (groundAlbedo).
    vec4 rayleighScattering;
    vec4 mieScattering;
    vec4 mieExtinction;
    vec4 ozoneAbsorption;
    vec4 groundAlbedo;

    // x furthest distance, y slice count, z 1 when enabled.
    vec4 aerialPerspective;

    // Width, height and their reciprocals.
    vec4 viewport;

    // Nearest cloud layer for shadows: centre xyz and inner radius w; outer radius, coverage, 1 / weather scale and drift; world-to-body rotation.
    vec4 cloudShell;
    vec4 cloudWeather;
    vec4 cloudRotation;

    // Point lights such as engine plumes: xyz position, w softening radius; rgb intensity in candela; x count.
    vec4 lightPositions[8];
    vec4 lightIntensities[8];
    vec4 lightDirections[8];
    vec4 lightCount;

    // Bodies that can pass in front of the sun: xyz centre relative to the camera, w radius; rgb of the sunlight each leaks into its umbra.
    vec4 occluders[2];
    vec4 occluderGlow[2];

    // Last frame's view-projection in last frame's render-local space, and this frame's, both without the sub-pixel jitter.
    mat4 previousViewProjection;
    mat4 unjitteredViewProjection;

    // xy: this frame's jitter in NDC; zw: last frame's.
    vec4 jitter;

    // Per terrain body: where a point of the rotating ground was last frame, as a small rotation about its centre plus a shift.
    mat4 terrainMotion[4];
    vec4 terrainCenter[4];

    // x world size of a horizon-map texel, y 1 when the map is valid, z one over its resolution.
    vec4 horizonShadow;

    // x 1 when the point lights have shadow maps, y their near plane, z one over their resolution.
    vec4 lightShadow;

    // xyz: a point fixed to the ground below, in render-local space; maps snap their texels to it.
    vec4 groundAnchor;

    // The nearest sea's wave frame: [0] east and [1] north in render-local axes, with w the floating origin's plane coordinates; [2] downwind cosine, sine, terrain slot, 1 when set; [3..6] each cascade's two lookups at the floating origin; [7] the camera's vertical and its height above the sea; [8] sea level radius, the wind the spectrum holds, choppiness; [9] render-local to body-frame rotation.
    vec4 waves[10];

    // x: the terrain slot of the body the volumes hang over, or -1; y: render pixels per march texel across; z: radians the cloud layer drifted round its axis since last frame; w: weather seconds since last frame.
    vec4 volumeBody;

    // xy: the output's size, which temporal anti-aliasing resolves to; z: render pixels per output pixel, for detail that should fade with the pixels shown rather than those rendered; w: frames rendered, wrapped.
    vec4 outputSize;

    // x: 1 when the cloud march ran last frame, so cloudDistance holds what it saw; y: frames old its texels may be (interleaved, each is marched every fourth); z: time warp, simulated seconds per real second.
    vec4 cloudCover;

    // Exhaust columns, four vectors each: origin and radius, axis and length, then last frame's origin and axis; x of the count.
    vec4 plumes[16];
    vec4 plumeCount;

} frame;

layout(set = 0, binding = 1) uniform sampler2DArrayShadow shadowMap;
layout(set = 0, binding = 2) uniform sampler2D ambientOcclusion;
layout(set = 0, binding = 3) uniform sampler2D transmittanceLut;
layout(set = 0, binding = 4) uniform sampler2D multiScatterLut;
layout(set = 0, binding = 5) uniform sampler2D skyViewLut;
layout(set = 0, binding = 6) uniform sampler2D irradianceLut;
layout(set = 0, binding = 7) uniform sampler3D aerialPerspective;
layout(set = 0, binding = 8) uniform sampler3D cloudNoise;
layout(set = 0, binding = 11) uniform sampler3D weatherMap;
layout(set = 0, binding = 9) uniform sampler2D skyShafts;
layout(set = 0, binding = 10) uniform sampler2D cloudShadowMap;
layout(set = 0, binding = 12) uniform sampler3D aerialTransmittance;
layout(set = 0, binding = 13) uniform sampler2DShadow horizonShadowMap;
layout(set = 0, binding = 14) uniform sampler2DArrayShadow lightShadowMap;
layout(set = 0, binding = 15) uniform sampler2DArray oceanWaves;

// Surface climate atlas (Layer 0: lift, tempC, moisture, land; Layer 1: marineDeck, dust, convective, biome).
layout(set = 0, binding = 25) uniform sampler2DArray climateAtlas;

layout(set = 0, binding = 26) uniform sampler3D surfaceSkyLut;

// Storm structure ring map: r anvil canopy, g convective core, b shelf/scud, a precip/charge.
layout(set = 0, binding = 27) uniform sampler3D stormMap;

const float PI = 3.14159265359;

#include "remap.glsl"

#include "atmosphere.glsl"

#include "lighting.glsl"

// World-space view ray through an NDC position, built in view space so it stays exact far from the floating origin.
vec3 ViewDirection(vec2 ndc) {

    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);

    return normalize(transpose(mat3(frame.view)) * view);

}

// Where a ground point of a terrain body was last frame, in last frame's render-local space.
vec3 PreviousTerrainPosition(int body, vec3 world) {

    mat4 motion = frame.terrainMotion[body];

    return world + mat3(motion) * (world - frame.terrainCenter[body].xyz) + motion[3].xyz;

}

vec3 QuaternionRotate(vec4 q, vec3 v);

// Where a point of the cloud layer was last frame: the layer drifts east round the body's axis with its wind (CloudDrifted), so it is turned back by the frame's drift before riding the ground. Under time warp the drift is tens of metres a frame, and history reprojected with the ground alone trailed every cloud.
vec3 PreviousCloudPosition(int body, vec3 world) {

    float turn = frame.volumeBody.z;

    if (turn != 0.0 && frame.cloudShell.w > 0.0) {

        vec3 relative = world - frame.cloudShell.xyz;
        vec3 b = QuaternionRotate(frame.cloudRotation, relative);
        float s = sin(turn);
        float h = 2.0 * sin(0.5 * turn) * sin(0.5 * turn);

        // The turn's offset alone, so a radius of thousands of kilometres keeps its precision.
        vec3 shift = vec3(-b.x * h - b.z * s, 0.0, b.x * s - b.z * h);

        // Smoke and steam on the ground stay with it; only what stands at the layer's height drifts.
        float aloft = smoothstep(frame.cloudShell.w - 600.0, frame.cloudShell.w, length(relative));

        world += QuaternionRotate(vec4(-frame.cloudRotation.xyz, frame.cloudRotation.w), shift) * aloft;

    }

    return PreviousTerrainPosition(body, world);

}

float VolumeScale();

// Transmission through cloud below which what stands behind it no longer shows: the composite blots it out to this share, under the dither.
const float CloudHiddenTransmission = 0.015;

// Whether last frame's march found the cloud in front of this ground point all but opaque at every texel round where the point was then: a pass behind may skip its shading, which the composite would hide. Storm towers and decks seen from high up hid whole screens of sea and land that still paid full price. Not under time warp past a few times real speed, where the clouds move and change further between frames than the ring of texels covers: ground left blank behind a cloud's trailing edge showed as a dark smear.
bool CloudHidden(int body, vec3 world) {

    if (frame.cloudCover.x < 0.5 || body < 0 || frame.cloudCover.z > 3.0 || frame.volumeBody.w > 1.0) {

        return false;

    }

    vec4 clip = frame.previousViewProjection * vec4(PreviousTerrainPosition(body, world), 1.0);

    if (clip.w <= 0.0) {

        return false;

    }

    // Last frame's march cast its rays through jittered pixels.
    vec2 uv = (clip.xy / clip.w + frame.jitter.zw) * 0.5 + 0.5;
    ivec2 size = textureSize(cloudDistance, 0);
    ivec2 centre = ivec2(floor(uv * frame.viewport.xy / VolumeScale()));

    if (any(lessThan(centre, ivec2(1))) || any(greaterThanEqual(centre, size - 1))) {

        return false;

    }

    // The ring of texels covers how far cloud may slip against the ground in the frames since its texels were marched; a camera fast enough to slide the ground further than that keeps shading.
    vec4 now = frame.unjitteredViewProjection * vec4(world, 1.0);
    vec2 moved = (clip.xy / clip.w - now.xy / max(now.w, 1e-6)) * 0.5 * frame.viewport.xy / VolumeScale();

    if (now.w <= 0.0 || length(moved) * frame.cloudCover.y > 2.0) {

        return false;

    }

    for (int y = -1; y <= 1; y++) {

        for (int x = -1; x <= 1; x++) {

            vec2 seen = texelFetch(cloudDistance, centre + ivec2(x, y), 0).rg;

            // Volumes riding a craft move with it, not the ground.
            if (seen.x <= 0.0 || seen.y > CloudHiddenTransmission) {

                return false;

            }

        }

    }

    return true;

}

#ifdef CLOUD_HIDDEN_QUAD
// CloudHidden agreed by the whole 2x2 quad, so a fragment shader may return on it without breaking its neighbours' derivatives. Fragment shaders that want it enable GL_KHR_shader_subgroup_quad and define CLOUD_HIDDEN_QUAD before including this file.
bool CloudHiddenQuad(int body, vec3 world) {

    bool hidden = CloudHidden(body, world);

    return hidden && subgroupQuadSwapHorizontal(hidden) && subgroupQuadSwapVertical(hidden) && subgroupQuadSwapDiagonal(hidden);

}
#endif

// Screen-space motion in UV units from clip positions without jitter: this frame's and last frame's.
vec2 ScreenVelocity(vec4 current, vec4 previous) {

    return (current.xy / current.w - previous.xy / previous.w) * 0.5;

}

// Alpha of dry ground the ocean must not cover: just over the 1 all else writes, since exhaust is later told by how far it multiplies alpha down.
const float DryGround = 1.001953125;

// Scene shaders write pre-exposed radiance so fp16 targets never see raw lux values.
vec3 Expose(vec3 radiance) {

    return min(radiance * frame.exposure.x, vec3(64000.0));

}

// Near a body with an atmosphere its sky and ground light; elsewhere the camera's hemisphere of planetshine.
vec3 AmbientIrradiance(vec3 p, vec3 n) {

    float t = dot(n, frame.ambientUp.xyz) * 0.5 + 0.5;
    vec3 hemisphere = mix(frame.groundIrradiance.rgb, frame.skyIrradiance.rgb, t);
    float weight = AtmosphereWeight(p);

    if (weight <= 0.0) {

        return hemisphere;

    }

    // Beneath the sunlit sky: moonlight scattered by the air, then starlight, airglow and skyglow.
    vec3 atmosphere = AtmosphereIrradiance(p, n) + NightIrradiance(p, n);

    return mix(hemisphere, atmosphere, weight);

}

float CloudWeather(sampler3D noise, vec3 body, float inverseScale, float drift, float coverage);

// Within the first distance of the camera a point shares its sky-view table; past the second it may lie under another sun, and the surface sky table gives the sky over its own ground.
const float CameraSkyNear = 4000.0;
const float CameraSkyFar = 12000.0;

// Sky radiance in lux per steradian seen from p along a direction above its horizon; callers widen it towards the irradiance for rough lobes.
vec3 SkyRadianceAt(vec3 p, vec3 direction) {

    float local = 1.0 - smoothstep(CameraSkyNear, CameraSkyFar, length(p - frame.cameraPosition.xyz));
    vec3 sky = vec3(0.0);

    if (local > 0.0) {

        sky = SkyViewLuminance(PlanetRelative(frame.cameraPosition.xyz), direction, frame.sunDirection.xyz) * local;

    }

    if (local < 1.0) {

        sky += SurfaceSkyLuminance(normalize(PlanetRelative(p)), direction, frame.sunDirection.xyz) * (1.0 - local);

    }

    return sky * frame.sunIlluminance.rgb;

}

vec3 EnvironmentRadiance(vec3 p, vec3 direction, float roughness) {

    vec3 hemisphere = AmbientIrradiance(p, direction) / PI;
    float weight = AtmosphereWeight(p);

    if (weight <= 0.0) {

        vec3 toBody = frame.cameraPosition.xyz + frame.occluders[0].xyz - p;
        float distance = length(toBody);
        float radius = frame.occluders[0].w;
        if (roughness < 0.48 && radius > distance * 0.001 && distance > radius) {

            vec3 center = toBody / distance;
            float ratio = radius / distance;
            float rim = sqrt(max(1.0 - ratio * ratio, 0.0));
            float mu = dot(center, direction);
            float spread = max(0.002, roughness * roughness * ratio);
            float disc = smoothstep(rim - spread, rim + spread, mu);
            float hit = mu - sqrt(max(0.0, mu * mu - rim * rim));
            vec3 groundNormal = normalize(direction * hit - center);
            float day = max(0.0, dot(groundNormal, frame.sunDirection.xyz));
            vec3 tint = AtmosphereEnabled() ? vec3(0.12, 0.18, 0.25) : vec3(0.16, 0.15, 0.14);
            vec3 globe = frame.sunIlluminance.rgb * tint * day * disc / PI;
            return mix(globe, hemisphere, smoothstep(0.16, 0.48, roughness));

        }

        return hemisphere;

    }

    // The point's own horizon and sky: the camera's, used for every point, gave the night sea the camera's twilight and the sea below an orbiting camera black space.
    vec3 planet = PlanetRelative(p);
    float r = max(length(planet), BottomRadius() + 1.0);
    vec3 up = normalize(planet);
    float horizon = -sqrt(max(1.0 - BottomRadius() * BottomRadius() / (r * r), 0.0));
    float mu = dot(direction, up);

    // Just below the horizon the far surface is lost in sky-lit haze, so it fades to the ground over several degrees, not at an edge.
    float below = smoothstep(0.0, 0.15, horizon - mu);
    vec3 skyward = normalize(direction + up * max(horizon + 0.002 - mu, 0.0));
    vec3 sky = SkyRadianceAt(p, skyward);

    if (roughness < 0.36 && frame.cloudShell.w > 0.0 && mu > horizon) {

        vec3 relative = p - frame.cloudShell.xyz;
        float near;
        float far;
        if (length(relative) < frame.cloudShell.w && RaySphere(relative, direction, frame.cloudShell.w, near, far)) {

            vec3 body = QuaternionRotate(frame.cloudRotation, relative + direction * far);
            float cloud = CloudWeather(cloudNoise, body, frame.cloudWeather.z, frame.cloudWeather.w, frame.cloudWeather.y);
            float day = max(0.0, dot(up, frame.sunDirection.xyz));
            float visibility = (1.0 - roughness / 0.36) * smoothstep(horizon, horizon + 0.10, mu);
            sky = mix(sky, frame.sunIlluminance.rgb * (0.22 * day / PI), smoothstep(0.03, 0.55, cloud) * visibility);

        }

    }

    vec3 environment = below > 0.0 ? mix(sky, AtmosphereIrradiance(p, -up) / PI, below) : sky;

    environment += NightIrradiance(p, direction) / PI;

    return mix(hemisphere, environment, weight);

}

float DistributionGgx(float nh, float roughness) {

    float a = roughness * roughness;
    float a2 = a * a;
    float d = nh * nh * (a2 - 1.0) + 1.0;

    return a2 / (PI * d * d);

}

float VisibilitySmithGgx(float nv, float nl, float roughness) {

    float a = roughness * roughness;
    float gv = nl * sqrt(nv * nv * (1.0 - a * a) + a * a);
    float gl = nv * sqrt(nl * nl * (1.0 - a * a) + a * a);

    return 0.5 / max(gv + gl, 1e-5);

}

vec3 FresnelSchlick(float vh, vec3 f0) {

    return f0 + (1.0 - f0) * pow(1.0 - vh, 5.0);

}

vec3 FresnelSchlickRoughness(float nv, vec3 f0, float roughness) {

    return f0 + (max(vec3(1.0 - roughness), f0) - f0) * pow(1.0 - nv, 5.0);

}

// Share of the environment a surface reflects, the split-sum integral of its whole BRDF (Karis 2014's analytic fit): the Fresnel term alone ignores how rough relief masks itself at grazing angles, and gave matte ground far off a sky-bright sheen it never shows up close.
vec3 EnvironmentBrdf(float nv, vec3 f0, float roughness) {

    vec4 r = roughness * vec4(-1.0, -0.0275, -0.572, 0.022) + vec4(1.0, 0.0425, 1.04, -0.04);
    float a004 = min(r.x * r.x, exp2(-9.28 * nv)) * r.x + r.y;
    vec2 ab = vec2(-1.04, 1.04) * a004 + r.zw;

    return f0 * ab.x + ab.y;

}

struct Surface {

    vec3 albedo;
    float metallic;
    float roughness;
    float occlusion;
    vec3 emissive;

    // Normal-incidence reflectance of a dielectric: 0.04 for most, 0.02 for water.
    float reflectance;

    // The smooth surface beneath any normal map, and the sine of the light elevation below which its relief hides it from point lights.
    vec3 geometricNormal;
    float relief;

    // 1 for the porous dust of an airless body, which follows a lunar law rather than Lambert's.
    float regolith;

    // How far the camera's probe may stand in for the surroundings: 1 for craft and structures by the eye, 0 for open ground and its plants, which a probe fading with distance lit in a ring that followed the camera.
    float probe;

};

float BeamWeight(int index, vec3 towardLight) {

    vec4 beam = frame.lightDirections[index];
    if (beam.w <= 0.0) {

        return 1.0;

    }

    // A real luminaire's beam fades over a wide penumbra rather than ending at a hard rim.
    float t = smoothstep(beam.w - 0.15, mix(beam.w, 1.0, 0.7), -dot(beam.xyz, towardLight));

    return t * t;

}

float CloudShadow(vec3 worldPosition, float blur);
float CloudShadow(vec3 worldPosition);
float CloudCoverAbove(vec3 worldPosition);

// Shadow matrices of the point lights start after the sun's cascades and the horizon map. Mirrors LightShadowMaps.FirstMatrix.
const int LightShadowFirst = 5;

// Where a point falls in a point light's shadow maps: one map along a spotlight's beam, else the cube of maps around it. Mirrors LightShadowMaps.cs.
// False when the light has no maps or the point is too near it; coord holds the map coordinates, layer and comparison depth.
bool LightShadowCoord(int index, vec3 p, vec3 normal, out vec4 coord) {

    coord = vec4(0.0);

    if (frame.lightShadow.x < 0.5 || lighting.lightShadowModes[index].y > 0.5) {

        return false;

    }

    const vec3 forwards[6] = vec3[](vec3(1.0, 0.0, 0.0), vec3(-1.0, 0.0, 0.0), vec3(0.0, 1.0, 0.0), vec3(0.0, -1.0, 0.0), vec3(0.0, 0.0, 1.0), vec3(0.0, 0.0, -1.0));
    const vec3 ups[6] = vec3[](vec3(0.0, 1.0, 0.0), vec3(0.0, 1.0, 0.0), vec3(0.0, 0.0, 1.0), vec3(0.0, 0.0, 1.0), vec3(0.0, 1.0, 0.0), vec3(0.0, 1.0, 0.0));

    vec3 toSurface = p - frame.lightPositions[index].xyz;
    float range = length(toSurface);

    // A texel widens with distance; stepping off the surface by about one keeps it from shading itself.
    toSurface += normal * (range * frame.lightShadow.z * 3.0 + 0.02);

    float layer = float(index * 6);

    if (lighting.lightShadowModes[index].x > 0.5) {

        vec4 clip = frame.shadowViewProjection[LightShadowFirst + index * 6] * vec4(frame.lightPositions[index].xyz + toSurface, 1.0);

        if (clip.w <= frame.lightShadow.y) {

            return false;

        }

        coord = vec4(clip.xy / clip.w * 0.5 + 0.5, layer, clip.z / (clip.w * 0.985));

        return true;

    }

    vec3 a = abs(toSurface);
    int face = a.x >= a.y && a.x >= a.z ? (toSurface.x > 0.0 ? 0 : 1) : a.y >= a.z ? (toSurface.y > 0.0 ? 2 : 3) : (toSurface.z > 0.0 ? 4 : 5);

    vec3 forward = forwards[face];
    vec3 up = ups[face];
    vec3 right = cross(forward, up);

    float depth = dot(toSurface, forward);

    if (depth <= frame.lightShadow.y) {

        return false;

    }

    coord = vec4(vec2(dot(toSurface, right), -dot(toSurface, up)) / depth * 0.5 + 0.5, layer + float(face), frame.lightShadow.y / (depth * 0.985));

    return true;

}

bool PointLightFaint(int index, float distanceSquared) {

    vec3 intensity = frame.lightIntensities[index].rgb;

    return max(intensity.r, max(intensity.g, intensity.b)) * frame.exposure.x < 1e-6 * distanceSquared;

}

// Visibility of a point light from a surface, through four bilinear comparisons.
float LightShadow(int index, vec3 p, vec3 normal) {

    vec4 coord;

    if (!LightShadowCoord(index, p, normal, coord)) {

        return 1.0;

    }

    float sum = 0.0;

    for (int y = 0; y < 2; y++) {

        for (int x = 0; x < 2; x++) {

            sum += texture(lightShadowMap, vec4(coord.xy + (vec2(x, y) - 0.5) * frame.lightShadow.z * 1.5, coord.z, coord.w));

        }

    }

    return sum * 0.25;

}

// Layers a surface may carry over its base: a clear coat, and the highlight of brushed metal stretched along its tangent.
struct SurfaceLayers {

    float clearCoat;
    float clearCoatRoughness;

    // Positive stretches highlights along the tangent, negative across it.
    float anisotropy;
    vec3 tangent;

};

SurfaceLayers NoLayers() {

    return SurfaceLayers(0.0, 0.0, 0.0, vec3(0.0));

}

// GGX stretched along the tangent, with its height-correlated visibility (Heitz 2014, as parametrised in Filament).
float AnisotropicSpecular(vec3 n, vec3 t, vec3 v, vec3 l, vec3 h, float roughness, float anisotropy) {

    vec3 b = normalize(cross(n, t));
    float a = roughness * roughness;
    float at = max(a * (1.0 + anisotropy), 0.002);
    float ab = max(a * (1.0 - anisotropy), 0.002);

    float th = dot(t, h);
    float bh = dot(b, h);
    float nh = dot(n, h);
    float d = th * th / (at * at) + bh * bh / (ab * ab) + nh * nh;
    float distribution = 1.0 / (PI * at * ab * d * d);

    float nv = max(dot(n, v), 1e-4);
    float nl = max(dot(n, l), 0.0);
    float lv = nl * length(vec3(at * dot(t, v), ab * dot(b, v), nv));
    float ll = nv * length(vec3(at * dot(t, l), ab * dot(b, l), nl));

    return distribution * 0.5 / max(lv + ll, 1e-5);

}

// Light reflected towards v per lux arriving from l, the cosine included.
vec3 SurfaceLight(Surface s, SurfaceLayers layers, vec3 n, vec3 v, vec3 l, float roughness, vec3 f0) {

    float nl = max(dot(n, l), 0.0);
    float nv = max(dot(n, v), 1e-4);

    if (s.regolith > 0.0) {

        // Lommel-Seeliger with a little Lambert (the lunar-Lambert law): no limb darkening at full phase, a hard terminator at the quarters.
        float lunar = mix(nl, 2.0 * nl / max(nl + nv, 1e-4), 0.7);

        // Opposition surge: looking down the light, every grain hides its own shadow.
        float phase = acos(clamp(dot(l, v), -1.0, 1.0));
        float surge = 1.0 + 0.55 / (1.0 + tan(phase * 0.5) / 0.07);

        return s.albedo / PI * lunar * surge;

    }

    if (nl <= 0.0) {

        return vec3(0.0);

    }

    vec3 h = normalize(l + v);
    float nh = max(dot(n, h), 0.0);
    float vh = max(dot(v, h), 0.0);
    vec3 f = FresnelSchlick(vh, f0);

    float lobe = layers.anisotropy != 0.0 ? AnisotropicSpecular(n, layers.tangent, v, l, h, roughness, layers.anisotropy) : DistributionGgx(nh, roughness) * VisibilitySmithGgx(nv, nl, roughness);
    vec3 diffuse = (1.0 - f) * (1.0 - s.metallic) * s.albedo / PI;

    // Rough surfaces scatter more light back toward the viewer at grazing angles.
    float grazing = 2.0 * roughness * vh * vh - 0.5;
    float diffuseResponse = (1.0 + grazing * pow(1.0 - nl, 5.0)) * (1.0 + grazing * pow(1.0 - nv, 5.0));
    vec3 color = (diffuse * diffuseResponse + lobe * f) * nl;

    if (layers.clearCoat > 0.0) {

        // The coat lies smooth over any normal map; Kelemen's visibility suits its thin layer.
        vec3 coatNormal = s.geometricNormal;
        float coatRoughness = clamp(layers.clearCoatRoughness, 0.045, 1.0);
        float coatFresnel = FresnelSchlick(vh, vec3(0.04)).x * layers.clearCoat;
        float coat = DistributionGgx(max(dot(coatNormal, h), 0.0), coatRoughness) * 0.25 / max(vh * vh, 1e-4) * coatFresnel;

        color = color * (1.0 - coatFresnel) + coat * max(dot(coatNormal, l), 0.0);

    }

    return color;

}

// Overcast near the camera greys the analytic sky and its light, which know nothing of the clouds; the probe sees them itself.
void CloudOvercast(vec3 p, vec3 n, vec3 sun, inout vec3 irradiance, inout vec3 sky) {

    vec3 relative = p - frame.cloudShell.xyz;

    if (frame.cloudShell.w <= 0.0 || length(relative) >= frame.cloudShell.w) {

        return;

    }

    vec3 up = normalize(relative);
    // The shadow map looks along the sun, so once it is low the cloud it finds stands far off, or at night across the planet: the sky is greyed by the cloud overhead instead. Taken along the sun, far sea at night reflected a clear sky as a bright horizon line.
    float alongSun = smoothstep(0.1, 0.3, dot(up, frame.sunDirection.xyz));
    float cover = mix(CloudCoverAbove(p), clamp(1.0 - CloudShadow(p), 0.0, 1.0), alongSun);
    float skyView = 0.5 + 0.5 * dot(n, up);
    float daylight = max(dot(up, frame.sunDirection.xyz), 0.0);
    vec3 transmitted = sun * daylight * cover;

    // Cloud bases redistribute part of the intercepted sunlight across the sky hemisphere.
    vec3 luma = vec3(0.2126, 0.7152, 0.0722);
    float diffuseSky = dot(transmitted, luma) * mix(0.085, 0.38, skyView);

    irradiance = mix(irradiance, vec3(dot(irradiance, luma)), cover) + diffuseSky;
    sky = mix(sky, vec3(dot(sky, luma)) * 0.55 + irradiance * (0.45 / PI), cover);

}

vec3 ShadeSurfaceLayered(Surface s, SurfaceLayers layers, vec3 p, vec3 n, vec3 v, float shadow) {

    float roughness = clamp(s.roughness, 0.045, 1.0);
    float nv = max(dot(n, v), 1e-4);
    vec3 f0 = mix(vec3(s.reflectance), s.albedo, s.metallic);

    // One directional key light, which the shadow maps follow: the sun, or at night the moon, when the sun has no light left.
    vec3 key = KeyIlluminanceAt(p);
    vec3 direct = SurfaceLight(s, layers, n, v, KeyLightDirection(), roughness, f0) * key * shadow;
    vec3 secondaryDirection;
    vec3 secondary = SecondaryIlluminanceAt(p, secondaryDirection);

    if (dot(secondary, vec3(1.0)) > 0.0 && dot(n, secondaryDirection) > 0.0) {

        direct += SurfaceLight(s, layers, n, v, secondaryDirection, roughness, f0) * secondary;

    }

    // Brushed metal reflects its surroundings smeared across the brushing: bend the reflection normal towards it.
    vec3 reflectionNormal = n;

    if (layers.anisotropy != 0.0) {

        vec3 b = normalize(cross(n, layers.tangent));
        vec3 grain = layers.anisotropy >= 0.0 ? b : layers.tangent;
        vec3 bent = cross(cross(grain, v), grain);

        reflectionNormal = normalize(mix(n, bent, abs(layers.anisotropy) * clamp(5.0 * roughness, 0.0, 1.0)));

    }

    vec3 r = reflect(-v, reflectionNormal);
    vec3 irradiance = AmbientIrradiance(p, n);
    vec3 sky = EnvironmentRadiance(p, r, roughness);

    CloudOvercast(p, n, key, irradiance, sky);

    vec3 eclipse = EclipseSkylight(p);

    irradiance *= eclipse;

    // The sky model is unfiltered, so rough lobes lean on its irradiance; the probe's mips are filtered already.
    sky = mix(sky, irradiance / PI, roughness) * eclipse;

    float local = ProbeWeight(p) * s.probe;

    if (local > 0.0) {

        irradiance = mix(irradiance, ProbeIrradiance(n), local * lighting.irradiance.y);

    }

    // Specular occlusion from the ambient occlusion (Lagarde 2014) and from reflections that dip under the surface's horizon.
    float specularVisibility = clamp(pow(nv + s.occlusion, exp2(-16.0 * roughness - 1.0)) - 1.0 + s.occlusion, 0.0, 1.0);
    float horizon = clamp(1.0 + dot(r, s.geometricNormal), 0.0, 1.0);

    specularVisibility *= horizon * horizon;

    vec3 ambientF = EnvironmentBrdf(nv, f0, roughness);
    vec3 reflected = SpecularEnvironment(p, r, roughness, sky, specularVisibility, local);
    vec3 ambient = (1.0 - ambientF) * (1.0 - s.metallic) * s.albedo * irradiance / PI * s.occlusion + ambientF * reflected;

    if (layers.clearCoat > 0.0) {

        vec3 coatR = reflect(-v, s.geometricNormal);
        float coatRoughness = clamp(layers.clearCoatRoughness, 0.045, 1.0);
        float coatFresnel = EnvironmentBrdf(max(dot(s.geometricNormal, v), 1e-4), vec3(0.04), coatRoughness).x * layers.clearCoat;
        vec3 coatSky = EnvironmentRadiance(p, coatR, coatRoughness) * eclipse;

        ambient = ambient * (1.0 - coatFresnel) + coatFresnel * SpecularEnvironment(p, coatR, coatRoughness, coatSky, specularVisibility, local);

    }

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 toLight = frame.lightPositions[i].xyz - p;
        float distanceSquared = dot(toLight, toLight) + frame.lightPositions[i].w * frame.lightPositions[i].w;
        vec3 pl = toLight * inversesqrt(max(dot(toLight, toLight), 1e-6));

        // Unshadowed lights still cannot reach below the surface they skim, nor past the relief of rough ground.
        float skim = dot(s.geometricNormal, pl);
        float exposed = s.relief > 0.0 ? smoothstep(0.0, s.relief, skim) : step(0.0, skim);
        float reach = exposed * BeamWeight(i, pl);

        // A plume tens of kilometres up adds nothing the display can show, so its shadow is not looked up either.
        if (reach <= 0.0 || dot(n, pl) <= 0.0 || PointLightFaint(i, distanceSquared)) {

            continue;

        }

        reach *= LightShadow(i, p, s.geometricNormal);

        // A light the size of a plume blurs its highlight: widen roughness by its angular size (Karis 2013).
        float pointRoughness = sqrt(clamp(roughness * roughness + frame.lightPositions[i].w * inversesqrt(distanceSquared) * 0.5, 0.0, 1.0));

        direct += SurfaceLight(s, layers, n, v, pl, pointRoughness, f0) * frame.lightIntensities[i].rgb / distanceSquared * reach;

    }

    return direct + ambient + s.emissive;

}

vec3 ShadeSurface(Surface s, vec3 p, vec3 n, vec3 v, float shadow) {

    return ShadeSurfaceLayered(s, NoLayers(), p, n, v, shadow);

}

// A matt bed lit by the key light and the sky as if no water stood over it; it reflects nothing the water above would not hide.
vec3 BedLight(vec3 albedo, vec3 p, vec3 n, float shadow, float occlusion) {

    vec3 key = KeyIlluminanceAt(p);
    vec3 secondaryDirection;
    vec3 secondary = SecondaryIlluminanceAt(p, secondaryDirection);
    vec3 irradiance = AmbientIrradiance(p, n);
    vec3 sky = vec3(0.0);

    CloudOvercast(p, n, key, irradiance, sky);

    return albedo / PI * (key * max(dot(n, KeyLightDirection()), 0.0) * shadow + secondary * max(dot(n, secondaryDirection), 0.0) + irradiance * EclipseSkylight(p) * occlusion);

}

float ViewDepth(vec3 worldPosition) {

    return -(frame.view * vec4(worldPosition, 1.0)).z;

}

int ShadowCascade(float viewDepth) {

    int count = int(frame.shadowParams.x);

    for (int i = 0; i < count; i++) {

        if (viewDepth < frame.shadowSplits[i]) {

            return i;

        }

    }

    return count;

}

// Vogel disc: even coverage for any tap count, turned per pixel so its pattern becomes noise that temporal accumulation removes.
vec2 VogelDisc(int i, int count, float angle) {

    float r = sqrt((float(i) + 0.5) / float(count));
    float theta = float(i) * 2.399963 + angle;

    return r * vec2(cos(theta), sin(theta));

}

// Contact-hardening shadows (PCSS, Fernando 2005): the penumbra widens with the gap between blocker and receiver, by the key light's angular size.
float SampleCascade(int cascade, vec3 worldPosition, vec3 normal, bool soft) {

    vec3 offset = normal * frame.shadowTexel[cascade] * frame.shadowParams.y;
    vec4 clip = frame.shadowViewProjection[cascade] * vec4(worldPosition + offset, 1.0);
    vec2 uv = clip.xy * 0.5 + 0.5;

    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))) || clip.z > 1.0) {

        return 1.0;

    }

    vec2 texel = 1.0 / vec2(textureSize(shadowMap, 0).xy);

    // The box is as deep as it is wide, so one unit of depth spans the whole map.
    float texelWorld = frame.shadowTexel[cascade];
    float depthRange = texelWorld * float(textureSize(shadowMap, 0).x);
    float spread = lighting.shadowFilter.y;

    // Blockers up to about 40 m above the receiver can widen its penumbra; where that stays within two texels, the tent filter already covers it.
    float search = spread * 40.0 / texelWorld;

    if (!soft || lighting.shadowFilter.x < 0.5 || search < 2.0) {

        // 3x3 bilinear comparison taps: a smooth 4x4-texel tent around the receiver, scaled by the filter radius.
        float sum = 0.0;

        for (int y = 0; y < 3; y++) {

            for (int x = 0; x < 3; x++) {

                sum += texture(shadowMap, vec4(uv + (vec2(x, y) - 1.0) * texel * frame.shadowParams.z * 1.33, float(cascade), clip.z));

            }

        }

        return sum / 9.0;

    }

    float angle = InterleavedNoise(ScreenPoint(worldPosition).xy) * 6.2831853;

    search = min(search, 16.0);

    float blockers = 0.0;
    float blockerDepth = 0.0;

    for (int i = 0; i < 12; i++) {

        float depth = textureLod(shadowDepth, vec3(uv + VogelDisc(i, 12, angle) * search * texel, float(cascade)), 0.0).r;

        if (depth > clip.z) {

            blockers += 1.0;
            blockerDepth += depth;

        }

    }

    if (blockers == 0.0) {

        return 1.0;

    }

    float gap = (blockerDepth / blockers - clip.z) * depthRange;
    float radius = clamp(gap * spread / texelWorld, frame.shadowParams.z, 12.0);
    float sum = 0.0;

    for (int i = 0; i < 16; i++) {

        sum += texture(shadowMap, vec4(uv + VogelDisc(i, 16, angle) * radius * texel, float(cascade), clip.z));

    }

    return sum / 16.0;

}

// Terrain shadows past the cascades, from one map fitted to the visible face of the nearest body.
float HorizonShadow(vec3 worldPosition, vec3 normal) {

    if (frame.horizonShadow.y < 0.5) {

        return 1.0;

    }

    // Texels here span metres to kilometres; a full texel of offset would lift valley floors over the ridges that shade them.
    vec3 offset = normal * frame.horizonShadow.x * 0.6;
    vec4 clip = frame.shadowViewProjection[4] * vec4(worldPosition + offset, 1.0);
    vec2 uv = clip.xy * 0.5 + 0.5;

    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))) || clip.z > 1.0 || clip.z < 0.0) {

        return 1.0;

    }

    float texel = frame.horizonShadow.z;
    float sum = 0.0;

    for (int y = 0; y < 3; y++) {

        for (int x = 0; x < 3; x++) {

            sum += texture(horizonShadowMap, vec3(uv + (vec2(x, y) - 1.0) * texel * 1.33, clip.z));

        }

    }

    // Fades out at the map's rim rather than ending on a line.
    float edge = max(abs(uv.x - 0.5), abs(uv.y - 0.5)) * 2.0;

    return mix(sum / 9.0, 1.0, smoothstep(0.92, 1.0, edge));

}

// Key light visibility from the cascades; the last tenth of each cascade blends into the next so seams do not show. Soft adds contact hardening.
float CascadeShadow(vec3 worldPosition, vec3 normal, bool soft) {

    int count = int(frame.shadowParams.x);

    if (count == 0) {

        return 1.0;

    }

    float depth = ViewDepth(worldPosition);
    int cascade = ShadowCascade(depth);

    if (cascade >= count) {

        return HorizonShadow(worldPosition, normal);

    }

    float shadow = SampleCascade(cascade, worldPosition, normal, soft);

    float end = frame.shadowSplits[cascade];
    float start = cascade == 0 ? 0.0 : frame.shadowSplits[cascade - 1];
    float blend = smoothstep(end - (end - start) * 0.1, end, depth);

    if (blend > 0.0) {

        float next = cascade + 1 < count ? SampleCascade(cascade + 1, worldPosition, normal, soft) : HorizonShadow(worldPosition, normal);

        shadow = mix(shadow, next, blend);

    }

    return shadow;

}

vec3 CascadeTint(vec3 worldPosition) {

    const vec3 tints[5] = vec3[](vec3(1.0, 0.35, 0.35), vec3(0.35, 1.0, 0.35), vec3(0.35, 0.5, 1.0), vec3(1.0, 1.0, 0.35), vec3(1.0));

    return frame.shadowParams.w > 0.5 ? tints[min(ShadowCascade(ViewDepth(worldPosition)), 4)] : vec3(1.0);

}

// Screen-space occlusion with Jimenez's multi-bounce fit, which brightens it on light surfaces.
float ScreenOcclusion(vec2 fragCoord, vec3 albedo) {

    if (frame.aoParams.x < 0.5) {

        return 1.0;

    }

    float visibility = texelFetch(ambientOcclusion, ivec2(fragCoord), 0).r;
    float luminance = dot(albedo, vec3(0.2126, 0.7152, 0.0722));

    float a = 2.0404 * luminance - 0.3324;
    float b = -4.7951 * luminance + 0.6417;
    float c = 2.7552 * luminance + 0.6903;

    return max(visibility, ((visibility * a + b) * visibility + c) * visibility);

}

// The overlay can show the raw occlusion in place of the shaded scene.
vec4 SceneOutput(vec3 radiance, vec3 worldPosition, vec2 fragCoord) {

    if (frame.aoParams.y > 0.5) {

        return vec4(texelFetch(ambientOcclusion, ivec2(fragCoord), 0).rrr, 1.0);

    }

    return vec4(Expose(ApplyAerialPerspective(radiance, worldPosition, fragCoord)), 1.0);

}

// Metres of water past which the sea floor sends no light back up, and is left unlit.
const float SeaFloorSeen = 60.0;

// Metres a lake's level surface stands over its own bed's shore value at least; on the sea floor the two agree.
const float LakeRise = 1.0;

vec3 QuaternionRotate(vec4 q, vec3 v) {

    vec3 t = 2.0 * cross(q.xyz, v);

    return v + q.w * t + cross(q.xyz, t);

}

// Weather at a body-fixed point, from planet_weather.comp: r cloud depth, g cirrus cover, b cumuliform share, a low and middle cloud cover. Filtering in depth blends one keyframe into the next.
vec4 WeatherSystems(vec3 body) {

    vec3 p = normalize(body);
    vec2 uv = 0.5 - vec2(atan(p.z, p.x) / (2.0 * PI), asin(clamp(p.y, -1.0, 1.0)) / PI);
    vec2 size = vec2(textureSize(weatherMap, 0).xy);

    uv.y = clamp(uv.y, 0.5 / size.y, 1.0 - 0.5 / size.y);

    // Cubic B-spline from four bilinear taps: a 20 km texel seen from orbit never shows its square.
    vec2 texel = uv * size - 0.5;
    vec2 f = fract(texel);
    vec2 base = floor(texel);
    vec2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0;
    vec2 w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0;
    vec2 w3 = f * f * f / 6.0;
    vec2 g0 = w0 + w1;
    vec2 g1 = 1.0 - g0;
    vec2 h0 = (base - 0.5 + w1 / g0) / size;
    vec2 h1 = (base + 1.5 + w3 / g1) / size;
    float w = weather.keyframe.x;

    return g0.y * (g0.x * textureLod(weatherMap, vec3(h0.x, h0.y, w), 0.0) + g1.x * textureLod(weatherMap, vec3(h1.x, h0.y, w), 0.0))
        + g1.y * (g0.x * textureLod(weatherMap, vec3(h0.x, h1.y, w), 0.0) + g1.x * textureLod(weatherMap, vec3(h1.x, h1.y, w), 0.0));

}

// Storm structure at a body-fixed point, from weather_grid.comp: r anvil canopy, g convective core, b shelf/scud, a precip/charge.
vec4 StormSystems(vec3 body) {

    vec3 p = normalize(body);
    vec2 uv = 0.5 - vec2(atan(p.z, p.x) / (2.0 * PI), asin(clamp(p.y, -1.0, 1.0)) / PI);
    vec2 size = vec2(textureSize(stormMap, 0).xy);

    uv.y = clamp(uv.y, 0.5 / size.y, 1.0 - 0.5 / size.y);

    return textureLod(stormMap, vec3(uv, weather.keyframe.x), 0.0);

}

// Surface climate Layer 0: r base lift (m), g temperature (C), b moisture (0..1), a land share (0..1).
vec4 ClimateLayer0(vec3 body) {

    vec3 p = normalize(body);
    vec2 uv = 0.5 - vec2(atan(p.z, p.x) / (2.0 * PI), asin(clamp(p.y, -1.0, 1.0)) / PI);

    return textureLod(climateAtlas, vec3(uv, 0.0), 0.0);

}

// Surface climate Layer 1: r marine deck, g dust potential, b convective potential, a normalized biome id.
vec4 ClimateLayer1(vec3 body) {

    vec3 p = normalize(body);
    vec2 uv = 0.5 - vec2(atan(p.z, p.x) / (2.0 * PI), asin(clamp(p.y, -1.0, 1.0)) / PI);

    return textureLod(climateAtlas, vec3(uv, 1.0), 0.0);

}

float CloudWeather(sampler3D noise, vec3 body, float inverseScale, float drift, float coverage) {

    vec3 coord = body * inverseScale + vec3(drift, 0.0, 0.0);
    float cover = max(WeatherSystems(body).a, max(StormSystems(body).r * 0.9, StormSystems(body).g));
    float billow = texture(noise, coord).r;

    return clamp(cover * coverage * (0.7 + 0.6 * billow), 0.0, 1.0);

}

// Side of the square the cloud shadow map covers across the sunlight.
const float CloudShadowExtent = 64000.0;
const float CloudShadowFadeStart = 20000.0;
const float CloudShadowFadeEnd = 40000.0;

// Centre of the cloud shadow map with u and v across the sunlight, snapped to whole texels so shadows hold still as the camera moves.
vec3 CloudShadowCenter(out vec3 u, out vec3 v) {

    vec3 sun = frame.sunDirection.xyz;
    vec3 side = abs(sun.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);

    u = normalize(cross(sun, side));
    v = cross(sun, u);

    // Counted from a point on the turning ground, not the planet's centre, so the grid neither slides under the clouds nor loses float precision.
    vec3 camera = frame.cameraPosition.xyz - frame.groundAnchor.xyz;
    float texel = CloudShadowExtent / float(textureSize(cloudShadowMap, 0).x);
    vec2 snapped = floor(vec2(dot(camera, u), dot(camera, v)) / texel) * texel;

    return frame.groundAnchor.xyz + u * snapped.x + v * snapped.y;

}

// Share of the cloud shadow map's warp that is linear; the rest is quadratic, so texels near the camera are this fraction of a uniform map's.
const float CloudShadowWarp = 0.1;

// Metres from the map's centre, as a fraction of its half-width, for a texture coordinate in [-1, 1]: fine texels under the camera, coarse ones far out.
vec2 CloudShadowUnwarp(vec2 s) {

    return s * (CloudShadowWarp + (1.0 - CloudShadowWarp) * abs(s));

}

vec2 CloudShadowUv(vec3 worldPosition) {

    vec3 u;
    vec3 v;
    vec3 offset = worldPosition - CloudShadowCenter(u, v);
    vec2 reach = vec2(dot(offset, u), dot(offset, v)) / (0.5 * CloudShadowExtent);

    // Inverse of CloudShadowUnwarp.
    vec2 s = (sqrt(CloudShadowWarp * CloudShadowWarp + 4.0 * (1.0 - CloudShadowWarp) * abs(reach)) - CloudShadowWarp) / (2.0 * (1.0 - CloudShadowWarp));

    return sign(reach) * s * 0.5 + 0.5;

}

// Sunlight left after crossing the cloud layer above a point: the shadow map near the camera, the weather map beyond it.
// Render pixels per volume march texel across.
float VolumeScale() {

    return max(frame.volumeBody.y, 1.0);

}

// A per-pixel offset in [0, 1): interleaved gradient noise shifted to a fresh random place each frame, since a shift that advances steadily can keep pace with clouds sliding across the screen and leave its diagonal grain standing on them.
float FrameDither(vec2 pixel) {

    uvec3 v = uvec3(uint(frame.outputSize.w), 977u, 131u) * 1664525u + 1013904223u;

    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;

    vec2 p = pixel + vec2(v.xy & 255u);

    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));

}

float CloudShadow(vec3 worldPosition) {

    return CloudShadow(worldPosition, 0.0);

}

// blur hands the map over to the smooth weather map, for samples spaced wider than the map's shadows, which would alias as the samples move.
// The shadow map through a cubic B-spline: cloud shadows are nearly black or white, and linear filtering would draw each texel's staircase.
vec4 CloudShadowTexels(vec2 uv) {

    vec2 size = vec2(textureSize(cloudShadowMap, 0));
    vec2 texel = uv * size - 0.5;
    vec2 f = fract(texel);
    vec2 base = floor(texel);
    vec2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0;
    vec2 w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0;
    vec2 w3 = f * f * f / 6.0;
    vec2 g0 = w0 + w1;
    vec2 g1 = 1.0 - g0;
    vec2 h0 = (base - 0.5 + w1 / g0) / size;
    vec2 h1 = (base + 1.5 + w3 / g1) / size;

    return g0.y * (g0.x * textureLod(cloudShadowMap, h0, 0.0) + g1.x * textureLod(cloudShadowMap, vec2(h1.x, h0.y), 0.0))
        + g1.y * (g0.x * textureLod(cloudShadowMap, vec2(h0.x, h1.y), 0.0) + g1.x * textureLod(cloudShadowMap, h1, 0.0));

}

float CloudShadow(vec3 worldPosition, float blur) {

    if (frame.cloudShell.w <= 0.0) {

        return 1.0;

    }

    vec3 relative = worldPosition - frame.cloudShell.xyz;
    float middle = (frame.cloudShell.w + frame.cloudWeather.x) * 0.5;

    float near;
    float far;

    if (dot(relative, relative) > middle * middle || !RaySphere(relative, frame.sunDirection.xyz, middle, near, far) || far <= 0.0) {

        return 1.0;

    }

    vec2 uv = CloudShadowUv(worldPosition);
    // Far away the map's texels alias against grazing surfaces such as glittering water, so the smooth weather map takes over.
    float distant = smoothstep(CloudShadowFadeStart, CloudShadowFadeEnd, length(worldPosition - frame.cameraPosition.xyz));
    float edge = max(max(abs(uv.x - 0.5), abs(uv.y - 0.5)) * 2.0, distant);
    float share = max(smoothstep(0.8, 1.0, edge), blur);
    float mapped = 1.0;

    if (edge < 1.0) {

        vec4 texels = CloudShadowTexels(uv);
        float opacity = 1.0 - texels.r;

        if (opacity > 1e-3) {

            // Only the cloud sunward of the point shades it, taken as thickening evenly from where the cloud begins to where the light runs out: air beside and above a cloud's top had drawn its shadow too, as beams rising out of the cloud.
            vec3 u;
            vec3 v;
            float along = dot(worldPosition - CloudShadowCenter(u, v), frame.sunDirection.xyz);
            float top = texels.g / opacity;
            float bottom = texels.b / opacity;
            float crossed = clamp((top - along) / max(top - bottom, 1.0), 0.0, 1.0);

            mapped = exp(log(max(texels.r, 1e-4)) * crossed);

        }

    }

    if (share <= 0.0) {

        return mapped;

    }

    vec3 body = QuaternionRotate(frame.cloudRotation, relative + frame.sunDirection.xyz * far);
    float cover = smoothstep(0.0, 0.5, CloudWeather(cloudNoise, body, frame.cloudWeather.z, frame.cloudWeather.w, frame.cloudWeather.y));
    // The weather map has no heights: fair-weather tops stand a tenth of the shell up, storm decks under half, and air above them stays lit.
    float tops = frame.cloudShell.w + (frame.cloudWeather.x - frame.cloudShell.w) * mix(0.1, 0.45, cover);
    float coarse = 1.0 - 0.85 * cover * (1.0 - smoothstep(tops - 0.3 * (tops - frame.cloudShell.w), tops, length(relative)));

    return mix(mapped, coarse, share);

}

// Share of the sky the cloud layer covers straight above a point, from the smooth weather map.
float CloudCoverAbove(vec3 worldPosition) {

    if (frame.cloudShell.w <= 0.0) {

        return 0.0;

    }

    vec3 relative = worldPosition - frame.cloudShell.xyz;
    float r = length(relative);
    float middle = (frame.cloudShell.w + frame.cloudWeather.x) * 0.5;

    if (r >= middle) {

        return 0.0;

    }

    vec3 body = QuaternionRotate(frame.cloudRotation, relative * (middle / max(r, 1.0)));

    return smoothstep(0.0, 0.5, CloudWeather(cloudNoise, body, frame.cloudWeather.z, frame.cloudWeather.w, frame.cloudWeather.y));

}

// Key light visibility at a surface in full: contact-hardened cascades, contact shadows below their resolution, and the clouds overhead while the sun is key.
float KeyLightShadow(vec3 worldPosition, vec3 normal) {

    float shadow = CascadeShadow(worldPosition, normal, true);

    if (shadow > 0.0) {

        shadow *= ContactShadow(worldPosition, normal);

    }

    return lighting.moonIlluminance.w > 0.5 ? shadow : shadow * CloudShadow(worldPosition);

}

// Key light visibility from the plain cascades and the clouds overhead while the sun is key.
float CascadeSunShadow(vec3 worldPosition, vec3 normal) {

    float shadow = CascadeShadow(worldPosition, normal, false);

    return lighting.moonIlluminance.w > 0.5 ? shadow : shadow * CloudShadow(worldPosition);

}

// Key light visibility for a surface the depth prepass drew: the screen-space shadow mask holds it in full, computed once per pixel; anything else takes the plain cascades.
float SunShadow(vec3 worldPosition, vec3 normal) {

    if (lighting.shadowMask.x > 0.5) {

        vec3 screen = ScreenPoint(worldPosition);
        ivec2 pixel = ivec2(screen.xy);

        if (all(greaterThanEqual(pixel, ivec2(0))) && all(lessThan(pixel, ivec2(frame.viewport.xy)))) {

            float surface = LinearDepth(texelFetch(hiZDepth, pixel, 0).r);

            if (abs(LinearDepth(screen.z) - surface) < surface * 0.01 + 0.05) {

                return texelFetch(ambientOcclusion, pixel, 0).g;

            }

        }

    }

    return CascadeSunShadow(worldPosition, normal);

}
