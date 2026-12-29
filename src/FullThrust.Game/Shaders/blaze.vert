#version 450

#include "common.glsl"
#include "blaze_common.glsl"

layout(location = 0) flat out int vBlaze;
layout(location = 1) flat out vec4 vBound;
layout(location = 2) flat out vec3 vSun;
layout(location = 3) flat out vec3 vSky;
layout(location = 4) flat out vec3 vClear;
layout(location = 5) flat out vec3 vHaze;

void main() {

    Blaze blaze = blazes.items[gl_InstanceIndex];
    bool ball = blaze.more.x == Ball;
    vec3 center = ball ? blaze.place.xyz : blaze.place.xyz + blaze.axis.xyz * blaze.axis.w * 0.5;
    float radius = ball ? blaze.place.w * 1.05 : 0.5 * blaze.axis.w + blaze.place.w * Spread;

    vec3 toEye = frame.cameraPosition.xyz - center;
    float range = max(length(toEye), 0.01);
    vec3 forward = toEye / range;
    vec3 side = normalize(cross(abs(forward.y) < 0.95 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0), forward));
    vec3 rise = cross(forward, side);
    vec2 corner = vec2((gl_VertexIndex & 1) * 2 - 1, (gl_VertexIndex & 2) - 1);

    // From within it covers the whole view.
    if (range < radius * 1.05) {

        gl_Position = vec4(corner, 0.5, 1.0);

    } else {

        float drawn = radius / sqrt(1.0 - radius * radius / (range * range));

        gl_Position = frame.viewProjection * vec4(center + (side * corner.x + rise * corner.y) * drawn, 1.0);

    }

    vec4 clip = frame.viewProjection * vec4(center, 1.0);
    vec2 seenAt = clamp(clip.xy / max(clip.w, 1e-3) * 0.5 + 0.5, 0.0, 1.0) * frame.viewport.xy;

    vBlaze = gl_InstanceIndex;
    vBound = vec4(center, radius);
    vSun = KeyIlluminanceAt(center) * CloudShadow(center);
    vSky = 0.5 * (AmbientIrradiance(center, frame.ambientUp.xyz) + AmbientIrradiance(center, -frame.ambientUp.xyz));
    vClear = ApplyAerialPerspective(vec3(1.0), center, seenAt, 0.0) * CloudClear(seenAt, range);
    vHaze = ApplyAerialPerspective(vec3(0.0), center, seenAt, 1.0) * CloudClear(seenAt, range);

}
