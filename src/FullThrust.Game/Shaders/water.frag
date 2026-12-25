#version 450

#include "common.glsl"
#include "plume_common.glsl"
#include "water_common.glsl"

layout(location = 0) in vec3 vWorld;
layout(location = 1) in vec4 vAt;
layout(location = 2) in vec3 vCover;
layout(location = 3) in vec3 vSun;
layout(location = 4) in vec3 vAround;
layout(location = 5) flat in float vKind;

layout(location = 0) out vec4 outColor;

void main() {

    vec3 toEye = frame.cameraPosition.xyz - vWorld;
    float range = length(toEye);
    vec3 view = toEye / max(range, 1e-3);
    float depth = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float behind = depth > 0.0 ? frame.projection[3][2] / depth + (frame.view * vec4(vWorld, 1.0)).z : 1e6;
    float cover = vCover.x * smoothstep(0.0, vKind == KindSplash ? 1.0 : 0.25, behind);

    if (cover < 0.004) {

        discard;

    }

    vec3 toLight = KeyLightDirection();
    float white;
    float lift = 1.0;
    vec3 gleam = vec3(0.0);

    if (vKind == KindSheet) {

        float age = vAt.z;

        // Its grain left the nozzle with it, so it falls as the water does: strands drawn out along the way it goes.
        vec3 at = vec3(vAt.x * 0.17, vAt.y * 0.55, vAt.w * 3.1);
        vec4 broad = texture(cloudNoise, at);
        vec4 strands = texture(cloudNoise, vec3(vAt.x * 0.62, vAt.y * 0.85, vAt.w * 5.3) + (broad.gba - 0.47) * 0.16);
        float torn = broad.g * 0.45 + strands.g * 0.55;

        // One smooth sheet as it leaves, then holes, then strands.
        float worn = mix(0.05, 0.50, smoothstep(0.05, 1.5, age)) + 0.12 * vCover.z;
        float whole = smoothstep(worn, worn + mix(0.12, 0.20, smoothstep(0.0, 1.0, age)), torn);

        cover *= whole * mix(0.62, 0.50, smoothstep(0.0, 2.6, age));
        white = mix(0.35, 1.0, smoothstep(0.0, 0.45, age)) * mix(0.75, 1.0, strands.b);
        lift = mix(0.72, 1.14, smoothstep(0.38, 0.62, torn));

        // Facets of the bed's coarse mesh would show in its gleam.
        vec3 normal = vCover.y > 0.5 ? frame.ambientUp.xyz : normalize(cross(dFdx(vWorld), dFdy(vWorld)) + vec3(1e-6));

        normal = normalize(normal * sign(dot(normal, view)) + (strands.gba - 0.47) * 1.6);

        float shine = pow(max(dot(normal, normalize(view + toLight)), 0.0), 60.0);

        gleam = vSun * (shine * 0.22 * (1.0 - 0.6 * white)) + vAround / PI * (0.25 * pow(1.0 - max(dot(normal, view), 0.0), 3.0));

    } else if (vKind == KindDrop) {

        float squared = vAt.x * vAt.x + vAt.y * vAt.y;

        cover *= smoothstep(1.0, 0.2, squared);
        white = 1.0;

    } else {

        // A clot of spray, ragged along its fall.
        bool splash = vKind == KindSplash;
        vec4 lumps = texture(cloudNoise, vec3(vAt.xy * vec2(0.17, 0.17 * vCover.y), vAt.z));
        vec4 grain = texture(cloudNoise, vec3(vAt.xy * vec2(0.52, 0.40 * vCover.y), vAt.z * 1.7) + (lumps.gba - 0.47) * 0.2);
        float squared = dot(vAt.xy, vAt.xy);
        float torn = lumps.g * 0.5 + grain.g * 0.5;
        float worn = 0.28 + 0.34 * squared;

        cover *= smoothstep(1.0, 0.3, squared) * smoothstep(worn, worn + (splash ? 0.5 : 0.22), torn);
        white = 1.0;
        lift = mix(0.78, 1.12, smoothstep(0.35, 0.62, torn));

    }

    cover *= CloudClear(gl_FragCoord.xy, range);

    if (cover < 0.004) {

        discard;

    }

    // White water scatters what falls on it whichever way it came; clear water lets it through.
    vec3 light = (vSun * 0.62 + vAround) * (0.86 * lift / PI);
    vec3 radiance = light * white + gleam;

    radiance = ApplyAerialPerspective(radiance, vWorld, gl_FragCoord.xy, 1.0);
    outColor = vec4(Expose(radiance) * cover, 1.0 - cover * mix(0.6, 1.0, white));

}
