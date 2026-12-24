// Streaks and curls the winds draw clouds out into. Noise is read not where a cloud is but where the air over it lay when its pattern was last renewed, so it comes out pulled about by every wind since. Needs clouds.glsl and weather_sphere.glsl.

// Written by weather_drift.comp: the way back from each point, in km. Two patterns take turns, each kept in the simulation's two latest states: first the one, then the other.
layout(set = 0, binding = 39) uniform samplerCube cloudPatterns[4];
layout(set = 0, binding = 40) uniform samplerCube cloudPatternsAloft[4];

// Mirrors WeatherSimulation.PatternSteps.
const float PatternSeconds = 86400.0;

// Where the air over a point lay, in metres from the body's centre.
struct Origin {

    vec3 at;

    // Metres of the pattern to each metre here, across the streaks.
    float pinch;

};

// Through a cubic, for in the kinks of a straight blend every streak would bend at once.
Origin OriginAt(samplerCube before, samplerCube after, vec3 body) {

    int size = textureSize(before, 0).x;
    vec2 uv;
    int face = CubeFace(body, uv);

    vec2 place = (uv * 0.5 + 0.5) * float(size) - 0.5;
    vec2 cell = floor(place);
    vec2 f = place - cell;
    vec2 g = 1.0 - f;

    // A B-spline made of four straight readings.
    vec2 w0 = g * g * g / 6.0;
    vec2 w1 = (4.0 + f * f * (3.0 * f - 6.0)) / 6.0;
    vec2 w3 = f * f * f / 6.0;
    vec2 near = w0 + w1;
    vec2 far = 1.0 - near;

    float texel = 2.0 / float(size);
    vec2 a = (cell - 0.5 + w1 / near) * texel - 1.0;
    vec2 b = (cell + 1.5 + w3 / far) * texel - 1.0;

    vec3 points[4] = vec3[4](CubeDirection(face, a), CubeDirection(face, vec2(b.x, a.y)), CubeDirection(face, vec2(a.x, b.y)), CubeDirection(face, b));
    vec3 origins[4];

    for (int i = 0; i < 4; i++) {

        vec3 back = mix(textureLod(before, points[i], 0.0).xyz, textureLod(after, points[i], 0.0).xyz, frame.cloudPatterns.x);

        points[i] *= frame.cloudWeather.z;
        origins[i] = points[i] + back * 1000.0;

    }

    Origin origin;

    vec3 shift = mix(mix(origins[0] - points[0], origins[1] - points[1], far.x), mix(origins[2] - points[2], origins[3] - points[3], far.x), far.y);

    origin.at = body * frame.cloudWeather.z + shift;

    // How much faster the origin moves than the point.
    float across = length(mix(origins[1] - origins[0], origins[3] - origins[2], far.y)) / length(points[1] - points[0]);
    float along = length(mix(origins[2] - origins[0], origins[3] - origins[1], far.x)) / length(points[2] - points[0]);

    origin.pinch = max(across, along);

    return origin;

}

// A pair of patterns: where to read the one and the other.
struct Origins {

    Origin first;
    Origin second;

};

Origins OriginsBelow(vec3 body) {

    return Origins(OriginAt(cloudPatterns[0], cloudPatterns[1], body), OriginAt(cloudPatterns[2], cloudPatterns[3], body));

}

Origins OriginsAloft(vec3 body) {

    return Origins(OriginAt(cloudPatternsAloft[0], cloudPatternsAloft[1], body), OriginAt(cloudPatternsAloft[2], cloudPatternsAloft[3], body));

}

// Smooth waves of the noise pulled about by the winds, in standard deviations.
float Drawn(Origins from, float tile, float footprint) {

    float first = CrossedWaves(from.first.at / tile, tile, footprint * from.first.pinch);
    float second = CrossedWaves(from.second.at / tile + 0.43, tile, footprint * from.second.pinch);

    return frame.cloudPatterns.y * first + frame.cloudPatterns.z * second;

}

// As Drawn, for patterns so small that nobody sees them repeat.
float FinelyDrawn(Origins from, float tile, float footprint) {

    float first = Waves(textureLod(cloudNoise, from.first.at / tile, CloudLod(footprint * from.first.pinch, tile)).rg);
    float second = Waves(textureLod(cloudNoise, from.second.at / tile + 0.43, CloudLod(footprint * from.second.pinch, tile)).rg);

    return frame.cloudPatterns.y * first + frame.cloudPatterns.z * second;

}

// Metres a second by which the high winds outrun the clouds below them, over the hours the patterns remember.
vec3 ShearAt(vec3 body, Origins below, Origins aloft) {

    float first = frame.cloudPatterns.w * PatternSeconds;
    float second = fract(frame.cloudPatterns.w + 0.5) * PatternSeconds;
    vec2 weights = frame.cloudPatterns.yz * frame.cloudPatterns.yz;

    vec3 shear = (below.first.at - aloft.first.at) * (weights.x / max(first, 1.0)) + (below.second.at - aloft.second.at) * (weights.y / max(second, 1.0));

    return shear - body * dot(shear, body);

}

// Fibres of ice drawn out by the high winds: optical depth of the cirrus where a ray crosses it.
float CirrusDepth(vec3 body, float amount, float footprint) {

    if (amount <= 0.01) {

        return 0.0;

    }

    Origins from = OriginsAloft(body);

    float veil = 0.6 * Drawn(from, 520000.0, footprint) + 0.6 * Drawn(from, 90000.0, footprint) + 0.5 * FinelyDrawn(from, 14000.0, footprint);

    return amount * 1.6 * smoothstep(-0.9, 2.2, veil + 1.1 * Probit(clamp(amount * 0.85, 0.0, 0.95)));

}
