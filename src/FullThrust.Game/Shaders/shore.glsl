// Waves on a coast: swell that shoals into narrow crests, breaks where the water grows too shallow for it, and runs on to the sand as foam.
#include "swash.glsl"

const float ShoreZoneReach = 600.0;
const float ShoreGradStep = 9.0;

// Waves break once their height reaches this share of the water depth on a gentle bed, and a larger one on a steep bed (McCowan 1894, Galvin 1968).
const float BreakerIndex = 0.78;
const float SteepBreakerIndex = 1.1;

// Depth in metres at which the open sea's swell hands over to the shore trains, as DepthGains takes the longest cascade away.
const float ShoreHandover = 12.0;

struct ShoreGeometry {

    // Unit vector in the wave plane from sea toward land.
    vec2 shoreDir;

    float bedSlope;
    float beach;
    float cliff;

};

struct ShoreWaves {

    vec3 shift;
    vec2 slope;

    // 0 to 1 where a crest stands thin enough for light to shine through.
    float crest;

    // Foam on the breaking face, and the trail it leaves behind it.
    float roller;
    float trail;

    float breaking;

};

struct ShoreSurface {

    vec2 slope;

    float foam;
    float foamShade;
    float crest;
    float turbidity;
    float roughnessBoost;

};

// east and north are the bed ShoreGradStep metres away each way.
ShoreGeometry ShoreGeometryFrom(vec4 bed, vec4 east, vec4 north) {

    ShoreGeometry g;

    vec2 away = vec2(east.z - bed.z, north.z - bed.z) / ShoreGradStep;
    float rate = length(away);

    g.shoreDir = rate > 1e-4 ? -away / rate : -frame.waves[2].xy;

    vec2 deeper = vec2(east.x - bed.x, north.x - bed.x) / ShoreGradStep;

    g.bedSlope = clamp(dot(deeper, -g.shoreDir), 0.008, 1.5);
    g.beach = 1.0 - smoothstep(0.075, 0.22, g.bedSlope);
    g.cliff = smoothstep(0.14, 0.34, g.bedSlope);

    return g;

}

// One swell train over the shoaling bed. spacing is the mesh's or the pixel's metres: a crest narrower than that is widened, and the train fades once its length is lost.
void AccumulateShoreTrain(float offshore, float depth, float along, vec2 absolute, ShoreGeometry g, float swell, int train, float time, float spacing, inout ShoreWaves waves) {

    float omega = 6.2831853 / ShorePeriods[train];
    float k;
    float turns = (omega * time + ShorePhase(offshore, omega, k) + along) / 6.2831853 + ShoreSeeds[train];
    float wavelength = 6.2831853 / k;

    float handover = 1.0 - smoothstep(ShoreHandover * 0.7, ShoreHandover * 1.2, depth);
    float near = (1.0 - smoothstep(ShoreZoneReach * 0.55, ShoreZoneReach, offshore)) * smoothstep(-5.0, 3.0, offshore);
    float resolved = 1.0 - smoothstep(0.1, 0.3, spacing / wavelength);

    if (handover * near <= 0.0) {

        return;

    }

    // Water piles up a little where waves break, so the last of a bore still reaches the sand.
    float h = max(depth, 0.02) + 0.08 * swell;

    // Green's law: height grows with the fourth root of the depth's fall, until the bed trips the wave.
    // No crest runs the length of a coast: each stands in stretches, the shorter train's fewer, and only near the sand do they join up.
    float stretch = ShoreNoise2(absolute * (1.0 / 85.0) + floor(turns + 0.5) * vec2(3.7, 5.3) + 11.0 * float(train));
    float stands = train == 0 ? mix(1.0, 0.15 + 0.95 * smoothstep(0.32, 0.6, stretch), smoothstep(8.0, 35.0, offshore)) : smoothstep(0.45, 0.7, stretch) * smoothstep(5.0, 25.0, offshore);

    if (stands <= 0.0) {

        return;

    }

    float offered = swell * stands * ShoreShares[train] * ShoreCrest(turns, absolute, ShoreSeeds[train]) * pow(ShoreHandover / max(h, 0.5), 0.25);

    // The Iribarren number tells how: gentle beds let crests spill, steeper ones trip them into a curl, and cliffs only make them surge.
    float trip = g.bedSlope * ShorePeriods[train] * sqrt(1.56 / max(offered, 0.3));
    float plunging = smoothstep(0.3, 0.65, trip) * (1.0 - smoothstep(2.5, 4.0, trip));

    float limit = mix(BreakerIndex, SteepBreakerIndex, plunging) * h;
    float excess = offered / limit;
    float breaking = smoothstep(0.9, 1.1, excess);

    // A broken wave sheds height until it runs on as a bore, lower for its depth than the crest was (Dally et al. 1985).
    float height = min(offered, limit * mix(1.0, 0.6, smoothstep(1.1, 2.4, excess))) * handover * near * resolved;

    // Waves in shallow water stand apart as solitary crests, each as wide as its height and depth make it, with long flat troughs between.
    float narrow = clamp(h * sqrt(4.0 * h / (3.0 * max(height, 0.05))) / wavelength, 0.03, 0.2);
    float least = 0.8 * spacing / wavelength;
    float steep = smoothstep(0.5, 1.0, excess);
    float front = max(narrow * mix(1.0, 0.45, steep), least);
    float back = max(narrow * mix(1.0, 1.4, steep), least);

    // Periods from the crest: negative on the face towards the shore.
    float crest = floor(turns + 0.5);
    float loose = smoothstep(5.0, 60.0, offshore) * smoothstep(0.16, 0.08, back);
    float d = turns - crest + (loose > 0.0 ? loose * ShoreWander(crest, absolute, ShoreSeeds[train]) : 0.0);
    float width = d < 0.0 ? front : back;
    float s = d / width;
    float sech = 1.0 / cosh(min(abs(s), 12.0));
    float shape = sech * sech;
    float rate = -2.0 * shape * tanh(clamp(s, -12.0, 12.0)) / (width * wavelength);

    // Crests outrun the water under them, and over a steep bed are thrown clear of it.
    float throwing = plunging * smoothstep(0.85, 1.05, excess) * (1.0 - smoothstep(1.3, 1.8, excess));
    float carried = height * shape * (0.25 + 1.2 * throwing * shape * shape);
    float carriedRate = height * rate * (0.25 + 3.6 * throwing * shape * shape);

    waves.shift.y += height * (shape - front - back);
    waves.shift.xz += g.shoreDir * carried;

    // Distance offshore grows seaward, against shoreDir.
    waves.slope -= g.shoreDir * clamp(height * rate / max(1.0 - carriedRate, 0.35), -1.6, 1.6);

    float lip = (d + 0.5 * front) / (front * mix(0.6, 1.4, smoothstep(1.05, 1.7, excess)));

    waves.crest = max(waves.crest, smoothstep(0.3, 0.9, shape) * smoothstep(0.35, 0.8, height / h) * (1.0 - 0.6 * breaking));

    if (breaking <= 0.0) {

        return;

    }

    // Low stretches of a crest barely whiten, and no crest whitens evenly.
    float vigour = smoothstep(0.35, 1.05, offered / (swell * ShoreShares.x * 1.5));
    float torn = ShoreNoise2(absolute * (1.0 / 9.0) + crest * 3.3);
    float shown = handover * near * mix(0.04, 1.0, vigour) * smoothstep(-0.1, 0.5, torn + 0.9 * vigour - 0.5);

    waves.roller = max(waves.roller, shown * breaking * mix(0.15, exp(-lip * lip), resolved));
    waves.trail = max(waves.trail, shown * breaking * mix(0.25, smoothstep(-0.3 * front, front, d) * exp(-max(d, 0.0) * wavelength / (4.0 + 5.0 * swell)) * smoothstep(0.5, 0.36, d), resolved));
    waves.breaking = max(waves.breaking, shown * breaking);

}

ShoreWaves ShoreWavesAt(vec2 absolute, vec4 bed, float depth, ShoreGeometry g, float wind, float time, float spacing) {

    ShoreWaves waves = ShoreWaves(vec3(0.0), vec2(0.0), 0.0, 0.0, 0.0, 0.0);
    float exposure = clamp(bed.w, 0.0, 1.0);

    if (bed.z >= ShoreZoneReach || bed.z < -12.0 || exposure < 0.02) {

        return waves;

    }

    float along = ShoreAlongPhase(absolute);
    float swell = ShoreSwell(wind) * mix(0.3, 1.0, exposure);

    AccumulateShoreTrain(bed.z, depth, along, absolute, g, swell, 0, time, spacing, waves);
    AccumulateShoreTrain(bed.z, depth, along, absolute, g, swell, 1, time, spacing, waves);

    return waves;

}

vec3 ShoreDisplacement(vec2 plane, vec4 bed, ShoreGeometry g, float wind, float time, float spacing) {

    return ShoreWavesAt(AnchoredPlane(plane), bed, max(bed.x, 0.0), g, wind, time, spacing).shift;

}

#ifdef SHORE_SURFACE

ShoreSurface EvaluateShoreSurface(vec2 plane, vec2 absolute, vec4 bed, float depth, float depthStep, float wind, float time, float metresPerPixel) {

    ShoreSurface surf = ShoreSurface(vec2(0.0), 0.0, 1.0, 0.0, 0.0, 0.0);
    float offshore = bed.z;

    if (offshore >= ShoreZoneReach || (bed.x > ShoreHandover * 1.2 && offshore > 16.0)) {

        return surf;

    }

    ShoreGeometry g = ShoreGeometryFrom(bed, BathymetryFast(plane + vec2(ShoreGradStep, 0.0)), BathymetryFast(plane + vec2(0.0, ShoreGradStep)));

    float exposure = clamp(bed.w, 0.0, 1.0);
    float pixel = max(metresPerPixel, 1e-3);
    float swell = ShoreSwell(wind) * mix(0.3, 1.0, exposure);

    // The bed the mesh was raised over, not the water under this pixel, which a passing crest deepens.
    ShoreWaves waves = ShoreWavesAt(absolute, bed, max(bed.x, 0.0), g, wind, time, pixel);

    float shallows = (1.0 - smoothstep(0.3, 1.0 + 1.3 * swell, depth)) * smoothstep(-6.0, 1.0, offshore) * exposure;

    float high = smoothstep(0.08, 0.7, pixel);
    float rafts = 0.5;
    float froth = 0.3;
    float lace = 0.2;
    float chunks = 0.5;

    if (max(max(waves.roller, waves.trail), max(shallows, step(depth, 1.0))) > 0.015) {

        if (high < 1.0) {

            SampleFoamTexture(absolute, g.shoreDir, time, pixel, froth, lace, chunks);

        }

        // Old foam gathers in rafts between rips of clear water.
        rafts = smoothstep(0.35, 0.75, 0.6 * ShoreNoise2(absolute * (1.0 / 38.0) + time * 0.012) + 0.4 * (high < 1.0 ? chunks : ShoreNoise2(absolute * (1.0 / 9.0) - time * 0.03)));

    }

    // The tumbling face is all but solid white; behind it the foam opens into a net.
    float thick = smoothstep(0.4, 1.6, depth);
    float roller = smoothstep(mix(0.3, 0.12, thick), mix(0.85, 0.6, thick), waves.roller * (0.45 + 0.35 * froth + 0.45 * lace) + (chunks - 0.5) * 0.3);
    float trail = smoothstep(1.0 - 0.9 * waves.trail, 1.25 - 0.75 * waves.trail + 0.6 * min(pixel, 1.0), 0.7 * chunks + 0.9 * lace);

    // From above the net is too fine to see: what is left is a pale, ragged band behind each breaker.
    roller = mix(roller, waves.roller * mix(0.3, 0.95, rafts), high);
    trail = mix(trail, smoothstep(0.0, 0.9, waves.trail) * mix(0.2, 1.0, rafts), high);
    float drifting = shallows * mix(0.25, 1.0, rafts) * lace * (0.35 + 0.6 * chunks) * (0.45 + 0.5 * waves.breaking);

    // Where the sea thins out over the ground its edge carries the bubbles it gathered.
    float rim = exp(-max(depth, 0.0) / clamp(depthStep / pixel * max(1.2, 1.5 * pixel), 0.03, 0.3)) * min(1.8 / pixel, 1.0) * exposure * (0.2 + 0.55 * froth);

    float splash = 0.0;

    if (g.cliff > 0.05 && offshore < 16.0) {

        float omega = 6.2831853 / ShorePeriods.x;
        float k;
        float turns = (omega * time + ShorePhase(0.0, omega, k) + ShoreAlongPhase(absolute)) / 6.2831853 + ShoreSeeds.x;
        float impact = exp(-3.0 * fract(turns));

        splash = g.cliff * exposure * exp(-max(offshore, 0.0) / (1.5 + 3.0 * swell * impact)) * smoothstep(0.24, 0.82, froth * 0.75 + impact * 0.5) * 0.9;

    }

    float detail = 1.0 - smoothstep(3.5, 24.0, pixel);
    vec2 churn = vec2(froth - 0.5, chunks - 0.5) * (0.12 * shallows + 1.1 * waves.roller) * detail;

    surf.slope = (waves.slope + churn) * smoothstep(0.02, 0.2, depth);
    surf.foam = clamp(max(max(roller * 0.94, trail * mix(0.5, 0.8, rafts)), max(max(drifting, rim), splash)), 0.0, 0.95);
    surf.foamShade = mix(1.0, mix(0.5, 1.12, 0.45 * chunks + 0.55 * froth), clamp(roller + 0.7 * splash, 0.0, 1.0));
    surf.crest = waves.crest * detail;
    surf.turbidity = clamp((shallows * 0.55 + waves.roller * 0.4) * g.beach, 0.0, 1.0);
    surf.roughnessBoost = clamp(shallows * 0.1 + waves.roller * 0.22 + splash * 0.18, 0.0, 0.32);

    return surf;

}

#endif
