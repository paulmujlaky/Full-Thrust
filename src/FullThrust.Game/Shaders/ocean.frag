#version 450
#extension GL_KHR_shader_subgroup_quad : require
#define CLOUD_HIDDEN_QUAD

// Reflections read the scene's motion from the copy taken before this pass, which draws into the velocity image.
layout(set = 1, binding = 3) uniform sampler2D underlayVelocity;
#define REFLECTION_VELOCITY underlayVelocity

#include "common.glsl"
#include "ocean.glsl"
#include "ocean_surface.glsl"
#define SHORE_SURFACE
#include "shore.glsl"
#include "scars.glsl"

layout(location = 0) in vec3 vWorld;
layout(location = 1) in vec2 vPlane;
layout(location = 2) in vec3 vUp;
layout(location = 3) in float vSag;
layout(location = 4) in vec4 vClip;
layout(location = 5) in vec4 vPreviousClip;

layout(location = 0) out vec4 outColor;
layout(location = 1) out vec2 outVelocity;

// Sea behind the ground is rejected before shading; a discard would hold the depth test back until after it.
layout(early_fragment_tests) in;

// Refraction shifts the floor by at most this many metres of water, so deep water never reaches across the screen for it.
const float RefractionReach = 6.0;

// Metres of water over which the surface fades in from the ground at the waterline, so the edge the depth test cuts is soft.
const float EdgeFilm = 0.02;

// Metres of curvature lift past which a fragment may stand over land, and ground height above the sea counted dry there.
const float DrySag = 0.1;
const float DryLand = 0.15;

// The sea over whatever the opaque pass drew behind it: the depth test alone decides where it stands, and the metres of water between it and the ground decide how it looks.
void main() {

    // Sea behind cloud the composite will all but blot out is finished as haze alone; the whole quad decides, so the derivatives below stay whole.
    if (frame.waves[2].w > 0.5 && CloudHiddenQuad(int(frame.waves[2].z), vWorld)) {

        outColor = vec4(SceneOutput(vec3(0.0), vWorld, gl_FragCoord.xy).rgb, 1.0);
        outVelocity = ScreenVelocity(vClip, vPreviousClip);

        return;

    }

    vec3 up = normalize(vUp);
    vec3 toSurface = vWorld - frame.cameraPosition.xyz;
    float range = length(toSurface);
    vec3 view = toSurface / range;
    vec3 v = -view;
    float time = frame.exposure.w;

    // The footprint is taken on the undisplaced sea along this pixel's own ray: the grid's plane coordinates bend at each triangle's edge, which would band the filtering.
    vec3 cameraUp = frame.waves[7].xyz;
    float height = max(frame.waves[7].w, 0.05);
    float reach = height * (2.0 * frame.waves[8].x + height);
    float b = (frame.waves[8].x + height) * dot(view, cameraUp);
    float root = b * b - reach;
    bool hitSphere = root > 0.0 && b < 0.0;
    float sphereRange = hitSphere ? reach / (-b + sqrt(root)) : range;
    vec3 sphereWorld = frame.cameraPosition.xyz + view * sphereRange;
    vec2 calm = hitSphere ? WavePlane(sphereWorld) : vPlane;
    vec2 dx = dFdx(calm) * frame.outputSize.z;
    vec2 dy = dFdy(calm) * frame.outputSize.z;
    float footprint = sqrt(length(dx) * length(dy));

    // From orbit, grid chord lift would oscillate per cell through the lower atmosphere, so shade on the smooth sphere.
    float smoothSphere = hitSphere ? smoothstep(0.5, 5.0, vSag) : 0.0;
    vec3 shadeWorld = mix(vWorld, sphereWorld, smoothSphere);
    vec3 shadeUp = normalize(mix(up, normalize(view * sphereRange + cameraUp * (frame.waves[8].x + height)), smoothSphere));

    // The ground behind this pixel and the metres of water standing over it; sky behind leaves the map's depth.
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec4 under = texelFetch(underlayColor, pixel, 0);
    float underDepth = texelFetch(underlayDepth, pixel, 0).r;
    bool grounded = underDepth > 0.0;
    vec3 forward = -vec3(frame.view[0][2], frame.view[1][2], frame.view[2][2]);
    float underRange = grounded ? LinearDepth(underDepth) / max(dot(view, forward), 1e-3) : 1e7;

    // Height of that ground above the sea sphere, in the form that keeps its precision from orbit.
    float rise = underRange * (underRange + 2.0 * b) + reach;
    float groundHeight = rise / (sqrt(frame.waves[8].x * frame.waves[8].x + rise) + frame.waves[8].x);

    // Rows lifted to meet the curved sea between them stand over low land beside it, which the sea never covers; their water is as deep as the ground lies under sea level, not under the lifted surface.
    float lifted = smoothstep(DrySag * 0.5, DrySag, vSag);
    bool terrainDry = grounded && under.a > 1.001;
    bool terrainWet = grounded && under.a < 0.0;
    bool dry = terrainDry || (grounded && lifted > 0.0 && groundHeight > DryLand);

    // Nor does it stand in a trench dug below it.
    vec4 pit = frame.waves[12];

    if (pit.w > 0.0) {

        vec3 behind = frame.cameraPosition.xyz + view * underRange - pit.xyz;
        vec3 line = frame.waves[13].xyz - pit.xyz;

        behind -= up * dot(behind, up);
        dry = dry || (grounded && length(behind - line * clamp(dot(behind, line) / dot(line, line), 0.0, 1.0)) < pit.w);

    }

    float measured = terrainWet ? -under.a : mix(max(underRange - range, 0.0) * max(-dot(view, shadeUp), 1e-3), max(-groundHeight, 0.0), lifted);
    float measuredStep = fwidth(measured);

    vec4 bed = Bathymetry(vPlane);
    float depth = grounded ? measured : max(bed.x, 0.0);

    // The floor's caustics are laid out in body-fixed metres where the view meets it.
    vec3 bedPoint = frame.cameraPosition.xyz + view * min(underRange, range + 1000.0);
    vec2 bedPlane = AnchoredPlane(WavePlane(bedPoint));
    vec2 bedDx = dFdx(bedPlane);
    vec2 bedDy = dFdy(bedPlane);

    float wind = OceanWind(OceanBodyDirection(shadeUp));
    WaveLayout waves = LayWaves(vPlane, wind, 1.0);
    vec4 gains = DepthGains(depth, bed.w);
    WaterSurface surface = SampleWaves(waves, vPlane, dx, dy, gains, shadeUp, wind, 1.0);

    // Open-sea whitecaps need deep water under them; along coastlines, refracted shoaling waves, breakers, foam lace, swash, and cliff surge take over.
    ShoreSurface shore = EvaluateShoreSurface(vPlane, AnchoredPlane(vPlane), bed, depth, measuredStep, wind, time, footprint);

    if (dot(shore.slope, shore.slope) > 1e-8) {

        vec3 shoreSlope3 = frame.waves[0].xyz * shore.slope.x + frame.waves[1].xyz * shore.slope.y;

        shoreSlope3 -= shadeUp * dot(shoreSlope3, shadeUp);
        surface.normal = normalize(surface.normal - shoreSlope3);

    }

    surface.roughness = clamp(surface.roughness + shore.roughnessBoost, 0.03, 1.0);
    surface.crest = clamp(max(surface.crest * smoothstep(0.6, 5.0, depth), shore.crest), 0.0, 1.0);
    surface.foam = clamp(max(surface.foam * smoothstep(1.2, 8.5, depth), shore.foam), 0.0, 1.0);
    surface.foamShade = mix(surface.foamShade, shore.foamShade, step(surface.foam * 0.5, shore.foam));

    if (ScarCount() > 0) {

        vec3 slope = ScarSwell(vWorld).yzw * smoothstep(0.5, 3.0, depth);
        vec2 churned = ScarFoam(vWorld);

        surface.normal = normalize(surface.normal - (slope - shadeUp * dot(slope, shadeUp)));
        surface.foamShade = mix(surface.foamShade, 0.85, step(surface.foam, churned.x));
        surface.foam = max(surface.foam, clamp(churned.x, 0.0, 0.95));
        surface.roughness = clamp(surface.roughness + 0.25 * churned.y, 0.03, 1.0);
        surface.foam = max(surface.foam, 0.35 * churned.y);

    }

    // The floor seen through the surface, bent by refraction where the floor there still lies behind it and holds light.
    vec3 refracted = refract(view, surface.normal, 1.0 / WaterIor);
    float path = depth / max(-dot(refracted, up), 0.05);
    vec2 seen = gl_FragCoord.xy;

    if (ocean.grid.w > 0.5 && grounded) {

        vec3 shifted = ScreenPoint(vWorld + refracted * min(path, RefractionReach));
        bool inside = all(greaterThanEqual(shifted.xy, vec2(0.5))) && all(lessThan(shifted.xy, frame.viewport.xy - 0.5));
        float shiftedDepth = inside ? texelFetch(underlayDepth, ivec2(shifted.xy), 0).r : 0.0;

        // Only floor that still lies behind the surface: sky has none, and nearer ground stands in front of the water.
        if (shiftedDepth > 0.0 && shiftedDepth < gl_FragCoord.z) {

            seen = shifted.xy;

        }

    }

    vec3 floorLight = vec3(0.0);

    // The ground behind was finished hazed for its own distance, and haze is affine in what it covers: taken back out, the water dims only the ground's own light and the haze is laid once over the whole.
    if (grounded && depth < SeaFloorSeen) {

        vec3 hazeLight = ApplyAerialPerspective(vec3(0.0), bedPoint, seen);
        vec3 hazeKept = ApplyAerialPerspective(vec3(1.0), bedPoint, seen) - hazeLight;
        vec3 hazed = texelFetch(underlayColor, ivec2(seen), 0).rgb / frame.exposure.x;

        floorLight = max(hazed - hazeLight, vec3(0.0)) / max(hazeKept, vec3(0.05));

    }

    // The screen's shadow mask holds the floor's, not this surface's, so the surface takes its own.
    float shadow = CascadeSunShadow(shadeWorld, shadeUp);

    // The waves focus the sunlight reaching the floor, where the sun reaches it: those its ray crossed on the way down, their net softened by scattering with depth.
    if (grounded && depth < SeaFloorSeen && shadow > 0.0) {

        vec3 down = refract(-KeyLightDirection(), shadeUp, 1.0 / WaterIor);
        float sunSlant = 1.0 / max(-dot(down, shadeUp), 0.2);
        vec2 entry = WavePlane(bedPoint) - WavePlane(down) * depth * sunSlant;
        float caustics = mix(1.0, Caustics(waves, entry, gains, depth, sunSlant, length(abs(bedDx) + abs(bedDy))), exp(-depth / 15.0));

        floorLight *= mix(1.0, caustics, shadow);

    }

    // Sea the swell never reaches is a brackish lagoon fed by swamps, half stained like a lake; breaking coastal surf stirs up pale green-tan sand silt.
    float lagoon = BathymetryLagoon(bed);
    float turbidity = clamp(0.35 * (1.0 - smoothstep(1.0, 12.0, depth)) * bed.w + 0.52 * shore.turbidity + 0.4 * lagoon, 0.0, 1.0);
    vec3 deep = mix(ocean.deepColor.rgb, TanninDeep, lagoon);
    float surf = clamp((1.0 - smoothstep(0.5, 4.5, depth)) * bed.w + shore.turbidity * 0.85, 0.0, 1.0) * (1.0 - lagoon);
    vec3 shallow = mix(mix(ocean.shallowColor.rgb, SurfSilt, 0.68 * surf), TanninShallow, lagoon);
    WaterVolume volume = WaterVolume(floorLight, vec3(0.0), path, depth, turbidity, TanninStain * 0.5 * lagoon, deep, shallow);

    vec4 water = SceneOutput(ShadeWater(surface, volume, shadeWorld, shadeUp, v, shadow), shadeWorld, gl_FragCoord.xy);

    // Foamy swash blends softly over the wet beach instead of cutting a hard line at the depth edge.
    float edgeBlend = smoothstep(0.0, mix(EdgeFilm, 0.08, shore.foam), measured);

    outColor = grounded ? mix(under, water, max(edgeBlend, shore.foam * smoothstep(0.0, 0.015, measured))) : water;
    outColor.a = 1.0;
    outVelocity = ScreenVelocity(vClip, vPreviousClip);

    // Dry ground keeps its own colour and motion; the depth written is the lifted sea's, within a pixel of the land at that range.
    if (dry) {

        outColor = vec4(under.rgb, 1.0);
        outVelocity = texelFetch(underlayVelocity, pixel, 0).rg;

    }

}
