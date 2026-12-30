#version 450

#include "common.glsl"
#include "scatter_common.glsl"
#include "scatter_push.glsl"
#include "impostor_common.glsl"

// The shared quad: corners in xy over [-1, 1].
layout(location = 0) in vec3 inPosition;

layout(location = 0) out vec3 vWorldPosition;
layout(location = 1) out vec2 vFrameUv0;
layout(location = 2) out vec2 vFrameUv1;
layout(location = 3) out vec2 vFrameUv2;
layout(location = 4) flat out ivec4 vFrames;
layout(location = 5) flat out vec3 vWeights;
layout(location = 6) flat out vec4 vTint;
layout(location = 7) flat out vec4 vShading;
layout(location = 8) flat out vec2 vFade;
layout(location = 9) flat out vec3 vBasisX;
layout(location = 12) flat out vec3 vBasisY;
layout(location = 13) flat out vec3 vBasisZ;
layout(location = 14) flat out vec4 vSphere;
layout(location = 15) flat out vec3 vViewAxis;
layout(location = 10) out vec4 vClip;
layout(location = 11) out vec4 vPreviousClip;
layout(location = 16) flat out float vSnow;

invariant gl_Position;

vec2 FrameUv(vec3 q, vec2 frame) {

    vec3 right;
    vec3 up;

    FacingAxes(FrameDirection(frame), right, up);

    return vec2(dot(q, right), dot(q, up)) * 0.5 + 0.5;

}

void main() {

    uvec2 entry = visible[gl_InstanceIndex];
    ScatterInstance instance = instances[entry.x];
    vec3 camera = frame.cameraPosition.xyz;
    InstanceFrame place = PlaceInstance(instance, entry.y & 0xFFFFu, camera);
    ScatterPrototype p = prototypes[place.prototype];

    float distanceToCamera = distance(place.root, camera);
    ScatterLayer layer = layers[(entry.y >> 20u) & 0xFFFu];
    float range = layer.params.x;

    place.scale *= inversesqrt(DistanceThinning(uint(p.info.w) & 0xFFu, layer, distanceToCamera));

    float radius = p.bounds.w * place.scale;
    vec3 center = place.root + place.basis * (p.bounds.xyz * place.scale);

    // Shadow views look down the sunlight; the camera looks at the centre.
    vec3 toViewer = pc.view.y >= 0 ? frame.sunDirection.xyz : normalize(camera - center);
    vec3 local = transpose(place.basis) * toViewer;

    vec2 grid = HemiOctEncode(local) * (ImpostorGrid - 1.0);
    vec2 base = min(floor(grid), vec2(ImpostorGrid - 2.0));
    vec2 f = grid - base;

    ivec2 f0;
    ivec2 f1;
    ivec2 f2;

    if (f.x + f.y <= 1.0) {

        f0 = ivec2(base);
        f1 = ivec2(base) + ivec2(1, 0);
        f2 = ivec2(base) + ivec2(0, 1);
        vWeights = vec3(1.0 - f.x - f.y, f.x, f.y);

    } else {

        f0 = ivec2(base) + ivec2(1, 1);
        f1 = ivec2(base) + ivec2(0, 1);
        f2 = ivec2(base) + ivec2(1, 0);
        vWeights = vec3(f.x + f.y - 1.0, 1.0 - f.x, 1.0 - f.y);

    }

    vec3 right;
    vec3 up;

    FacingAxes(normalize(vec3(local.x, max(local.y, 0.0), local.z)), right, up);

    vec3 q = right * inPosition.x + up * inPosition.y;
    vec3 world = center + place.basis * q * radius;

    vFrameUv0 = FrameUv(q, vec2(f0));
    vFrameUv1 = FrameUv(q, vec2(f1));
    vFrameUv2 = FrameUv(q, vec2(f2));
    vFrames = ivec4(f0.x + f0.y * 8, f1.x + f1.y * 8, f2.x + f2.y * 8, sharpLayers[place.prototype] >= 0 ? sharpLayers[place.prototype] : -1 - p.info.y);

    vWorldPosition = world;
    vTint = unpackUnorm4x8(instance.tint);
    vTint.rgb *= vTint.rgb;
    vShading = vec4(p.shading.xyw, place.openSky);

    // Fades in over the mesh level's crossfade and out at the range's end.
    uint crossing = (entry.y >> 18u) & 3u;
    float rangeFade = (1.0 - smoothstep(0.88 * range, range, distanceToCamera)) * LayerFadeIn(layer, distanceToCamera);

    vFade = vec2(0.0, rangeFade);

    if (crossing == 2u) {

        float boundary = p.lods[uint(p.info.x) - 1u] * views.camera.w * LodReach(uint(p.info.w) & 0xFFu, place.scale);

        vFade.x = 1.0 - smoothstep(boundary - max(1.5, 0.1 * boundary), boundary, distanceToCamera);

    }

    vBasisX = place.basis[0];
    vBasisY = place.basis[1];
    vBasisZ = place.basis[2];
    vSphere = vec4(center, radius);
    vSnow = place.snow;
    vViewAxis = place.basis * normalize(vec3(local.x, max(local.y, 0.0), local.z));

    gl_Position = pc.view.y >= 0 ? frame.shadowViewProjection[pc.view.y] * vec4(world, 1.0) : frame.viewProjection * vec4(world, 1.0);

    vec3 before = PreviousTerrainPosition(int(chunks[place.chunk].morph.z), world);

    vClip = frame.unjitteredViewProjection * vec4(world, 1.0);
    vPreviousClip = frame.previousViewProjection * vec4(before, 1.0);

}
