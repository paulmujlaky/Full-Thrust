#version 450

// Reflections read the scene's motion from the copy taken before this pass, which draws into the velocity image.
layout(set = 1, binding = 3) uniform sampler2D underlayVelocity;
#define REFLECTION_VELOCITY underlayVelocity

#include "common.glsl"
#include "ocean.glsl"
#include "ocean_surface.glsl"

layout(location = 0) in vec2 vUv;

layout(location = 0) out vec4 outColor;

// Least water the sea leaves undrawn over a floor marked for it, where a trough dips below a shallow bed or the grid ends short of the horizon: the film a wave's backwash leaves.
const float StrandedDepth = 0.03;

// Metres below the calm sea past which no trough over shoaling water reaches down to the floor.
const float CoveredDepth = 1.5;

// Lake surfaces the terrain marked, and any sea floor the sea itself missed, shaded as water over the bed; the terrain's own depth and motion stand.
void main() {

    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec4 under = texelFetch(underlayColor, pixel, 0);
    float sceneDepth = texelFetch(underlayDepth, pixel, 0).r;

    vec2 ndc = gl_FragCoord.xy * frame.viewport.zw * 2.0 - 1.0;
    vec3 ray = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 view = normalize(transpose(mat3(frame.view)) * ray);
    float range = sceneDepth > 0.0 ? frame.projection[3][2] / sceneDepth * length(ray) : 0.0;
    vec3 p = frame.cameraPosition.xyz + view * range;
    vec2 plane = WavePlane(p);

    // Taken before any pixel leaves, so the footprint is defined along the shore.
    vec2 dx = dFdx(plane);
    vec2 dy = dFdy(plane);

    // Sea floor the sea missed is the sea's own water and wears its colours.
    bool lake = LakeMarked(under.a);
    bool sea = abs(under.a - SeaFloorMark) < 0.05;

    float altitude = SeaAltitude(view * range);

    vec3 centre = frame.cameraPosition.xyz - frame.waves[7].xyz * (frame.waves[8].x + frame.waves[7].w);
    vec3 up = normalize(p - centre);

    // The sea's grid lays flat chords between its rows, which sag under the curved sea by a chord's length squared over 8R: kilometres long towards the horizon, where shallow floor shows through.
    float row = 2.0 * (1.0 + OceanGridMargin()) / max(ocean.grid.y - 1.0, 1.0) / abs(frame.projection[1][1]);
    float chord = range * row / max(-dot(view, up), 1e-3);
    float sag = chord * chord / (8.0 * frame.waves[8].x);

    // Floor lying well below the drawn surface is under the sea's own draw already; the depth test would turn it away only after the whole shading.
    if (!(lake || sea) || sceneDepth <= 0.0 || (sea && altitude < -CoveredDepth - sag)) {

        discard;

    }

    // Tested for equality, so only pixels where nothing in this pass has drawn over the terrain go on.
    gl_FragDepth = sceneDepth;

    vec3 v = -view;
    float shadow = SunShadow(p, up);
    vec4 bed = Bathymetry(plane);

    float fetch = sea ? 1.0 : LakeFetch;
    float wind = OceanWind(OceanBodyDirection(up)) * mix(0.6, 1.0, fetch);
    WaveLayout waves = LayWaves(plane, wind, fetch);

    // Swell kilometres long never rises on a lake.
    WaterSurface surface = SampleWaves(waves, plane, dx, dy, sea ? DepthGains(bed.x, bed.w) : vec4(0.0, 1.0, 1.0, 1.0), up, wind, fetch);

    // Floor the sea left undrawn stands proud of a trough near a shore, or lies under a gap in the grid out at sea: either way the calm sea's height over it is the water there.
    float depth = lake ? (under.a - LakeMark) / LakeMarkSpan * LakeMarkDepth : clamp(-altitude, StrandedDepth, 60.0);
    float path = depth / max(-dot(refract(view, up, 1.0 / WaterIor), up), 0.2);

    WaterVolume volume = WaterVolume(vec3(0.0), under.rgb, path, depth, 0.6, TanninStain, TanninDeep, TanninShallow);

    // Shaded as the sea's own pass shades its shallows, so the floor it missed never shows as a patch of other water.
    if (sea) {

        vec2 absolute = plane + vec2(frame.waves[0].w, frame.waves[1].w);
        float lagoon = BathymetryLagoon(bed);
        vec3 floorAlbedo = Seabed(mix(ocean.sand.rgb, Mud, lagoon), depth, absolute, dx, dy);
        vec3 shallows = SeaShallows(bed, plane, depth, frame.exposure.w, wind, sqrt(length(dx) * length(dy)));
        vec3 down = refract(-KeyLightDirection(), up, 1.0 / WaterIor);
        float slant = 1.0 / max(-dot(down, up), 0.2);
        float caustics = mix(1.0, Caustics(waves, plane - WavePlane(down) * depth * slant, DepthGains(bed.x, bed.w), depth, slant, length(abs(dx) + abs(dy))), exp(-depth / 15.0));

        surface.foam = max(surface.foam * smoothstep(1.0, 8.0, min(depth, bed.x)), shallows.x);
        volume = WaterVolume(BedLight(floorAlbedo, p, up, shadow * caustics, 1.0), vec3(0.0), path, depth, shallows.z, TanninStain * 0.5 * lagoon, mix(ocean.deepColor.rgb, TanninDeep, lagoon), mix(ocean.shallowColor.rgb, TanninShallow, lagoon));

    }

    vec3 radiance = ShadeWater(surface, volume, p, up, v, shadow);

    outColor = SceneOutput(radiance, p, gl_FragCoord.xy);

}
