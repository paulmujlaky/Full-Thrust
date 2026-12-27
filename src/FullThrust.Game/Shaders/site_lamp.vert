#version 450

#include "common.glsl"

layout(location = 0) in vec4 inPlace;
layout(location = 1) in vec4 inColor;
layout(location = 2) in vec4 inFacing;
layout(location = 3) in vec4 inShape;

layout(push_constant) uniform Push {

    vec4 turn;
    vec4 center;

} push;

layout(location = 0) out vec2 vCorner;
layout(location = 1) out flat vec3 vLight;

// How far the point's fading edge is drawn, in its own spreads, and the fewest pixels it spreads over: fewer, and it would flicker as it moves.
const float Reach = 3.0;
const float LeastPixels = 0.6;

// A far lamp is sharper to the eye than the pixels it is spread over, and would look too faint: from this many metres on it is drawn brighter, up to this many times.
const float FaintFrom = 2000.0;
const float FaintGain = 5.0;

// Degrees over which a slope lamp turns from red to white.
const float SlopeBlend = 0.05;

const vec3 SlopeRed = vec3(1.0, 0.05, 0.02);

const float GroundRadius = 6371010.0;

vec3 Turned(vec4 q, vec3 v) {

    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);

}

// What reaches the eye through air, fog and cloud: the haze before a lamp is already in the picture.
vec3 Reaching(vec3 light, vec3 p, float distance) {

    vec4 clip = frame.viewProjection * vec4(p, 1.0);
    vec2 pixel = (clip.xy / max(clip.w, 1e-3) * 0.5 + 0.5) * frame.viewport.xy;

    light *= CloudClear(clamp(pixel, vec2(0.0), frame.viewport.xy - 1.0), distance);

    if (AtmosphereEnabled() && frame.aerialPerspective.z >= 0.5) {

        light = ApplyWeatherFog(FroxelAerialPerspective(light, distance, pixel, 0.0), p, 0.0, vec3(0.0), vec3(0.0));

    }

    return Expose(light);

}

// Every lamp is an instance: a square of four corners that faces the eye.
void main() {

    vec2 corner = vec2(gl_VertexIndex & 1, gl_VertexIndex >> 1) * 2.0 - 1.0;
    vec3 p = push.center.xyz + Turned(push.turn, inPlace.xyz);
    vec3 toEye = frame.cameraPosition.xyz - p;
    float distance = max(length(toEye), 1e-2);

    toEye /= distance;

    vec3 color = inColor.rgb;

    if (inColor.w > 0.0) {

        vec3 up = Turned(push.turn, normalize(inPlace.xyz + vec3(0.0, GroundRadius, 0.0)));
        float angle = degrees(asin(clamp(dot(up, toEye), -1.0, 1.0)));

        color = mix(SlopeRed, color, smoothstep(inColor.w - SlopeBlend, inColor.w + SlopeBlend, angle));

    }

    float aligned = max(dot(Turned(push.turn, inFacing.xyz), toEye), 0.0);
    float beam = inFacing.w > 0.0 ? max(pow(aligned, inFacing.w), inShape.x) : 1.0;

    float pixel = distance * 2.0 * frame.viewport.w / abs(frame.projection[1][1]);
    float spread = max(0.35 * inShape.y, LeastPixels * pixel);

    float shown = beam * push.center.w;
    float nearer = min(inShape.y + 0.004 * distance, 0.5 * distance);

    // The same light however wide it is drawn: candela over the area of the bell it is spread by.
    vLight = shown > 1e-4 ? Reaching(color * (inPlace.w * shown * clamp(distance / FaintFrom, 1.0, FaintGain) / (2.0 * PI * spread * spread)), p, distance) : vec3(0.0);
    vCorner = corner * Reach;

    // Drawn a little nearer than it is, clear of its own housing and of far ground drawn coarser than it stands on.
    vec4 clip = frame.view * vec4(p + toEye * nearer, 1.0);

    clip.xy += corner * Reach * spread * (1.0 - nearer / distance);
    gl_Position = shown > 1e-4 ? frame.projection * clip : vec4(0.0, 0.0, -1.0, 1.0);

}
