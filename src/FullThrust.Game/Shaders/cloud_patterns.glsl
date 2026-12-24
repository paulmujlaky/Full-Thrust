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

// Where to read a cube map for a smooth blend of its texels: a B-spline made of four straight readings. In the kinks of a straight blend every streak would bend at once, and the edges of what the map holds would run in steps.
struct Spline {

    vec3 points[4];

    // Share of the points that lie further along the face, one way and the other.
    vec2 far;

};

Spline SplineAt(vec3 body, int size) {

    vec2 uv;
    int face = CubeFace(body, uv);

    vec2 place = (uv * 0.5 + 0.5) * float(size) - 0.5;
    vec2 cell = floor(place);
    vec2 f = place - cell;
    vec2 g = 1.0 - f;

    vec2 w0 = g * g * g / 6.0;
    vec2 w1 = (4.0 + f * f * (3.0 * f - 6.0)) / 6.0;
    vec2 w3 = f * f * f / 6.0;
    vec2 near = w0 + w1;
    vec2 far = 1.0 - near;

    float texel = 2.0 / float(size);
    vec2 a = (cell - 0.5 + w1 / near) * texel - 1.0;
    vec2 b = (cell + 1.5 + w3 / far) * texel - 1.0;

    return Spline(vec3[4](CubeDirection(face, a), CubeDirection(face, vec2(b.x, a.y)), CubeDirection(face, vec2(a.x, b.y)), CubeDirection(face, b)), far);

}

vec4 Smoothed(samplerCube map, Spline spline) {

    vec4 near = mix(textureLod(map, spline.points[0], 0.0), textureLod(map, spline.points[1], 0.0), spline.far.x);
    vec4 far = mix(textureLod(map, spline.points[2], 0.0), textureLod(map, spline.points[3], 0.0), spline.far.x);

    return mix(near, far, spline.far.y);

}

Origin OriginAt(samplerCube before, samplerCube after, vec3 body) {

    Spline spline = SplineAt(body, textureSize(before, 0).x);
    vec3 points[4] = spline.points;
    vec2 far = spline.far;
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

// A pair of patterns: where to read the one and the other, and the point itself, in metres from the body's centre.
struct Origins {

    Origin first;
    Origin second;

    vec3 here;

};

Origins OriginsBelow(vec3 body) {

    return Origins(OriginAt(cloudPatterns[0], cloudPatterns[1], body), OriginAt(cloudPatterns[2], cloudPatterns[3], body), body * frame.cloudWeather.z);

}

Origins OriginsAloft(vec3 body) {

    return Origins(OriginAt(cloudPatternsAloft[0], cloudPatternsAloft[1], body), OriginAt(cloudPatternsAloft[2], cloudPatternsAloft[3], body), body * frame.cloudWeather.z);

}

// How much of a pattern outlasts the winds. Pinched many times over, its strands lie side by side like grooves; real air has mixed them by then.
float Unmixed(Origin origin) {

    return smoothstep(5.0, 2.0, origin.pinch);

}

// One of a pair of patterns. Whatever is mixed gives way to the same waves as they are before any wind draws them out.
float DrawnFrom(Origin origin, vec3 here, float shift, float tile, float footprint) {

    float unmixed = Unmixed(origin);
    float waves = unmixed > 0.0 ? unmixed * CrossedWaves(origin.at / tile + shift, tile, footprint * origin.pinch) : 0.0;

    return unmixed < 1.0 ? waves + sqrt(1.0 - unmixed * unmixed) * CrossedWaves(here / tile + shift + 0.21, tile, footprint) : waves;

}

// Smooth waves of the noise pulled about by the winds, in standard deviations.
float Drawn(Origins from, float tile, float footprint) {

    return frame.cloudPatterns.y * DrawnFrom(from.first, from.here, 0.0, tile, footprint) + frame.cloudPatterns.z * DrawnFrom(from.second, from.here, 0.43, tile, footprint);

}

// As Drawn, for patterns so small that nobody sees them repeat.
float FinelyDrawn(Origins from, float tile, float footprint) {

    float first = Waves(textureLod(cloudNoise, from.first.at / tile, CloudLod(footprint * from.first.pinch, tile)).rg);
    float second = Waves(textureLod(cloudNoise, from.second.at / tile + 0.43, CloudLod(footprint * from.second.pinch, tile)).rg);

    return frame.cloudPatterns.y * Unmixed(from.first) * first + frame.cloudPatterns.z * Unmixed(from.second) * second;

}

// Seconds the winds have had so far for each of a pair of patterns.
vec2 PatternAges() {

    return max(vec2(frame.cloudPatterns.w, fract(frame.cloudPatterns.w + 0.5)) * PatternSeconds, 1.0);

}

// The patterns as they would stand had the winds had no more than some hours for them: drawn out into fibres, but not into needles.
Origins Fresher(Origins from, float hours) {

    vec2 shares = min(hours * 3600.0 / PatternAges(), 1.0);

    from.first = Origin(mix(from.here, from.first.at, shares.x), mix(1.0, from.first.pinch, shares.x));
    from.second = Origin(mix(from.here, from.second.at, shares.y), mix(1.0, from.second.pinch, shares.y));

    return from;

}

// Metres a second by which the high winds outrun the clouds below them, over the hours the patterns remember.
vec3 ShearAt(vec3 body, Origins below, Origins aloft) {

    vec2 weights = frame.cloudPatterns.yz * frame.cloudPatterns.yz / PatternAges();
    vec3 shear = (below.first.at - aloft.first.at) * weights.x + (below.second.at - aloft.second.at) * weights.y;

    return shear - body * dot(shear, body);

}

// Fibres of ice drawn out by the high winds: optical depth of the cirrus where a ray crosses it.
float CirrusDepth(vec3 body, float amount, float footprint) {

    if (amount <= 0.01) {

        return 0.0;

    }

    // Ice falls into slower air as it drifts, so none of its fibres runs quite straight.
    vec4 sway = textureLod(cloudNoise, body * (frame.cloudWeather.z / 90000.0), max(CloudLod(footprint, 90000.0), 2.0));
    vec3 aside = 1000.0 * vec3(0.7 * Waves(sway.rg), (sway.ba - CellMean) / CellSpread);

    Origins from = OriginsAloft(normalize(body + aside / frame.cloudWeather.z));
    Origins fresh = Fresher(from, 9.0);

    float veil = 0.6 * Drawn(from, 520000.0, footprint) + 0.55 * Drawn(fresh, 90000.0, footprint) + 0.5 * FinelyDrawn(fresh, 14000.0, footprint);

    return amount * 1.6 * smoothstep(-0.9, 2.2, veil + 1.1 * Probit(clamp(amount * 0.85, 0.0, 0.95)));

}
