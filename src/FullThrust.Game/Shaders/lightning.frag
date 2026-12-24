#version 450

#include "common.glsl"

layout(location = 0) in float vAcross;
layout(location = 1) in float vLight;
layout(location = 2) in float vCore;
layout(location = 3) in vec3 vPosition;

layout(location = 0) out vec4 outColor;

// Luminance of the channel at the peak of a stroke: air at 30 000 K, held to what the display's bloom can bear.
const float ChannelLuminance = 6.0e6;

// Adds the bare channel where it runs through clear air; inside cloud only the glow the clouds carry shows.
void main() {

    float distance = length(vPosition - frame.cameraPosition.xyz);
    vec4 seen = texelFetch(cloudDistance, min(ivec2(gl_FragCoord.xy / VolumeScale()), textureSize(cloudDistance, 0) - 1), 0);
    float clouded = mix(1.0, seen.g, smoothstep(seen.b - 200.0, mix(seen.b, seen.r, 0.5) + 300.0, distance));

    float height = length(PlanetRelative(vPosition)) - BottomRadius();
    float below = 1.0 - smoothstep(weather.overhead.z - 150.0, weather.overhead.z + 500.0, height);
    float air = exp(-distance * weather.fog.x * exp(-max(height, 0.0) / max(2.0 * weather.fog.y, 1.0)));

    float x = abs(vAcross);
    float line = exp(-x * x * 1.4) + 0.02 * vCore * exp(-0.45 * x) * smoothstep(14.0, 8.0, x);
    vec3 tint = mix(vec3(0.62, 0.7, 1.0), vec3(0.95, 0.97, 1.0), exp(-x * x));

    outColor = vec4(min(Expose(tint * (line * vLight * ChannelLuminance * clouded * below * air)), vec3(64000.0)), 1.0);

}
