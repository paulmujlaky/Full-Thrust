#version 450

#include "common.glsl"
#include "plume_common.glsl"
#include "ocean.glsl"

layout(set = 1, binding = 11) uniform sampler2D sceneDepth;

layout(location = 0) in vec3 vWorld;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec3 vWater;
layout(location = 3) in vec4 vFlight;
layout(location = 4) in vec3 vShade;
layout(location = 5) in vec3 vGlow;

layout(location = 0) out vec4 outColor;

// Pulled along by its own speed, water is drawn out into strands.
const vec3 Drawn = vec3(1.0, 0.42, 1.0);

void main() {

    vec3 broad = texture(cloudNoise, vWater * Drawn * 0.021).gba - 0.47;
    vec3 middle = texture(cloudNoise, vWater * Drawn * 0.058 + broad * 0.05).gba - 0.47;
    vec3 small = texture(cloudNoise, vWater * Drawn * 0.24 + middle * 0.05, -0.8).gba - 0.47;

    // Threads pulled out along its way, and the drops they end in.
    vec3 threads = texture(cloudNoise, vWater * vec3(0.85, 0.085, 0.85) + small * 0.03, -0.8).gba - 0.47;
    vec3 drops = texture(cloudNoise, vWater * vec3(0.95, 0.60, 0.95)).gba - 0.47;

    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float gap = depth > 0.0 ? frame.projection[3][2] / depth - 1.0 / gl_FragCoord.w : 1e6;

    if (gap <= 0.0) {

        discard;

    }

    vec3 toEye = frame.cameraPosition.xyz - vWorld;
    float range = length(toEye);
    vec3 v = toEye / range;

    // A sheet thins as it spreads. Holes open in it, what is left between them runs into strands, and those part into drops.
    float flown = vFlight.x;
    float relief = broad.x * 0.7 + middle.x * 0.7 + small.x * 0.75 + threads.x * mix(0.35, 0.85, flown) + drops.x * 0.35;
    float film = mix(0.62, -0.40, smoothstep(0.0, 1.0, flown)) + relief - 0.55 * smoothstep(0.6, 1.0, vFlight.y) * smoothstep(0.0, 0.25, flown);
    // The rim of a jet is spray rather than an outline.
    film -= vFlight.w * 0.9 * smoothstep(0.6, 0.05, abs(dot(normalize(vNormal), v)));

    // The first of the water and the last of it come as spray.
    film -= 0.9 * smoothstep(0.40, 0.05, vShade.z);

    float spray = 0.75 * smoothstep(0.0, 0.26, drops.x + 0.5 * threads.y) * smoothstep(-0.55, -0.05, film) * smoothstep(0.08, 0.35, flown);
    float cover = max(smoothstep(0.0, mix(0.16, 0.08, flown), film), spray) * smoothstep(1.0, 0.86, flown) * vFlight.z * clamp(gap / 1.2, 0.0, 1.0);

    if (cover < 0.004) {

        discard;

    }

    vec3 n = normalize(vNormal + middle * 0.8 + small * 1.1 + threads * vec3(0.9) + drops * 0.8);

    n = dot(n, v) < 0.0 ? -n : n;

    vec3 up = frame.ambientUp.xyz;
    vec3 l = KeyLightDirection();
    vec3 key = KeyIlluminanceAt(vWorld) * (CloudShadow(vWorld) * vShade.x * PlumeSunShadow(vWorld));
    vec3 sky = AmbientIrradiance(vWorld, n) * vShade.y;

    // Glassy as it leaves the nozzle, and white with air as soon as it is torn.
    float foam = clamp(mix(0.30, 0.92, smoothstep(0.0, 0.28, flown)) + small.y * 1.3 + broad.y * 0.8 - 0.25 * smoothstep(0.5, 1.1, film), 0.0, 1.0);

    // Light goes through foam both ways, so the side turned from the sun glows, and thick water shades itself.
    float facing = dot(n, l);
    float lit = 0.42 + 0.62 * max(facing, 0.0) + 0.42 * max(-facing, 0.0) + 1.6 * PlumePhaseHG(-dot(v, l), 0.65);
    vec3 white = vec3(0.90, 0.93, 0.95) / PI * (key * lit + sky + vGlow) * mix(0.74, 1.08, smoothstep(-0.25, 0.35, relief));

    float roughness = 0.24;
    vec3 r = reflect(-v, n);
    vec3 mirrored = EnvironmentRadiance(vWorld, r, roughness);
    vec4 drawnSky = DrawnSky(normalize(r + up * max(0.02 - dot(r, up), 0.0)), up, roughness);

    mirrored = mix(mirrored, drawnSky.rgb, drawnSky.a * smoothstep(-0.05, 0.1, dot(r, up))) * vShade.y;

    float fresnel = MeanFresnel(max(dot(n, v), 1e-3), roughness * roughness * 0.7071);
    vec3 glint = WaterGlint(n, v, l, roughness, vec3(WaterF0)) * key;

    // Clear water shows the scene behind it, a little green for the light it takes and sends back.
    vec3 body = vec3(0.30, 0.52, 0.52) / PI * (key * 0.45 + sky + vGlow);
    float veil = 0.34;
    float opacity = cover * mix(veil + (1.0 - veil) * fresnel, 0.95, foam);
    vec3 light = cover * (mix(body * veil * (1.0 - fresnel) + mirrored * fresnel, white * 0.95, foam) + glint * (1.0 - 0.7 * foam));

    vec3 clear = ApplyAerialPerspective(vec3(1.0), vWorld, gl_FragCoord.xy, 0.0);
    vec3 haze = ApplyAerialPerspective(vec3(0.0), vWorld, gl_FragCoord.xy, 1.0);
    float shows = CloudClear(gl_FragCoord.xy, range);

    outColor = vec4(Expose(light * clear + haze * opacity) * shows, 1.0 - opacity * shows);

}
