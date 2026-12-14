// Where the sea meets the beach: a rim of foam the last of the wash leaves along the waterline, broken into lace.

// Metres of water over which the rim fades out, at least and at most, and screen pixels it spans at the least, so a far shore draws an even line rather than speckle.
const float RimDepth = 0.05;
const float RimDepthMost = 0.5;
const float RimPixels = 1.5;

// Metres across the band of foam the wash leaves; a pixel wider than that holds only its share, so steep drops seen from orbit draw no lines.
const float RimBand = 2.0;

// Share of the rim a shore sheltered from the swell keeps.
const float ShelteredRim = 0.3;

// Foam along the waterline over water depth metres deep, which deepens by depthStep per pixel; exposure 0 to 1 to the swell, absolute in body-fixed plane metres, at a pixel metresPerPixel wide.
float ShoreRim(float depth, float depthStep, float exposure, vec2 absolute, float time, float metresPerPixel) {

    // The band's depth is its width up the bed's slope, which the depth's step per pixel gives.
    float pixel = max(metresPerPixel, 1e-3);
    float slope = depthStep / pixel;
    float width = clamp(slope * max(RimBand, RimPixels * pixel), RimDepth, RimDepthMost);
    float rim = exp(-max(depth, 0.0) / width) * min(RimBand / pixel, 1.0);

    if (rim < 0.01) {

        return 0.0;

    }

    // Spent foam lies in strands along a drifting net, bent into curls; once a pixel spans the net it keeps the strands' mean.
    vec2 cells = absolute * (1.0 / 2.2);
    vec2 curl = vec2(SeaNoise(vec3(cells * 1.7, time * 0.07)), SeaNoise(vec3(cells * 1.7 + 23.1, time * 0.07 + 5.3))) - 0.5;
    float strands = mix(exp(-7.0 * SeaCells(cells + curl * 0.9, time * 0.6)), 0.2, smoothstep(0.5, 3.0, metresPerPixel));
    float lace = smoothstep(0.3, 0.75, strands * 0.7 + SeaNoise(vec3(absolute * (1.0 / 40.0), time * 0.02)) * 0.6);

    return rim * (0.45 + 0.55 * lace) * mix(ShelteredRim, 1.0, clamp(exposure, 0.0, 1.0));

}
