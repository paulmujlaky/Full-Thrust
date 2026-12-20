#version 450

layout(location = 0) in vec2 vUv;

layout(set = 0, binding = 0) uniform sampler2D hdr;
layout(set = 0, binding = 1) uniform sampler2D bloom;
layout(set = 0, binding = 2) uniform sampler2D glare;
layout(set = 0, binding = 3) uniform sampler3D toneGrid;

layout(push_constant) uniform Push {

    float bloomIntensity;

    // Lens: share of bright light thrown into ghosts, colour fringing at the corners in pixels, and how far the corners darken.
    float flare;
    float fringe;
    float vignette;

    // Daylight white balance gains.
    float whiteRed;
    float whiteGreen;
    float whiteBlue;

    // Exposure the scene was rendered with, to recover luminance in cd/m2, and 1 for night vision.
    float exposure;
    float scotopic;

    // Contrast-adaptive sharpening, 0 for none; 1 runs the edge filter for images no temporal resolve anti-aliased.
    float sharpness;
    float edgeFilter;

    // Local tone mapping: the exposed log2 level regions are pulled towards, the share of their distance from it kept below and above it, the most they move in stops, and the grid's bins and scale.
    float key;
    float shadowContrast;
    float highlightContrast;
    float maximumLift;
    float maximumCut;
    float lowestLevel;
    float levelSpan;
    float gridScaleX;
    float gridScaleY;

} pc;

layout(location = 0) out vec4 outColor;

// Narkowicz's fit of the ACES RRT and sRGB ODT.
vec3 Aces(vec3 x) {

    return clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0);

}

// Per channel, a bright orange glow saturates every channel and turns white; past white this leans towards scaling by the brightest channel, which keeps the hue.
vec3 HueKeepingAces(vec3 color) {

    float peak = max(color.r, max(color.g, color.b));
    vec3 channels = Aces(color);

    if (peak <= 1.0) {

        return channels;

    }

    float white = Aces(vec3(peak)).r;
    vec3 hue = color * (white / peak);

    // Far past white, film bleaches towards white; holding the full hue turned bright limb clouds pink.
    hue = mix(hue, vec3(white), 0.6 * smoothstep(1.0, 8.0, peak));

    return mix(channels, hue, 0.5 * smoothstep(1.0, 4.0, peak));

}

// Interleaved gradient noise breaks up banding in dark gradients before 8-bit quantisation.
float Dither(vec2 pixel) {

    return fract(52.9829189 * fract(dot(pixel, vec2(0.06711056, 0.00583715)))) - 0.5;

}

float EdgeLuma(vec3 color) {

    float y = dot(color, vec3(0.2126, 0.7152, 0.0722));

    return sqrt(y / (1.0 + y));

}

vec3 ResolveEdges(vec2 uv) {

    vec2 pixel = 1.0 / vec2(textureSize(hdr, 0));
    vec3 center = texture(hdr, uv).rgb;
    float nw = EdgeLuma(textureOffset(hdr, uv, ivec2(-1, -1)).rgb);
    float ne = EdgeLuma(textureOffset(hdr, uv, ivec2(1, -1)).rgb);
    float sw = EdgeLuma(textureOffset(hdr, uv, ivec2(-1, 1)).rgb);
    float se = EdgeLuma(textureOffset(hdr, uv, ivec2(1, 1)).rgb);
    float mid = EdgeLuma(center);
    float low = min(mid, min(min(nw, ne), min(sw, se)));
    float high = max(mid, max(max(nw, ne), max(sw, se)));

    if (high - low < max(0.035, high * 0.13)) {

        return center;

    }

    vec2 tangent = vec2(sw + se - nw - ne, nw + sw - ne - se);
    float reduction = max((nw + ne + sw + se) * 0.03125, 0.008);
    vec2 span = clamp(tangent / (min(abs(tangent.x), abs(tangent.y)) + reduction), -6.0, 6.0) * pixel;
    vec3 inner = 0.5 * (texture(hdr, uv - span / 6.0).rgb + texture(hdr, uv + span / 6.0).rgb);
    vec3 outer = inner * 0.5 + 0.25 * (texture(hdr, uv - span * 0.5).rgb + texture(hdr, uv + span * 0.5).rgb);
    float filtered = EdgeLuma(outer);

    return filtered < low || filtered > high ? inner : outer;

}

vec3 Compress(vec3 c) {

    return c / (1.0 + c);

}

vec3 Expand(vec3 c) {

    return c / max(1.0 - c, vec3(1e-4));

}

// Contrast-adaptive sharpening (after AMD's CAS) in a compressed range, so bright edges do not ring: flat and soft areas take the most, edges that already have contrast the least.
vec3 Sharpen(vec2 uv) {

    vec3 center = Compress(texture(hdr, uv).rgb);
    vec3 north = Compress(textureOffset(hdr, uv, ivec2(0, -1)).rgb);
    vec3 south = Compress(textureOffset(hdr, uv, ivec2(0, 1)).rgb);
    vec3 west = Compress(textureOffset(hdr, uv, ivec2(-1, 0)).rgb);
    vec3 east = Compress(textureOffset(hdr, uv, ivec2(1, 0)).rgb);

    vec3 low = min(center, min(min(north, south), min(west, east)));
    vec3 high = max(center, max(max(north, south), max(west, east)));
    vec3 amplitude = sqrt(clamp(min(low, 1.0 - high) / max(high, vec3(1e-5)), 0.0, 1.0));
    vec3 lobe = -amplitude / mix(8.0, 5.0, pc.sharpness);
    vec3 result = (center + (north + south + west + east) * lobe) / (1.0 + 4.0 * lobe);

    return Expand(clamp(result, 0.0, 0.999));

}

// Bilateral-grid local tone mapping (after Durand and Dorsey): the mean level of the pixel's region, read at its own luminance so it never averages across an edge, is pulled towards the key, and the pixel's detail against it is kept.
float LocalGain(vec2 uv, vec3 scene) {

    float level = clamp(log2(max(dot(scene, vec3(0.2126, 0.7152, 0.0722)), 1e-8)), pc.lowestLevel, pc.lowestLevel + pc.levelSpan);
    vec3 coord = vec3(uv * vec2(pc.gridScaleX, pc.gridScaleY), (level - pc.lowestLevel) / pc.levelSpan);
    vec2 cell = texture(toneGrid, coord).xy;
    float base = cell.y > 1e-5 ? cell.x / cell.y : level;
    float offset = base - pc.key;
    float target = offset * (offset < 0.0 ? pc.shadowContrast : pc.highlightContrast);

    return exp2(clamp(target - offset, -pc.maximumCut, pc.maximumLift));

}

// Only light far past white is bright enough for its reflections inside the lens to show; the frame edge fades them, as the lens barrel vignettes them.
vec3 Glare(vec2 uv) {

    vec2 inside = smoothstep(vec2(0.0), vec2(0.1), uv) * smoothstep(vec2(0.0), vec2(0.1), 1.0 - uv);

    return min(max(texture(glare, uv).rgb - 8.0, vec3(0.0)), vec3(60.0)) * inside.x * inside.y;

}

// Reflections between lens elements: out-of-focus ghosts strung through the image centre opposite each bright source.
vec3 LensFlare(vec2 uv) {

    vec2 across = vec2(0.5) - uv;
    vec3 flare = vec3(0.0);

    const float scales[4] = float[](0.6, 1.1, 1.7, 2.4);
    const vec3 tints[4] = vec3[](vec3(1.0, 0.7, 0.5), vec3(0.6, 0.8, 1.0), vec3(0.8, 1.0, 0.7), vec3(0.7, 0.6, 1.0));

    for (int i = 0; i < 4; i++) {

        vec2 ghost = vec2(0.5) + across * scales[i];
        float fade = 1.0 - smoothstep(0.2, 0.7, length(ghost - 0.5));

        flare += Glare(ghost) * tints[i] * fade * (0.5 / float(i + 1));

    }

    return flare;

}

// Purkinje shift: as light fails the rods take over from the cones, from about 3 cd/m2 down to 0.003; reds sink, colour drains and what remains reads cool.
vec3 NightVision(vec3 color) {

    float luminance = dot(color, vec3(0.2126, 0.7152, 0.0722)) / max(pc.exposure, 1e-12);
    // A trace of colour stays even in moonlight: fully grey reads as a filter rather than as night.
    float cones = mix(0.15, 1.0, smoothstep(0.0, 1.0, (log2(max(luminance, 1e-9)) - log2(0.003)) / log2(1000.0)));
    float rods = dot(color, vec3(0.03, 0.45, 0.52));

    return mix(rods * vec3(0.86, 1.0, 1.24), color, cones);

}

void main() {

    vec2 centred = vUv - 0.5;
    float aspect = float(textureSize(hdr, 0).x) / float(textureSize(hdr, 0).y);
    float corner = dot(centred * vec2(aspect, 1.0), centred * vec2(aspect, 1.0)) / (0.25 * (aspect * aspect + 1.0));

    vec3 scene = pc.edgeFilter > 0.5 ? ResolveEdges(vUv) : pc.sharpness > 0.0 ? Sharpen(vUv) : texture(hdr, vUv).rgb;

    if (pc.fringe > 0.0) {

        // A simple lens focuses red and blue at slightly different magnifications, more so towards the corners; added as a shift so the sharpening stays.
        vec2 spread = centred * corner * pc.fringe / vec2(textureSize(hdr, 0)) * 2.0;
        vec3 plain = texture(hdr, vUv).rgb;

        // The shift is held within the pixel's own brightness: beside the sun, thousands of times brighter than the sky, the raw difference threw red one way and blue the other and painted a purple halo over the clear air behind a cloud.
        float level = dot(plain, vec3(0.2126, 0.7152, 0.0722));
        float redShift = clamp(texture(hdr, vUv + spread).r - plain.r, -0.5 * level, 0.5 * level);
        float blueShift = clamp(texture(hdr, vUv - spread).b - plain.b, -0.5 * level, 0.5 * level);

        scene.r = max(scene.r + redShift, 0.0);
        scene.b = max(scene.b + blueShift, 0.0);

    }

    float gain = LocalGain(vUv, scene);

    // Energy-conserving: bloom takes its share of the image rather than adding light.
    vec3 color = mix(scene, texture(bloom, vUv).rgb, pc.bloomIntensity) * vec3(pc.whiteRed, pc.whiteGreen, pc.whiteBlue);

    if (pc.flare > 0.0) {

        color += LensFlare(vUv) * pc.flare;

    }

    if (pc.scotopic > 0.5) {

        color = NightVision(color);

    }

    color *= gain;

    // Light reaching the corners crosses the lens obliquely and is spread over more of the sensor.
    float falloff = 1.0 / (1.0 + corner * 0.9);

    color *= mix(1.0, falloff * falloff, pc.vignette);

    vec3 mapped = HueKeepingAces(color);

    // The swapchain encodes sRGB, so dither in (approximately) encoded space and convert back.
    vec3 encoded = pow(clamp(mapped, 0.0, 1.0), vec3(1.0 / 2.2)) + Dither(gl_FragCoord.xy) / 255.0;

    outColor = vec4(pow(max(encoded, vec3(0.0)), vec3(2.2)), 1.0);

}
