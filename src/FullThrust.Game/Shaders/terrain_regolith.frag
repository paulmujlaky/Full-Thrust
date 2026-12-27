#version 450
#extension GL_KHR_shader_subgroup_quad : require
#extension GL_EXT_demote_to_helper_invocation : require
#define CLOUD_HIDDEN_QUAD
#define TERRAIN_DEFERRED

#include "common.glsl"
#include "terrain_push.glsl"
#include "terrain_surface.glsl"
#include "terrain_materials.glsl"
#include "regolith.glsl"

layout(location = 0) out vec4 outColor;

const int RegolithChannel = 2;

// Share of the sunlight on open ground that the ground round about throws back into its shadows.
const float GroundGlow = 0.02;

// Sunlight thrown back by the nearest body with a sea, in lux: a sphere that scatters evenly, lit as far round as p sees it.
vec3 Earthshine(vec3 p, out vec3 direction) {

    direction = vec3(0.0, 1.0, 0.0);

    for (int i = 0; i < 4; i++) {

        if (terrain.bodies[i].deepWater.w < 0.5) {

            continue;

        }

        vec3 offset = frame.terrainCenter[i].xyz - p;
        float distance2 = dot(offset, offset);
        float radius = terrain.bodies[i].shallowWater.w;

        direction = offset * inversesqrt(distance2);

        float phase = acos(clamp(-dot(direction, frame.sunDirection.xyz), -1.0, 1.0));
        float lit = (sin(phase) + (PI - phase) * cos(phase)) / PI;

        return SunIlluminanceAt(p) * vec3(0.17, 0.2, 0.26) * (lit * radius * radius / distance2);

    }

    return vec3(0.0);

}

void main() {

    if (!FetchTerrain() || TerrainSlot() != int(ground.body.x)) {

        discard;

    }

    if (CloudHiddenQuad(TerrainSlot(), vWorldPosition)) {

        outColor = SceneOutput(vec3(0.0), vWorldPosition, shadedAt);

        return;

    }

    TerrainBody body = terrain.bodies[TerrainSlot()];
    mat3 turned = mat3(pc.model);
    float radius = body.shallowWater.w;
    float spacing = pc.morph.w * (1.0 + vMorph);

    // Seen at a slant a pixel is long and thin; its narrow side decides what can still be told apart.
    vec2 spans = vec2(dot(surfaceDx, surfaceDx), dot(surfaceDy, surfaceDy));
    float metresPerPixel = frame.outputSize.z * sqrt(sqrt(max(min(spans.x, spans.y), 0.02 * max(spans.x, spans.y)) * max(spans.x, spans.y)));

    // Placed from the chunk's centre, whose own height is known exactly: a float cannot hold a millimetre at the body's radius.
    vec3 local = vNear - pc.detail.xyz;
    float centre = length(pc.center.xyz);
    float beyond = 2.0 * centre * dot(pc.center.xyz / centre, local) + dot(local, local);
    vec3 up = normalize(pc.center.xyz + local);
    float altitude = intBitsToFloat(pc.body.w) + beyond / (length(pc.center.xyz + local) + centre);
    vec3 near = vNear - up * altitude;
    ivec3 page = ivec3(round((pc.center.xyz - pc.detail.xyz) / NearDetailPeriod));

    vec3 sun = transpose(turned) * frame.sunDirection.xyz;
    float sunHeight = dot(sun, up);
    vec3 sunAcross = sun - up * sunHeight;
    float sunLevel = max(length(sunAcross), 1e-4);

    vec3 meshNormal = normalize(vBodyNormal);
    vec3 slope = up - meshNormal / max(dot(meshNormal, up), 0.1);

    // The mesh carries the measured heights only where it is as fine as they are.
    float far = smoothstep(0.35, 0.9, spacing / ground.heights.y);

    if (far > 0.0) {

        slope = mix(slope, MeasuredSlope(up, metresPerPixel), far);

    }

    float mare = vWeights1.z / max(vWeights1.z + vWeights0.z, 1e-3);
    float held[2] = float[](0.0, 0.0);

    for (int i = 0; i < int(ground.body.y); i++) {

        GroundPatch area = ground.patches[i];
        vec2 place = vec2(dot(up, area.east.xyz), dot(up, area.north.xyz)) * radius;
        vec2 inside = area.reach.xy - 2.0 * area.east.w - abs(place);
        float weight = dot(up, area.up.xyz) > 0.0 ? smoothstep(0.0, area.up.w, min(inside.x, inside.y)) : 0.0;

        held[i] = weight;

        // Fine enough, the mesh has the patch's heights too; short of that, only what it leaves out is added.
        float finer = smoothstep(0.35, 0.9, spacing / area.east.w);

        if (weight <= 0.0 || finer <= 0.0) {

            continue;

        }

        vec3 whole = PatchSlope(i, place, metresPerPixel);
        vec3 carried = far < 1.0 ? PatchSlope(i, place, max(spacing, metresPerPixel)) : vec3(0.0);

        slope += weight * finer * mix(whole - carried, whole - slope, far);

    }

    Regolith relief = Regolith(vec3(0.0), 1.0, 0.0, 0.0);

    for (int octave = 0; octave < RegolithOctaves; octave++) {

        float size = RegolithLargest * exp2(-float(octave));
        float seen = smoothstep(1.2, 5.0, size / metresPerPixel);

        // Octaves only get finer, so once one is below a pixel the rest are too.
        if (seen <= 0.0) {

            break;

        }

        float strength = octave < RegolithMeshed ? 1.0 - smoothstep(1.5, 4.0, size / spacing) * (1.0 - far) : 1.0;

        for (int i = 0; i < int(ground.body.y); i++) {

            strength *= size > ground.patches[i].north.w ? 1.0 - held[i] : 1.0;

        }

        if (strength > 0.004) {

            RegolithOctave(octave, near, page, up, radius, mare, strength * seen, sunAcross / sunLevel, sunHeight / sunLevel, relief);

        }

    }

    slope += relief.slope;

    // Soil: its colour about its mean, and the grain of its surface.
    CubeFace face = FaceOf(up);
    vec2 uv = atan(vec2(dot(up, face.across), dot(up, face.along)) / dot(up, face.normal)) * (4.0 / PI);
    vec3 texel = FacePoint(face, uv);
    float lod = log2(max(metresPerPixel / (ground.heights.y * 0.5), 1e-3));
    float shade = textureLod(groundShade, texel, lod).r;

    // The map is stretched to fill its range, in brightness and colour: this brings highland back to 0.15, mare to 0.05 and both to a warm grey.
    vec3 albedo = 0.36 * pow(shade, 1.6) * mix(vec3(1.05, 1.0, 0.93), 2.0 * textureLod(groundTint, texel, 0.0).rgb, 0.45);

    albedo *= exp2(0.32 * relief.tone) * (1.0 + 0.55 * max(relief.ejecta, vWeights1.w) + 0.35 * smoothstep(0.18, 0.55, length(slope)));

    vec3 grain = vec3(0.0);
    float occlusion = 1.0;
    float fade;

    if (MaterialReach(body, RegolithChannel, metresPerPixel) > 0.0) {

        DetailSample soil = SampleMaterial(body, RegolithChannel, vNear, surfaceDx, surfaceDy, meshNormal, metresPerPixel, 1.0, fade);

        grain = soil.normal * (0.45 * fade);
        occlusion = mix(1.0, soil.occlusion, fade);
        albedo *= mix(vec3(1.0), soil.albedo, fade);

    }

    vec3 bodyNormal = normalize(up - slope + grain);
    vec3 n = normalize(turned * bodyNormal);
    vec3 v = normalize(frame.cameraPosition.xyz - vWorldPosition);

    Surface s;

    s.albedo = albedo;
    s.metallic = 0.0;
    s.roughness = 1.0;
    s.occlusion = occlusion * ScreenOcclusion(shadedAt, albedo);
    s.emissive = vec3(0.0);
    s.reflectance = 0.0;
    s.geometricNormal = normalize(vNormal);
    s.relief = 0.18;
    s.regolith = 1.0;
    s.probe = 0.0;

    if (pc.detail.w > 0.0) {

        s.albedo = 0.5 + 0.5 * cos(6.2831 * ((pc.detail.w - 1.0) / 7.0 + vec3(0.0, 0.33, 0.67)));

    }

    // Past the terminator only peaks still catch the sun.
    float day = smoothstep(-0.07, -0.01, sunHeight);
    vec3 sunlight = SunIlluminanceAt(vWorldPosition);

    // At night on the Earth the shadow maps follow the moonlight instead.
    float shadow = lighting.moonIlluminance.w > 0.5 ? 1.0 : SunShadow(vWorldPosition, s.geometricNormal);

    SurfaceLayers layers = NoLayers();
    vec3 radiance = SurfaceLight(s, layers, n, v, frame.sunDirection.xyz, 1.0, vec3(0.0)) * sunlight * (day * shadow * relief.light);

    vec3 earth;
    vec3 earthlight = Earthshine(vWorldPosition, earth);

    radiance += SurfaceLight(s, layers, n, v, earth, 1.0, vec3(0.0)) * earthlight;
    radiance += s.albedo / PI * s.occlusion * (sunlight * (GroundGlow * max(sunHeight, 0.0)) + lighting.nightSkyDown.rgb);
    radiance += LampLight(s, layers, vWorldPosition, n, v);

    radiance *= CascadeTint(vWorldPosition);
    outColor = SceneOutput(radiance, vWorldPosition, shadedAt);

}
