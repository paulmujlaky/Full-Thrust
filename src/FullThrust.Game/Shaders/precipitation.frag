#version 450

#include "common.glsl"

layout(location = 0) in vec2 vUv;

layout(set = 1, binding = 0) uniform sampler2D sceneDepth;

layout(location = 0) out vec4 outColor;

// Mirrors PrecipitationPush in Rendering/Weather/PrecipitationPass.cs: x seconds, wrapped; y rain rate 0 to 1; z angle of one pixel.
layout(push_constant) uniform Push {

    vec4 params;

} pc;

const int Layers = 4;

// Terminal velocity of a typical 2 mm drop.
const float FallSpeed = 6.5;

// Exposure of a typical video frame: a drop smears into a streak this long in time.
const float Shutter = 1.0 / 25.0;

vec3 Hash32(vec2 p, float salt) {

    vec3 q = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973) + salt * 0.137);

    q += dot(q, q.yxz + 33.33);

    return fract((q.xxy + q.yxx) * q.zyx);

}

// Falling rain close to the camera: drops on nested shells of growing radius, each a streak smeared along its fall by the shutter.
void main() {

    float rate = pc.params.y;
    vec2 ndc = vUv * 2.0 - 1.0;
    vec3 view = vec3((ndc.x - frame.jitter.x) / frame.projection[0][0], (ndc.y - frame.jitter.y) / frame.projection[1][1], -1.0);
    vec3 direction = normalize(transpose(mat3(frame.view)) * view);
    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float sceneDistance = depth > 0.0 ? frame.projection[3][2] / depth * length(view) : 1e30;

    vec3 camera = frame.cameraPosition.xyz;
    vec3 up = normalize(PlanetRelative(camera));
    vec3 velocity = WeatherWind() * 0.9 - up * FallSpeed;
    float speed = length(velocity);
    vec3 fall = velocity / speed;
    vec3 across = normalize(cross(fall, abs(fall.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
    vec3 beside = cross(fall, across);

    // Drops refract the whole sky into the eye, so a streak is about as bright as the diffuse sky; sunlit ones glint.
    vec3 sky = AtmosphereIrradiance(camera, up) / PI;
    vec3 sun = SunIlluminanceAt(camera) * CloudShadow(camera) * 0.02;
    vec3 tint = sky * 0.7 + sun;

    vec3 light = vec3(0.0);
    float cover = 0.0;
    float streak = speed * Shutter;

    for (int layer = 0; layer < Layers; layer++) {

        float radius = 1.1 * pow(2.1, float(layer));

        if (radius > sceneDistance) {

            break;

        }

        vec3 p = camera + direction * radius;
        float along = dot(p, fall) - speed * pc.params.x;
        vec2 side = vec2(dot(p, across), dot(p, beside));

        // Further shells have coarser cells, so the screen density of streaks stays about even.
        float cell = 0.09 * pow(radius, 0.75);
        vec2 index = floor(side / cell);
        vec3 random = Hash32(index, float(layer));

        if (random.z > rate * 0.75 + 0.05) {

            continue;

        }

        vec2 centre = (index + 0.2 + 0.6 * random.xy) * cell;
        float distance = length(side - centre);

        // A streak a millimetre or two wide is far below a pixel; widening it to a pixel keeps its light and loses its sharpness.
        float footprint = radius * pc.params.z;
        float width = max(0.0015, footprint * 0.7);
        float energy = 0.0015 / width;
        float period = 1.6 + 1.4 * random.y;
        float phase = fract(along / period + random.x) * period;
        float body = smoothstep(0.0, streak * 0.2, phase) * (1.0 - smoothstep(streak * 0.6, streak, phase));
        float alpha = energy * (1.0 - smoothstep(width * 0.5, width, distance)) * body * smoothstep(0.4, 1.2, radius);

        light += (1.0 - cover) * tint * alpha;
        cover += (1.0 - cover) * alpha * 0.3;

    }

    outColor = vec4(min(light * frame.exposure.x, vec3(64000.0)), 1.0 - cover);

}
