#version 450

#include "common.glsl"
#include "scatter_common.glsl"
#include "scatter_push.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 1) in uint inNormal;
layout(location = 2) in uint inTangent;
layout(location = 3) in vec2 inUv;
layout(location = 4) in uint inMaterial;
layout(location = 5) in uint inWind;

layout(location = 0) out vec3 vWorldPosition;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec4 vTangent;
layout(location = 3) out vec2 vUv;
layout(location = 4) flat out uint vMaterial;
layout(location = 5) out float vOcclusion;
layout(location = 6) flat out vec4 vTint;
layout(location = 7) flat out vec4 vShading;
layout(location = 8) flat out vec2 vFade;
layout(location = 9) flat out vec3 vUp;
layout(location = 10) out vec4 vClip;
layout(location = 11) out vec4 vPreviousClip;

// In the instance's own frame, in metres, where nothing slides as the plant sways or the world is moved.
layout(location = 12) out vec3 vLocal;
layout(location = 13) out vec3 vLocalNormal;
layout(location = 14) flat out float vSnow;
layout(location = 15) flat out vec3 vAxisX;
layout(location = 16) flat out vec3 vAxisZ;

// The depth prepass runs this shader too, and the opaque pass must reproduce its depth exactly.
invariant gl_Position;

void main() {

    uvec2 entry = visible[gl_InstanceIndex];
    ScatterInstance instance = instances[entry.x];
    vec3 camera = frame.cameraPosition.xyz;
    InstanceFrame place = PlaceInstance(instance, entry.y & 0xFFFFu, camera);
    ScatterPrototype p = prototypes[place.prototype];
    ScatterMaterial material = materials[inMaterial & 0xFFFFu];

    uint kind = uint(p.info.w) & 0xFFu;
    float distanceToCamera = distance(place.root, camera);
    ScatterLayer layer = layers[(entry.y >> 20u) & 0xFFFu];
    float range = layer.params.x;
    float height = p.lods.w;
    float scale = place.scale * inversesqrt(DistanceThinning(kind, layer, distanceToCamera));

    // Grass sinks into the ground towards the end of its range instead of dithering out.
    vec2 fade = vec2(0.0, (1.0 - smoothstep(0.88 * range, range, distanceToCamera)) * LayerFadeIn(layer, distanceToCamera));

    if (kind == KindGrass) {

        // A far layer's tussocks rise out of the ground where the near blades among them begin to sink.
        scale *= mix(1.0, 0.15, smoothstep(0.6 * range, range, distanceToCamera)) * mix(0.15, 1.0, LayerFadeIn(layer, distanceToCamera));
        fade.y = 1.0;

    }

    uint lod = (entry.y >> 16u) & 3u;
    uint crossing = (entry.y >> 18u) & 3u;

    if (crossing != 0u) {

        uint level = crossing == 1u ? lod : lod - 1u;
        float boundary = p.lods[level] * views.camera.w * LodReach(kind, place.scale);
        float outgoing = 1.0 - smoothstep(boundary - max(1.5, 0.1 * boundary), boundary, distanceToCamera);

        fade = crossing == 1u ? vec2(0.0, min(outgoing, fade.y)) : vec2(outgoing, fade.y);

    }

    mat3 inward = transpose(place.basis);
    vec3 windLocal = inward * views.wind.xyz;
    float seed = float(instance.tint >> 24u) * (6.28318531 / 255.0);
    vec2 response = WindResponse(kind);
    float softness = p.shading.z * response.x;
    vec2 gust = unpackUnorm4x8(visibility[entry.x]).zw;
    vec2 lean = WindLean(views.time.zw, gust.x, softness);
    vec2 leanBefore = WindLean(vec2(views.gustX.w, views.gustZ.w), gust.y, softness);
    vec3 local = inPosition * scale;

    // Fire takes the leaves and leaves the trunk.
    if (place.burnt > 0.75 && kind != KindGrass && (material.textures.w & 2) != 0) {

        local = vec3(0.0);

    }

    vec3 bent = local + WindOffset(local, height * scale, inWind, lean, response.y, views.time.x, windLocal, seed);
    vec3 bentBefore = local + WindOffset(local, height * scale, inWind, leanBefore, response.y, views.time.y, inward * views.windBefore.xyz, seed);

    vec3 world = place.root + place.basis * bent;
    vec3 before = PreviousTerrainPosition(int(chunks[place.chunk].morph.z), place.root) + place.basis * bentBefore;

    vec3 normal = OctDecode(unpackSnorm2x16(inNormal));
    vec4 tangent = unpackSnorm4x8(inTangent);

    // Leaf cards borrow a rounded crown normal, so canopies shade as volumes rather than as flat cards.
    if ((material.textures.w & 2) != 0) {

        vec3 crown = inPosition - vec3(0.0, height * (kind == KindGrass ? -1.5 : CrownCentre(kind)), 0.0);

        normal = normalize(mix(normal, normalize(crown), kind == KindGrass ? 0.85 : 0.35));

    }

    // Normals turn with the bend, so a gust shows as a sheen that runs over the grass.
    float turn = 2.0 * lean.x * clamp(inPosition.y / height, 0.0, 1.0);

    normal += turn * (windLocal * normal.y - vec3(0.0, dot(normal, windLocal), 0.0));

    vLocal = inPosition * place.scale;
    vLocalNormal = normal;
    vSnow = place.snow;
    vAxisX = normalize(place.basis[0]);
    vAxisZ = normalize(place.basis[2]);
    vNormal = place.basis * normal;
    vTangent = vec4(place.basis * tangent.xyz, tangent.w);
    vWorldPosition = world;
    vUv = inUv;
    vMaterial = inMaterial & 0xFFFFu;
    vOcclusion = float((inMaterial >> 16u) & 0xFFu) / 255.0 * place.openSky;
    vTint = unpackUnorm4x8(instance.tint);
    vTint.rgb *= vTint.rgb;
    vShading = vec4(p.shading.xyw, float(kind));
    vFade = fade;
    vUp = normalize(place.basis[1]);

    gl_Position = pc.view.y >= 0 ? frame.shadowViewProjection[pc.view.y] * vec4(world, 1.0) : frame.viewProjection * vec4(world, 1.0);

    vClip = frame.unjitteredViewProjection * vec4(world, 1.0);
    vPreviousClip = frame.previousViewProjection * vec4(before, 1.0);

}
