#version 450

// Reflections read the scene's motion from the copy taken before this pass, which draws into the velocity image.
layout(set = 1, binding = 3) uniform sampler2D underlayVelocity;
#define REFLECTION_VELOCITY underlayVelocity

#include "common.glsl"
#include "ocean.glsl"
#include "ocean_surface.glsl"

layout(location = 0) in vec3 vWorld;
layout(location = 1) in vec2 vPlane;
layout(location = 2) in vec3 vUp;
layout(location = 4) in vec4 vClip;
layout(location = 5) in vec4 vPreviousClip;

layout(location = 0) out vec4 outColor;
layout(location = 1) out vec2 outVelocity;

// Refraction shifts the floor by at most this many metres of water, so deep water never reaches across the screen for it.
const float RefractionReach = 6.0;

void main() {

    vec3 up = normalize(vUp);
    vec3 toSurface = vWorld - frame.cameraPosition.xyz;
    float range = length(toSurface);
    vec3 view = toSurface / range;

    // The footprint is taken on the undisplaced sea along this pixel's own ray: the grid's plane coordinates bend at each triangle's edge, which would band the filtering.
    vec3 cameraUp = frame.waves[7].xyz;
    float height = max(frame.waves[7].w, 0.05);
    float reach = height * (2.0 * frame.waves[8].x + height);
    float b = (frame.waves[8].x + height) * dot(view, cameraUp);
    float root = b * b - reach;
    vec2 calm = root > 0.0 && b < 0.0 ? WavePlane(frame.cameraPosition.xyz + view * (reach / (-b + sqrt(root)))) : vPlane;
    vec2 dx = dFdx(calm);
    vec2 dy = dFdy(calm);

    vec3 v = -view;
    float time = frame.exposure.w;
    float footprint = sqrt(length(dx) * length(dy));

    // What the opaque scene put under this pixel, and the metres of water standing over it.
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec4 under = texelFetch(underlayColor, pixel, 0);
    float underDepth = texelFetch(underlayDepth, pixel, 0).r;
    vec3 forward = -vec3(frame.view[0][2], frame.view[1][2], frame.view[2][2]);
    float underRange = underDepth > 0.0 ? LinearDepth(underDepth) / max(dot(view, forward), 1e-3) : 1e7;
    float depth = max(underRange - range, 0.0) * max(-dot(view, up), 1e-3);

    // The floor under this pixel, in body-fixed metres along the sea for its caustics.
    vec3 bedPoint = frame.cameraPosition.xyz + view * min(underRange, range + 1000.0);
    vec2 bedPlane = WavePlane(bedPoint) + vec2(frame.waves[0].w, frame.waves[1].w);
    vec2 bedDx = dFdx(bedPlane);
    vec2 bedDy = dFdy(bedPlane);

    // The discard below costs the pass its early depth test, so land in front is turned away here before any shading. Floor standing proud of a trough is left to the lake pass.
    if (underDepth > gl_FragCoord.z) {

        discard;

    }

    // A lake is the lake pass's to shade: its mark holds the bed's albedo, not light, and a wave drawn over it showed black water along every coastal lagoon.
    if (LakeMarked(under.a) && underDepth > 0.0) {

        discard;

    }

    // Land lying below the sea's level, which the sea must not flood; a wave standing in front of a beach still hides it.
    if (under.a > SeaFloorMark + 0.125 && underDepth > 0.0) {

        if (SeaAltitude(view * underRange) < -0.3) {

            discard;

        }

    }

    vec3 bodyUp = OceanBodyDirection(up);
    float wind = OceanWind(bodyUp);
    WaveLayout waves = LayWaves(vPlane, wind, 1.0);

    // Where the floor under this pixel was drawn, its depth sets the waves and surf; the map only where it was not.
    bool measured = underDepth > 0.0;
    vec4 bed = measured ? MeasuredBed(vPlane, depth) : Bathymetry(vPlane);
    vec4 gains = DepthGains(bed.x, bed.w);
    WaterSurface surface = SampleWaves(waves, vPlane, dx, dy, gains, up, wind, 1.0);

    // Whitecaps need open water under them; on an open shore the surf breaks over the shallows instead.
    vec2 absolute = vPlane + vec2(frame.waves[0].w, frame.waves[1].w);
    vec3 shallows = SeaShallows(bed, vPlane, depth, time, wind, footprint);
    vec2 surf = shallows.xy;

    surface.foam = max(surface.foam * smoothstep(1.0, 8.0, min(depth, bed.x)), surf.x);

    // The breakers' faces and backs tilt the surface the vertices lifted, across a step no finer than the pixel.
    if (surf.y > 0.0) {

        float stride = max(footprint, 0.4);
        vec3 anchored = vec3(absolute.x, 0.0, absolute.y);
        vec4 bedEast = measured ? MeasuredBed(vPlane + vec2(stride, 0.0), depth) : Bathymetry(vPlane + vec2(stride, 0.0));
        vec4 bedNorth = measured ? MeasuredBed(vPlane + vec2(0.0, stride), depth) : Bathymetry(vPlane + vec2(0.0, stride));
        float here = SurfHeight(bed.z, bed.x, bed.w, anchored, time, wind);
        float east = SurfHeight(bedEast.z, bedEast.x, bedEast.w, anchored + vec3(stride, 0.0, 0.0), time, wind);
        float north = SurfHeight(bedNorth.z, bedNorth.x, bedNorth.w, anchored + vec3(0.0, 0.0, stride), time, wind);
        vec3 slope = (frame.waves[0].xyz * (east - here) + frame.waves[1].xyz * (north - here)) / stride;

        surface.normal = normalize(surface.normal - (slope - up * dot(slope, up)));

    }

    // The floor seen through the surface, bent by refraction where the floor there still lies under the water.
    vec3 refracted = refract(view, surface.normal, 1.0 / WaterIor);
    float path = depth / max(-dot(refracted, up), 0.05);
    vec2 seen = gl_FragCoord.xy;

    if (ocean.grid.w > 0.5 && underDepth > 0.0) {

        vec3 shifted = ScreenPoint(vWorld + refracted * min(path, RefractionReach));
        bool inside = all(greaterThanEqual(shifted.xy, vec2(0.5))) && all(lessThan(shifted.xy, frame.viewport.xy - 0.5));

        // Only floor behind the surface that holds light: sky has no floor and a lake's mark holds albedo, and either read as black water.
        float shiftedDepth = inside ? texelFetch(underlayDepth, ivec2(shifted.xy), 0).r : 0.0;
        vec4 shiftedFloor = inside ? texelFetch(underlayColor, ivec2(shifted.xy), 0) : vec4(0.0);

        // Floor too deep to light is left black, and a cliff beside the shallows put it behind them.
        bool unlit = shiftedFloor.a < SeaFloorMark + 0.125 && dot(shiftedFloor.rgb, vec3(1.0)) <= 0.0;

        if (inside && shiftedDepth > 0.0 && shiftedDepth < gl_FragCoord.z && !LakeMarked(shiftedFloor.a) && !unlit) {

            seen = shifted.xy;

        }

    }

    // What lies under the water, lit by the terrain: the sea floor as if dry, anything else as it stands.
    vec4 floorSeen = texelFetch(underlayColor, ivec2(seen), 0);

    // The screen's shadow mask holds the floor's, not this surface's: in the shallows it passed for the water's own and laid the floor's shadow texels along the shore.
    float shadow = CascadeSunShadow(vWorld, up);
    vec3 floorLight = floorSeen.rgb / frame.exposure.x;

    // Sea the swell never reaches is a brackish lagoon fed by swamps, half stained like a lake.
    float lagoon = BathymetryLagoon(bed);

    // The waves focus the sunlight reaching the floor, where the sun reaches it: those its ray crossed on the way down, their net softened by scattering with depth.
    if (floorSeen.a < SeaFloorMark + 0.125 && depth < SeaFloorSeen && shadow > 0.0) {

        vec3 down = refract(-KeyLightDirection(), up, 1.0 / WaterIor);
        float slant = 1.0 / max(-dot(down, up), 0.2);
        vec2 entry = WavePlane(bedPoint) - WavePlane(down) * depth * slant;
        float caustics = mix(1.0, Caustics(waves, entry, gains, depth, slant, length(abs(bedDx) + abs(bedDy))), exp(-depth / 15.0));

        floorLight *= mix(1.0, caustics, shadow);

    }

    float turbidity = shallows.z;
    vec3 deep = mix(ocean.deepColor.rgb, TanninDeep, lagoon);
    vec3 shallow = mix(ocean.shallowColor.rgb, TanninShallow, lagoon);
    WaterVolume volume = WaterVolume(floorLight, vec3(0.0), path, depth, turbidity, TanninStain * 0.5 * lagoon, deep, shallow);

    vec3 radiance = ShadeWater(surface, volume, vWorld, up, v, shadow);

    outColor = SceneOutput(radiance, vWorld, gl_FragCoord.xy);
    outVelocity = ScreenVelocity(vClip, vPreviousClip);

}
