// State and settings of the global weather simulation: two layers of air on a turning sphere that trade mass where rain warms them, after the moist shallow water models of Kurganov, Liu and Zeitlin. Mirrors Rendering/Weather/WeatherSimulation.cs.

#include "weather_sphere.glsl"

layout(local_size_x = 8, local_size_y = 8) in;

// r height of the ground in metres, g land share, b mean temperature in Celsius, a moisture.
layout(set = 0, binding = 0) uniform samplerCube surfaceClimate;

layout(set = 0, binding = 1) uniform samplerCube lowerWind;
layout(set = 0, binding = 2) uniform samplerCube upperWind;
layout(set = 0, binding = 3) uniform samplerCube layerMass;

// r vapour as a share of a saturated column at 28 C, g cloud, b ice aloft, a rain in shares of that column a day.
layout(set = 0, binding = 4) uniform samplerCube moisture;

layout(set = 0, binding = 5) uniform samplerCube lowerGuess;
layout(set = 0, binding = 6) uniform samplerCube upperGuess;
layout(set = 0, binding = 7) uniform samplerCube massGuess;
layout(set = 0, binding = 8) uniform samplerCube moistureGuess;

layout(set = 0, binding = 9, rgba32f) uniform image2DArray lowerTarget;
layout(set = 0, binding = 10, rgba32f) uniform image2DArray upperTarget;
layout(set = 0, binding = 11, rg32f) uniform image2DArray massTarget;
layout(set = 0, binding = 12, rgba16f) uniform image2DArray moistureTarget;

layout(std430, set = 0, binding = 13) buffer Storms {

    TropicalStorm storms[];

};

layout(push_constant) uniform Push {

    // x radius in metres, y radians a second, z seconds of this step, w seconds of one gravity wave step.
    vec4 planet;

    // xyz direction of the sun on the turning body, w sine of its declination.
    vec4 sun;

    // x days since the simulation's epoch, y seed, z steps taken.
    vec4 clock;

} pc;

const float Day = 86400.0;

// Depth the upper layer settles to with the sun over a latitude: warm tropics and cold poles, parted by a steep slope where the jet runs.
float RadiativeDepth(vec3 up) {

    // The seas hold the warm belt back, so it follows the sun only part of the way north and south.
    float latitude = asin(clamp(up.y, -1.0, 1.0)) - 0.35 * asin(pc.sun.w);

    return LayerDepth * (1.0 - 0.68 * tanh((abs(latitude) - 0.72) / 0.18));

}

// Depth of both layers together at which the ground would feel only the belts of high and low the planet's great cells keep: subtropical highs, a trough at the equator and lows by the poles.
float RestingDepth(vec3 up, float upper) {

    float latitude = abs(asin(clamp(up.y, -1.0, 1.0)) - 0.35 * asin(pc.sun.w));
    float high = exp(-pow((latitude - 0.56) / 0.25, 2.0));
    float low = exp(-pow((latitude - 1.08) / 0.2, 2.0));

    return LayerDepth * (1.0 + LayerDensity + 0.07 * high - 0.06 * low) + (1.0 - LayerDensity) * upper;

}

// Where air arriving at a point set off a step ago.
vec3 Departure(samplerCube wind, vec3 up, vec3 v, float seconds) {

    float turn = seconds / pc.planet.x;
    vec3 middle = textureLod(wind, normalize(up - v * (0.5 * turn)), 0.0).xyz;

    return normalize(up - Transport(middle, normalize(up - v * (0.5 * turn)), up) * turn);

}

// Swirling wind of a tropical storm the grid can hold: xyz m/s in the lower layer, w how firmly the air there follows it.
vec4 StormWind(TropicalStorm storm, vec3 up) {

    vec3 offset = up - storm.centre.xyz;
    float distance = length(offset) * pc.planet.x;
    float reach = storm.shape.z;

    if (storm.centre.w <= 0.0 || distance > 2.5 * reach) {

        return vec4(0.0);

    }

    vec3 outward = normalize(offset - up * dot(offset, up) + 1e-7);
    vec3 round = cross(up, outward) * (storm.centre.y >= 0.0 ? 1.0 : -1.0);

    float r = distance / (0.45 * reach);
    float speed = 34.0 * storm.centre.w * r * exp(1.0 - r);

    return vec4((round * 0.96 - outward * 0.28) * speed + storm.motion.xyz, exp(-pow(distance / (1.2 * reach), 2.0)) * min(storm.centre.w * 3.0, 1.0));

}
