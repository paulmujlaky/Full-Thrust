#version 450

// Reflections read the scene's motion from the copy taken before this pass, which draws into the velocity image.
layout(set = 1, binding = 3) uniform sampler2D underlayVelocity;
#define REFLECTION_VELOCITY underlayVelocity

#include "common.glsl"
#include "ocean.glsl"
#include "ocean_surface.glsl"

layout(location = 0) in vec2 vUv;

layout(location = 0) out vec4 outColor;

// Lake surfaces the terrain marked, shaded as calm water over the bed albedo it left; the terrain's own depth and motion stand.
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

    if (abs(under.a - (LakeMark + 0.5 * LakeMarkSpan)) > 0.5 * LakeMarkSpan + 0.01 || sceneDepth <= 0.0) {

        discard;

    }

    float depth = (under.a - LakeMark) / LakeMarkSpan * LakeMarkDepth;
    vec3 centre = frame.cameraPosition.xyz - frame.waves[7].xyz * (frame.waves[8].x + frame.waves[7].w);
    vec3 up = normalize(p - centre);
    vec3 v = -view;

    float wind = OceanWind(OceanBodyDirection(up)) * mix(0.6, 1.0, LakeFetch);
    WaveLayout waves = LayWaves(plane, wind, LakeFetch);

    // Swell kilometres long never rises on a lake.
    WaterSurface surface = SampleWaves(waves, plane, dx, dy, vec4(0.0, 1.0, 1.0, 1.0), up, wind, LakeFetch);

    float down = max(-dot(refract(view, up, 1.0 / WaterIor), up), 0.2);
    WaterVolume volume = WaterVolume(vec3(0.0), under.rgb, depth / down, depth, 0.6, ocean.deepColor.rgb, ocean.shallowColor.rgb);
    vec3 radiance = ShadeWater(surface, volume, p, up, v, SunShadow(p, up));

    outColor = SceneOutput(radiance, p, gl_FragCoord.xy);

}
