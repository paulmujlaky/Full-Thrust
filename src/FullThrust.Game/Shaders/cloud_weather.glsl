// What the weather makes of the air over a point of the ground: the column of cloud there, worked out from the weather maps and from noise too coarse to need a height. Costly, so it is done once for each texel of the maps in cloud_maps.glsl. Needs clouds.glsl.

// A hurricane's own cloud over whatever the maps hold: a clear eye, the ring of storms round it, a dense canopy and rainbands spiralling in at some twelve degrees.
void ApplyCyclones(vec3 body, float cluster, float cell, inout CloudColumn c) {

    for (int i = 0; i < 6; i++) {

        vec4 centre = frame.cyclones[i * 2];
        vec4 shape = frame.cyclones[i * 2 + 1];
        vec3 offset = body - centre.xyz;
        float r = length(offset) * frame.cloudWeather.z;

        if (centre.w < 0.12 || r > 1.35 * shape.z) {

            continue;

        }

        vec3 east = normalize(cross(vec3(0.0, 1.0, 0.0), centre.xyz));
        vec3 north = cross(centre.xyz, east);
        float side = centre.y >= 0.0 ? 1.0 : -1.0;
        float angle = atan(dot(offset, north), dot(offset, east)) * side;
        float strength = centre.w;

        // No eyewall is a true circle.
        float eyewall = shape.x * (1.0 + 0.07 * cos(2.0 * angle + shape.y - shape.w * side) + 0.04 * cos(3.0 * angle - 2.0 * shape.y));

        // Weak storms have no eye yet.
        float open = smoothstep(0.42, 0.7, strength);
        float wind = 4.7 * log(max(r / eyewall, 0.2)) + 0.35 * cluster;
        float arms = cos(angle + wind - shape.w * side) + 0.55 * cos(2.0 * angle + 2.0 * wind + shape.y);
        float canopy = max(mix(0.24, 0.36, strength) * shape.z * (1.0 + 0.16 * cos(angle - shape.y) + 0.15 * arms + 0.06 * cluster), 2.5 * eyewall);
        float fine = cos(5.0 * angle + 3.4 * wind + 1.4 * cell);

        float dense = clamp((canopy - r) / (0.14 * canopy), -3.0, 2.6);
        float bands = 1.15 * arms + 0.5 * fine + 0.6 * cell - mix(0.4, 3.6, smoothstep(0.25, 1.15, r / shape.z));
        float share = smoothstep(0.12, 0.35, strength) * (1.0 - smoothstep(1.05, 1.35, r / shape.z));

        float swirl = max(dense, bands) + 0.25 * fine;

        // The canopy slopes away from the eyewall, rippled by the bands beneath it.
        float roof = mix(1.03, 0.84, smoothstep(0.0, 1.1, r / canopy)) + 0.028 * fine + 0.03 * arms + 0.02 * cell;

        c.storm = mix(c.storm, max(swirl, NoCloud), share);
        c.deck = mix(c.deck, max(swirl - 0.6, NoCloud), share);
        c.low = mix(c.low, max(c.low, swirl + 0.4), share);
        c.rain = mix(c.rain, clamp(0.45 * swirl, 0.0, 1.0), share);
        c.cirrus = max(c.cirrus, share * strength * 0.75 * smoothstep(0.8, 1.05, r / canopy) * (1.0 - smoothstep(1.5, 2.6, r / canopy)));
        c.stormTop = mix(c.stormTop, c.stormTop * mix(0.8, 1.02, strength) * roof, share);
        c.eye = min(c.eye, open > 0.0 ? r - 0.72 * open * eyewall + 1100.0 * cell + 700.0 * fine : 1e6);

        // Low cloud trapped beneath sinking air curls through the calm of the eye.
        float calm = open * (1.0 - smoothstep(0.6, 0.95, r / eyewall));
        float curl = cos(angle - 5.0 * r / eyewall - shape.w * side) + 0.4 * cos(3.0 * angle - 9.0 * r / eyewall + shape.y);

        c.low = mix(c.low, 0.55 + 0.75 * curl + 0.5 * cell, calm);
        c.depth = mix(c.depth, 900.0, calm);
        c.cumuliform = mix(c.cumuliform, 0.3, calm);
        c.rain *= 1.0 - calm;
        c.cirrus *= smoothstep(9000.0, 16000.0, c.eye);

    }

}

// The air over a point of the ground; body and domain are its unit directions on the turning body and in the noise, which drifts with the wind.
CloudColumn ColumnAt(vec3 body, vec3 domain, float footprint) {

    // No finer than readings are apart, or what falls between two would change as the eye moves.
    footprint = max(footprint, 2400.0);

    vec4 weatherHere = textureLod(weatherMap, body, 0.0);
    vec4 stormHere = textureLod(stormMap, body, 0.0);

    vec2 clusters = WideNoise(domain, frame.cloudDrift.z, ClusterTile, footprint);
    float cluster = clusters.r;
    float cell = clusters.g;

    CloudColumn c;

    c.cumuliform = weatherHere.g;

    // Winds draw patches of cloud out into streaks and curl them round each other.
    vec2 meso = textureLod(cloudNoise, domain * ((frame.cloudWeather.z + frame.cloudDrift.z) / MesoTile) + 0.19, max(CloudLod(footprint, MesoTile), 2.5)).rg;
    float patches = Waves(meso);

    c.base = stormHere.b * 1000.0;
    c.depth = max(stormHere.a * 1000.0, 120.0);

    // Cumulus gathers in clusters; a sheet breaks into closed cells tens of kilometres wide, bright in the middle and thin at the seams (Wood and Hartmann 2006).
    float clump = mix(0.75 * cell + 0.35 * cluster, 0.6 * cluster + 0.25 * cell, c.cumuliform);

    c.low = weatherHere.r > 0.01 ? Probit(weatherHere.r) * 1.25 + clump + 0.6 * patches : NoCloud;

    c.deck = weatherHere.b > 0.02 ? Probit(weatherHere.b) * 1.4 + 0.65 * cluster + 0.3 * cell + 0.5 * patches : NoCloud;
    c.rain = stormHere.g * smoothstep(-0.8, 0.9, c.deck);
    c.stormTop = TropopauseHeight(body.y);
    c.deckBase = DeckBase(c.base, c.rain);
    c.deckTop = DeckTop(c.deck, c.deckBase, c.stormTop);

    c.storm = NoCloud;

    float storms = stormHere.r;

    if (storms > 0.02) {

        c.storm = WideNoise(domain, frame.cloudDrift.w, StormTile, footprint).g + 0.3 * cluster + 0.2 * cell - mix(4.4, 1.55, sqrt(storms));

        // Rain falls from the towers, not from the anvils they spread.
        c.rain = max(c.rain, clamp(0.55 + 0.6 * c.storm, 0.0, 1.0));

    }

    c.eye = 1e6;
    c.cirrus = weatherHere.a * clamp(0.75 + 0.3 * cluster, 0.0, 1.5);

    ApplyCyclones(body, cluster, cell, c);

    c.anvil = c.storm;

    FindExtent(c);

    return c;

}

