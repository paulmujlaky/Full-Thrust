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

    // The sun's cascades, the planet-scale horizon map, six cube faces for each point light, then two views for each vessel in glowing air.
    mat4 shadowViewProjection[61];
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

    // The clouded body: xyz its centre, w the radius most clouds hang above; x the radius no cloud passes, z of sea level, w weather seconds since last frame; and the turn from render-local axes to the body.
    vec4 cloudShell;
    vec4 cloudWeather;
    vec4 cloudRotation;

    // The turn from render-local axes to the noise clouds are cut from, which drifts with the wind; metres each use of the noise has slid upward, so that clouds grow and die.
    vec4 cloudDomain;
    vec4 cloudDrift;

    // xyz the small turn that takes a cloud back to where the wind had it last frame, w how many metres higher the shapes in it stood then.
    vec4 cloudMotion;

    // Metres across the cloud shadow maps, from the finest to the widest, which grow as the eye climbs.
    vec4 cloudShadow;

    // xyz the point of the turning ground those maps are counted from.
    vec4 cloudAnchor;

    // Hurricanes, two vectors each: xyz unit centre on the body and w intensity; x eyewall radius, y seed, z radius, w turn of the bands.
    vec4 cyclones[12];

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

    // The nearest sea's wave frame: [0] east and [1] north in render-local axes, with w the floating origin's plane coordinates; [2] downwind cosine, sine, terrain slot, 1 when set; [3..6] the floating origin's place in each cascade's tile and in its lattice of patches; [7] the camera's vertical and its height above the sea; [8] sea level radius, the wind the spectrum holds, choppiness; [9] render-local to body-frame rotation; [10..11] where the maps of the sea's bed lie, near and far; [12..13] the ends of a trench dug below the sea, with w metres either side or 0 for none.
    vec4 waves[14];

    // x: the terrain slot of the body the clouds hang over, or -1; y: render pixels per texel of the resolved clouds across.
    vec4 volumeBody;

    // xy: the output's size, which temporal anti-aliasing resolves to; z: render pixels per output pixel, for detail that should fade with the pixels shown rather than those rendered; w: frames rendered, wrapped.
    vec4 outputSize;

    // x: 1 when clouds were drawn last frame, so pastCloudDistance holds what was seen; y: frames old it may be; z: time warp, simulated seconds per real second.
    vec4 cloudCover;

    // Cones of gas about the vessels, four vectors each: origin and radius, axis and length, last frame's origin and slope, last frame's axis; x of the count.
    vec4 plumes[32];
    vec4 plumeCount;

    // How the maps of ground_map.glsl lie round the eye: the point of the clouded body under it, w the metres over which their spacing holds; east there, w how many e-folds the sky cover map reaches; and north.
    vec4 groundMapUp;
    vec4 groundMapEast;
    vec4 groundMapNorth;

    // The face of a cube the maps of cloud_maps.glsl lie along, the one the eye is over in the noise clouds are cut from: its axes in render-local space, with the metres along the first two to the eye in w.
    vec4 cloudGridEast;
    vec4 cloudGridNorth;
    vec4 cloudGridUp;

    // The patterns of cloud_patterns.glsl: x share of the second of the two states they are kept in, yz how much of each of a pair shows, w the age of the first as a share of its life.
    vec4 cloudPatterns;

    // What explosions left: see scars.glsl. xyz two axes of the body they lie on, w of the first how many there are.
    vec4 scars[16];
    vec4 scarAxisX;
    vec4 scarAxisZ;

} frame;

layout(set = 0, binding = 1) uniform sampler2DArrayShadow shadowMap;
layout(set = 0, binding = 2) uniform sampler2D ambientOcclusion;
layout(set = 0, binding = 3) uniform sampler2D transmittanceLut;
layout(set = 0, binding = 4) uniform sampler2D multiScatterLut;
layout(set = 0, binding = 5) uniform sampler2D skyViewLut;
layout(set = 0, binding = 6) uniform sampler2D irradianceLut;
layout(set = 0, binding = 7) uniform sampler3D aerialPerspective;
layout(set = 0, binding = 8) uniform sampler3D cloudNoise;
// Smooth weather on the turning body: r share of sky under low cloud, g how cumuliform it is, and past 1 how far it has opened into rings, b share under layered deck, a cirrus.
layout(set = 0, binding = 11) uniform samplerCube weatherMap;
layout(set = 0, binding = 9) uniform sampler2D skyShafts;
layout(set = 0, binding = 10) uniform sampler2DArray cloudShadowMap;
layout(set = 0, binding = 12) uniform sampler3D aerialTransmittance;
layout(set = 0, binding = 13) uniform sampler2DShadow horizonShadowMap;
layout(set = 0, binding = 14) uniform sampler2DArrayShadow lightShadowMap;
layout(set = 0, binding = 15) uniform sampler2DArray oceanWaves;

// r height of the ground in metres, g land share, b mean temperature in Celsius, a moisture.
layout(set = 0, binding = 25) uniform samplerCube surfaceClimate;

layout(set = 0, binding = 26) uniform sampler3D surfaceSkyLut;

// r thunderstorms, g rain, b height of the cloud base above the sea and a depth of the low clouds, both in km.
layout(set = 0, binding = 27) uniform samplerCube stormMap;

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

// Where a point of the clouds was last frame: they turn with the ground and drift over it with the wind. Smoke and steam near the ground stay with the ground.
vec3 PreviousCloudPosition(int body, vec3 world) {

    if (frame.cloudShell.w > 0.0) {

        vec3 relative = world - frame.cloudShell.xyz;

        float radius = length(relative);

        world += (cross(frame.cloudMotion.xyz, relative) + relative * (frame.cloudMotion.w / radius)) * smoothstep(150.0, 600.0, radius - frame.cloudWeather.z);

    }

    return PreviousTerrainPosition(body, world);

}

float VolumeScale();
float CloudReach(float scene);

// What the clouds show at one of their texels: metres to the middle of what is seen, the light it lets through, and metres to its front. The image holds kilometres.
vec3 CloudSeen(ivec2 texel) {

    return texelFetch(cloudDistance, clamp(texel, ivec2(0), textureSize(cloudDistance, 0) - 1), 0).rgb * vec3(1000.0, 1.0, 1000.0);

}

// Share of what glows or hangs at a distance that shows past the clouds before it, for passes drawn over the composited clouds.
float CloudClear(vec2 pixel, float distance) {

    vec3 seen = CloudSeen(ivec2(pixel / VolumeScale()));

    // Along a cloud's ragged edge the front may be that of clear air, far beyond the middle.
    float front = min(seen.b, seen.r);

    return mix(1.0, seen.g, smoothstep(front - 200.0, mix(front, seen.r, 0.5) + 300.0, distance));

}

// Transmission through cloud below which what stands behind it no longer shows: the composite blots it out to this share, under the dither.
const float CloudHiddenTransmission = 0.015;

// Whether last frame's march found the cloud in front of this ground point all but opaque at every texel round where the point was then: a pass behind may skip its shading, which the composite would hide. Storm towers and decks seen from high up hid whole screens of sea and land that still paid full price. Not under time warp past a few times real speed, where the clouds move and change further between frames than the ring of texels covers: ground left blank behind a cloud's trailing edge showed as a dark smear.
bool CloudHidden(int body, vec3 world) {

    if (frame.cloudCover.x < 0.5 || body < 0 || frame.cloudCover.z > 3.0) {

        return false;

    }

    vec4 clip = frame.previousViewProjection * vec4(PreviousTerrainPosition(body, world), 1.0);

    if (clip.w <= 0.0) {

        return false;

    }

    vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
    ivec2 size = textureSize(pastCloudDistance, 0);
    ivec2 centre = ivec2(floor(uv * frame.viewport.xy / VolumeScale()));

    if (any(lessThan(centre, ivec2(2))) || any(greaterThanEqual(centre, size - 2))) {

        return false;

    }

    // The ring of texels covers how far cloud may slip against the ground in the frames since its texels were marched; a camera fast enough to slide the ground further than that keeps shading.
    vec4 now = frame.unjitteredViewProjection * vec4(world, 1.0);
    vec2 moved = (clip.xy / clip.w - now.xy / max(now.w, 1e-6)) * 0.5 * frame.viewport.xy / VolumeScale();

    if (now.w <= 0.0 || length(moved) * frame.cloudCover.y > 2.0) {

        return false;

    }

    float reach = CloudReach(length(world - frame.cameraPosition.xyz));

    for (int y = -1; y <= 1; y++) {

        for (int x = -1; x <= 1; x++) {

            vec3 seen = texelFetch(pastCloudDistance, centre + ivec2(x, y) * 2, 0).rgb * vec3(1000.0, 1.0, 1000.0);

            // Volumes riding a craft move with it, not the ground.
            if (seen.r <= 0.0 || seen.g > CloudHiddenTransmission) {

                return false;

            }

            // The composite lays only the cloud in front over the ground: a bank behind a hill hides none of it.
            if (reach < seen.b + max(2.0 * (seen.r - seen.b), 30.0)) {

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

// Normal maps keep x and y alone.
vec3 UnpackNormal(vec2 stored) {

    vec2 n = stored * 2.0 - 1.0;

    return vec3(n, sqrt(max(1.0 - dot(n, n), 0.0)));

}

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

            float cloud = CloudCoverAt(p + direction * far);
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

// Of the ground's albedo, for rocks on an airless body whose rough faces shade themselves.
const float AirlessRock = 0.7;

bool Airless() {

    return frame.occluderGlow[0].x <= 0.0;

}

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

// Under a tenth of the darkest step a display shows, on a white surface.
bool PointLightFaint(int index, float distanceSquared) {

    vec3 intensity = frame.lightIntensities[index].rgb;

    return max(intensity.r, max(intensity.g, intensity.b)) * frame.exposure.x < 1e-4 * distanceSquared;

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

        // The lunar-Lambert law (McEwen 1996): all Lommel-Seeliger at full phase, where the disc is flat to its limb, and more Lambert as the light swings round.
        float phase = degrees(acos(clamp(dot(l, v), -1.0, 1.0)));
        float share = clamp(1.0 + phase * (-0.019 + phase * (0.242e-3 - 1.46e-6 * phase)), 0.0, 1.0);
        float lunar = mix(nl, 2.0 * nl / max(nl + nv, 1e-4), share);

        // Dust sends light back the way it came, the more so looking straight down the light, where every grain hides its own shadow. One at thirty degrees, which albedo maps are made for.
        float back = exp(-0.0115 * (phase - 30.0)) * (1.0 + 0.4 * exp(-phase / 4.0));

        return s.albedo / PI * lunar * back;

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
    float cover = (alongSun < 1.0 ? CloudCoverAbove(p) * (1.0 - alongSun) : 0.0) + (alongSun > 0.0 ? clamp(1.0 - CloudShadow(p), 0.0, 1.0) * alongSun : 0.0);
    float skyView = 0.5 + 0.5 * dot(n, up);
    float daylight = max(dot(up, frame.sunDirection.xyz), 0.0);
    vec3 transmitted = sun * daylight * cover;

    // Cloud bases redistribute part of the intercepted sunlight across the sky hemisphere.
    vec3 luma = vec3(0.2126, 0.7152, 0.0722);
    float diffuseSky = dot(transmitted, luma) * mix(0.085, 0.38, skyView);

    irradiance = mix(irradiance, vec3(dot(irradiance, luma)), cover) + diffuseSky;
    sky = mix(sky, vec3(dot(sky, luma)) * 0.55 + irradiance * (0.45 / PI), cover);

}

// The planet's albedo has its clouds, snow and deserts in it: what lies round a structure sends up about half as much, until enough of the globe is seen from above.
float LandShare(vec3 p) {

    float height = AtmosphereEnabled() ? length(PlanetRelative(p)) - BottomRadius() : 1.0e9;

    return mix(0.45, 1.0, smoothstep(300.0, 4000.0, height));

}

// Light the scene's lamps and flames send off a surface towards v.
vec3 LampLight(Surface s, SurfaceLayers layers, vec3 p, vec3 n, vec3 v) {

    float roughness = clamp(s.roughness, 0.045, 1.0);
    vec3 f0 = mix(vec3(s.reflectance), s.albedo, s.metallic);
    vec3 light = vec3(0.0);

    for (int i = 0; i < int(frame.lightCount.x); i++) {

        vec3 toLight = frame.lightPositions[i].xyz - p;
        float distanceSquared = dot(toLight, toLight) + frame.lightPositions[i].w * frame.lightPositions[i].w;
        vec3 pl = toLight * inversesqrt(max(dot(toLight, toLight), 1e-6));

        // By day the floodlights round the pad add nothing past their own feet.
        if (PointLightFaint(i, distanceSquared)) {

            continue;

        }

        // Unshadowed lights still cannot reach below the surface they skim, nor past the relief of rough ground.
        float skim = dot(s.geometricNormal, pl);
        float exposed = s.relief > 0.0 ? smoothstep(0.0, s.relief, skim) : step(0.0, skim);
        float reach = exposed * BeamWeight(i, pl);

        if (reach <= 0.0 || dot(n, pl) <= 0.0) {

            continue;

        }

        reach *= LightShadow(i, p, s.geometricNormal);

        // A light the size of a plume blurs its highlight: widen roughness by its angular size (Karis 2013).
        float pointRoughness = sqrt(clamp(roughness * roughness + frame.lightPositions[i].w * inversesqrt(distanceSquared) * 0.5, 0.0, 1.0));

        light += SurfaceLight(s, layers, n, v, pl, pointRoughness, f0) * frame.lightIntensities[i].rgb / distanceSquared * reach;

    }

    return light;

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

    if (s.probe > 0.0 && AtmosphereEnabled()) {

        vec3 up = normalize(PlanetRelative(p));

        irradiance -= AmbientIrradiance(p, -up) * ((1.0 - LandShare(p)) * (0.5 - 0.5 * dot(n, up)));

    }

    // The sky model is unfiltered, so rough lobes lean on its irradiance; past a point nothing else is left of a dielectric's faint reflection, and the sky is not worth looking up.
    float mirrored = (1.0 - roughness) * (s.metallic > 0.0 ? 1.0 : 1.0 - smoothstep(0.7, 0.85, roughness));
    vec3 sky = mirrored > 0.0 ? EnvironmentRadiance(p, r, roughness) : vec3(0.0);

    CloudOvercast(p, n, key, irradiance, sky);

    vec3 eclipse = EclipseSkylight(p);

    irradiance *= eclipse;

    // The probe's mips are filtered already.
    sky = mix(irradiance / PI, sky, mirrored) * eclipse;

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

    return direct + LampLight(s, layers, p, n, v) + ambient + s.emissive;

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
    vec2 lean = vec2(0.0);

    // Without air to soften it, low sun on bare slopes shows the filter shading the ground with itself: each sample follows the ground's own plane instead.
    if (frame.occluderGlow[0].x <= 0.0) {

        mat3 light = transpose(mat3(frame.shadowViewProjection[4]));
        float facing = dot(normal, light[2]);
        float least = 0.04 * length(light[2]);

        lean = -2.0 * vec2(dot(normal, light[0]), dot(normal, light[1])) / (abs(facing) < least ? (facing < 0.0 ? -least : least) : facing) * dot(light[2], light[2]) / vec2(dot(light[0], light[0]), dot(light[1], light[1]));

    }

    for (int y = 0; y < 3; y++) {

        for (int x = 0; x < 3; x++) {

            vec2 aside = (vec2(x, y) - 1.0) * texel * 1.33;

            sum += texture(horizonShadowMap, vec3(uv + aside, clip.z + dot(aside, lean)));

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

vec4 SceneOutput(vec3 radiance, vec3 worldPosition, vec2 fragCoord) {

    return vec4(Expose(ApplyAerialPerspective(radiance, worldPosition, fragCoord)), 1.0);

}

// Metres of water past which the sea floor sends no light back up, and is left unlit.
const float SeaFloorSeen = 60.0;

vec3 QuaternionRotate(vec4 q, vec3 v) {

    vec3 t = 2.0 * cross(q.xyz, v);

    return v + q.w * t + cross(q.xyz, t);

}

// Cloud shadows come from three maps across the sunlight, from a fine one round the eye to a wide one for the land seen from high up; past them all, the sky cover map gives their mean. Each holds the share of the light clouds take and, times that, what CloudShadowFrom reads.
const int CloudShadowMaps = 3;

float CloudShadowExtent(int layer) {

    return frame.cloudShadow[layer];

}

// Metres from a point on towards the sun until the line leaves the lowest air, negative past that. Heights in the maps are counted from there, for half floats would not hold how far off it lies.
float CloudShadowFoot(vec3 relative) {

    float radius = frame.cloudWeather.z + 200.0;
    float r = length(relative);
    float b = dot(relative, frame.sunDirection.xyz);

    return sqrt(max(b * b - (r - radius) * (r + radius), 0.0)) - b;

}

// Axes of the plane across the sunlight that the maps lie in.
void CloudShadowAxes(out vec3 u, out vec3 v) {

    vec3 sun = frame.sunDirection.xyz;
    vec3 side = abs(sun.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);

    u = normalize(cross(sun, side));
    v = cross(sun, u);

}

// Where a point falls in that plane in metres, counted from a point on the turning ground. The maps repeat across it, so each texel stays on its own spot until the eye leaves it half a map behind.
vec2 CloudShadowPlane(vec3 worldPosition) {

    vec3 u;
    vec3 v;

    CloudShadowAxes(u, v);

    vec3 offset = worldPosition - frame.cloudAnchor.xyz;

    return vec2(dot(offset, u), dot(offset, v));

}

// Render pixels per texel of the resolved clouds across.
float VolumeScale() {

    return max(frame.volumeBody.y, 1.0);

}

// How far clouds may show along a ray that meets the scene at a distance. From afar the ground is drawn with facets kilometres off the true globe, which would cut into the clouds just above it.
float CloudReach(float scene) {

    return scene + max(scene - 60000.0, 0.0) * 0.04;

}

// A per-pixel offset in [0, 1): interleaved gradient noise shifted to a fresh random place each frame, since a shift that advances steadily can keep pace with clouds sliding across the screen and leave its diagonal grain standing on them.
float FrameDither(vec2 pixel, uint seed) {

    uvec3 v = uvec3(seed, 977u, 131u) * 1664525u + 1013904223u;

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

float FrameDither(vec2 pixel) {

    return FrameDither(pixel, uint(frame.outputSize.w));

}

float CloudShadow(vec3 worldPosition) {

    return CloudShadow(worldPosition, 0.0);

}

// A map through a cubic B-spline: cloud shadows are nearly black or white, and linear filtering would draw each texel's staircase.
vec4 CloudShadowTexels(vec2 uv, float layer) {

    vec2 size = vec2(textureSize(cloudShadowMap, 0).xy);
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

    return g0.y * (g0.x * textureLod(cloudShadowMap, vec3(h0, layer), 0.0) + g1.x * textureLod(cloudShadowMap, vec3(h1.x, h0.y, layer), 0.0))
        + g1.y * (g0.x * textureLod(cloudShadowMap, vec3(h0.x, h1.y, layer), 0.0) + g1.x * textureLod(cloudShadowMap, vec3(h1, layer), 0.0));

}

// Sunlight one map says is left at a point. Only the cloud sunward of the point shades it, taken as thickening evenly from where the cloud begins to where the light runs out.
float CloudShadowFrom(int layer, vec3 worldPosition, vec2 plane) {

    vec4 texels = CloudShadowTexels(plane / CloudShadowExtent(layer), float(layer));

    if (texels.r <= 1e-3) {

        return 1.0;

    }

    float along = -CloudShadowFoot(worldPosition - frame.cloudShell.xyz);
    float top = texels.g / texels.r * 1000.0;
    float bottom = texels.b / texels.r * 1000.0;

    return exp(log(max(1.0 - texels.r, 1e-4)) * clamp((top - along) / max(top - bottom, 1.0), 0.0, 1.0));

}

// Sunlight left after crossing the clouds above a point. blur hands over to the wider, smoother maps, for samples spaced too far apart to follow the fine one.
float CloudShadow(vec3 worldPosition, float blur) {

    if (frame.cloudShell.w <= 0.0) {

        return 1.0;

    }

    vec3 relative = worldPosition - frame.cloudShell.xyz;
    float r = length(relative);

    if (r > frame.cloudWeather.x || dot(relative, frame.sunDirection.xyz) < -0.2 * r) {

        return 1.0;

    }

    vec2 plane = CloudShadowPlane(worldPosition);
    vec2 outward = abs(plane - CloudShadowPlane(frame.cameraPosition.xyz)) * 2.0;
    float outside = max(outward.x, outward.y);

    float left = 1.0;
    float shade = 0.0;

    // Each map gives what share it can answer for, and the next one the rest.
    for (int layer = 0; layer < CloudShadowMaps; layer++) {

        float held = 1.0 - smoothstep(0.78, 0.95, outside / CloudShadowExtent(layer));

        held *= layer == 0 ? 1.0 - min(2.0 * blur, 1.0) : layer == 1 ? 1.0 - max(2.0 * blur - 1.0, 0.0) : 1.0;

        if (held > 0.0) {

            shade += left * held * CloudShadowFrom(layer, worldPosition, plane);
            left *= 1.0 - held;

        }

        if (left <= 0.0) {

            return shade;

        }

    }

    // The sky cover map knows no heights, so air above the common run of cloud tops is taken as lit.
    return shade + left * (1.0 - 0.8 * CloudCoverAt(worldPosition) * UnderClouds(r));

}

// Optical depth of the clouds between a point and the sun, past which the maps know nothing.
float CloudDepthTowardsSun(vec3 worldPosition) {

    vec2 plane = CloudShadowPlane(worldPosition);
    vec2 outward = abs(plane - CloudShadowPlane(frame.cameraPosition.xyz)) * 2.0;
    float outside = max(outward.x, outward.y);
    int layer = outside < 0.85 * CloudShadowExtent(0) ? 0 : outside < 0.85 * CloudShadowExtent(1) ? 1 : 2;

    if (outside > 0.9 * CloudShadowExtent(2)) {

        return 0.0;

    }

    vec4 texels = textureLod(cloudShadowMap, vec3(plane / CloudShadowExtent(layer), float(layer)), 0.0);
    if (texels.r <= 1e-3) {

        return 0.0;

    }

    float along = -1e-3 * CloudShadowFoot(worldPosition - frame.cloudShell.xyz);

    return texels.a / texels.r * clamp((texels.g / texels.r - along) / max((texels.g - texels.b) / texels.r, 1e-3), 0.0, 1.0);

}

// Share of the sky under cloud straight above a point.
float CloudCoverAbove(vec3 worldPosition) {

    if (frame.cloudShell.w <= 0.0) {

        return 0.0;

    }

    return CloudCoverAt(worldPosition) * UnderClouds(length(worldPosition - frame.cloudShell.xyz));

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
