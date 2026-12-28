// Light within the clouds, worked out ahead for a volume of air round the eye (cloud_light.comp) and read by all that shades cloud. Needs cloud_maps.glsl.
// Droplets absorb next to nothing and scatter mostly forward, so past a skin a few hundred metres deep light spreads through a cloud as heat does through a solid. A point is as bright as the light on the outside of the cloud all round it, each side counted by how readily light comes in that way: 1 / (0.5 + 0.75 (1 - g) tau), which for a level layer is Eddington's solution. What flows on through makes thin cloud dark on the side the light falls on and bright on the other.

// Mirrors Rendering/Clouds/CloudLight.cs: boxes of air round the eye, each three times as wide as the one before, stacked along the volume's depth, with the voxels across and up each.
const int LightBoxes = 2;
const float LightVoxels = 160.0;
const float LightSlices = 40.0;

// Metres between voxels of the finest box, and the height they reach.
const float LightSpacing = 250.0;
const float LightTop = 19000.0;

// Metres from the eye past which clouds are lit column by column: from there on voxels are far wider than what shows.
const float LightReach = 40000.0;

// 0.75 (1 - g) for the forward throw of cloud droplets, g = 0.85.
const float Diffusion = 0.1125;

// r extinction a straight ray meets in each voxel, g the share of it that cloud fills, some of which is soft cloud and some, in the wider boxes, clouds too small to be seen.
layout(set = 0, binding = 36) uniform sampler3D cloudExtinction;

// r light of the sun or moon at a point over what falls square on to a cloud, g light of the sky over the whole of what sky and ground send, b what of the light of the sky flows on down to the ground, a 1 / (1 + optical depth towards the sun), which blends between voxels as light does.
layout(set = 0, binding = 37) uniform sampler3D cloudLight;

// rgb which way the light of the sun or moon flows on through the cloud, in render-local axes, over how much there is, a Glow.side: PackFlow.
layout(set = 0, binding = 38) uniform sampler3D cloudFlow;

// The even depth of cloud that light would spread through as well as it does through real cloud this deep. No cloud is even: light finds its way through the thin parts, and the taller one grows the more dry air it has taken in and the larger its drops are, so great heaps let through far more than their depth would have it. Cahalan et al. (1994) found stratocumulus to act as if 0.7 times as deep; here thin cloud keeps nearly all of its depth, and that share is left at a depth of 85.
float SettledDepth(float depth) {

    return depth / (1.0 + depth / 200.0);

}

struct Glow {

    float sun;
    vec3 flow;

    float sky;
    float fall;

    // How far the light of the sky comes in from the side of the sun or moon rather than the other: the mean cosine to it.
    float side;

    // Optical depth towards the sun or moon.
    float depth;

    // Metres over which this has been averaged.
    float spacing;

};

// Eight bits hold none exactly.
vec4 PackFlow(vec4 flow) {

    return (flow * 127.0 + 128.0) / 255.0;

}

vec4 UnpackFlow(vec4 stored) {

    return (stored * 255.0 - 128.0) / 127.0;

}

// Slices are thin near the ground, where most cloud lies.
float SliceOf(float height) {

    return (sqrt(0.04 + 3.2 * clamp(height / LightTop, 0.0, 1.0)) - 0.2) / 1.6;

}

float SliceHeight(float slice) {

    return LightTop * slice * (0.2 + 0.8 * slice);

}

float LightWidth(int box) {

    return LightVoxels * LightSpacing * pow(3.0, float(box));

}

vec3 LightUvw(vec2 place, float height, int box) {

    return vec3(place / LightWidth(box), (float(box) * LightSlices + clamp(SliceOf(height) * LightSlices, 0.5, LightSlices - 0.5)) / (float(LightBoxes) * LightSlices));

}

// How a level cloud with no sides is lit: optical depths above and below a point, straight up, and the sine of the sun's height.
Glow LevelGlow(float above, float below, vec3 up, float sunUp) {

    float over = Diffusion * SettledDepth(above);
    float under = Diffusion * SettledDepth(below);
    float through = 1.0 / (1.0 + over + under);
    float sky = (0.5 + under) * through;

    return Glow(max(sunUp, 0.0) * sky, up * (-0.5 * through / sky), sky, 0.5 * through, 0.0, above / max(sunUp, 0.05), LightSpacing);

}

Glow MixGlow(Glow a, Glow b, float t) {

    return Glow(mix(a.sun, b.sun, t), mix(a.flow, b.flow, t), mix(a.sky, b.sky, t), mix(a.fall, b.fall, t), mix(a.side, b.side, t), mix(a.depth, b.depth, t), mix(a.spacing, b.spacing, t));

}

// Which box to read at a place, as SpotAt does for columns; the whole part is the box and the rest runs on towards the next.
float LightLevel(vec2 place, float footprint) {

    vec2 away = abs(place - GridEye());

    return log2(max(max(3.0 * max(away.x, away.y) / (MapReach * LightVoxels), 0.5 * footprint) / LightSpacing, 1.0)) / 1.5849625;

}

// Undoes what a texel of cloudLight holds it as.
float OpticalDepth(float stored) {

    return 1.0 / max(stored, 1e-3) - 1.0;

}

// Optical depth from a point in clear air on to the sun or moon, for what lies between; none past the volume.
float ShadeAt(vec3 p, int box) {

    vec3 uvw = LightUvw(GridPlace(GridAxes(p)), length(p) - frame.cloudWeather.z, box);

    return OpticalDepth(textureLod(cloudLight, uvw, 0.0).a);

}

// Extinction at a point and the share of the air that cloud fills, from the finest box no finer than asked for that reaches it.
vec2 CloudinessAt(vec3 p, int box) {

    vec2 place = GridPlace(GridAxes(p));
    vec2 away = abs(place - GridEye());
    float reach = max(away.x, away.y) / 0.46;

    while (box < LightBoxes && reach > LightWidth(box)) {

        box++;

    }

    float height = length(p) - frame.cloudWeather.z;

    return box < LightBoxes && height < LightTop ? textureLod(cloudExtinction, LightUvw(place, height, box), 0.0).rg : vec2(0.0);

}

// Light at a height over a spot.
Glow GlowAt(ColumnSpot spot, float height, float footprint) {

    float level = min(LightLevel(spot.place, footprint), float(LightBoxes) - 1.0);
    int box = int(level);
    float coarser = smoothstep(0.7, 1.0, level - float(box));
    vec3 uvw = LightUvw(spot.place, height, box);
    vec4 here = textureLod(cloudLight, uvw, 0.0);
    vec4 flow = UnpackFlow(textureLod(cloudFlow, uvw, 0.0));

    if (coarser > 0.0) {

        uvw = LightUvw(spot.place, height, box + 1);
        here = mix(here, textureLod(cloudLight, uvw, 0.0), coarser);
        flow = mix(flow, UnpackFlow(textureLod(cloudFlow, uvw, 0.0)), coarser);

    }

    return Glow(here.r, flow.xyz, here.g, here.b, flow.w, OpticalDepth(here.a), LightSpacing * pow(3.0, level));

}

// Share of what lies in a slice that is cloud, seen from within a cloud in another: where clouds are too small to be seen they stand above themselves, so what fills less of the air is taken to lie within what fills more.
float CloudAbove(float there, float here, float lost) {

    return min(there / mix(1.0, max(here, 0.25), smoothstep(0.0, 0.8, lost)), 1.0);

}

// The optical depth of even cloud that light would spread through as well as it does through clouds this deep that fill a share of the air.
float SpreadDepth(float filled, float depth) {

    return filled * depth / (1.0 + 2.0 * Diffusion * depth * (1.0 - filled));

}

// Whether the moon rather than the sun lights the clouds over a point: by when neither shines on them, it hands over unseen.
bool Moonlit(vec3 up) {

    return dot(up, frame.sunDirection.xyz) < -0.12 && dot(up, weather.moonDirection.xyz) > -0.05;

}
