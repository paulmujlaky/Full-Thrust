// What the weather makes of the air over a point of the ground: the column of cloud there, worked out from the weather maps and from noise too coarse to need a height. Costly, so it is done once for each texel of the maps in cloud_maps.glsl. Needs clouds.glsl, weather_sphere.glsl and cloud_patterns.glsl.

// Metres across the cells that air overturning above the open sea settles into.
const float CellWidth = 34000.0;

// Hours for which the winds aloft carry off what storms send up, and how many times along the way it is looked for.
const float AnvilHours = 2.5;
const int AnvilSteps = 5;

// Metres they mostly get in that time.
const float AnvilDrift = 100000.0;

// Shares of the sky the weather maps may leave out. Whatever they hold less of has to have thinned out to nothing by then, or it would break off with the maps' own texels for an edge.
const float LeastCover = 0.001;
const float LeastStorms = 0.002;

// How far a point stands from the walls between cells scattered evenly through space, as a share of their width: 0 on a wall, 0.4 in the middle of most.
float WithinCell(vec3 p) {

    ivec3 cell = ivec3(floor(p));
    vec3 f = p - vec3(cell);
    float nearest = 9.0;
    float next = 9.0;

    for (int k = 0; k < 27; k++) {

        ivec3 offset = ivec3(k % 3, k / 3 % 3, k / 9) - 1;
        vec3 away = vec3(offset) + SphereRandom(cell + offset, 91u) - f;
        float d = dot(away, away);

        next = d < nearest ? nearest : min(next, d);
        nearest = min(nearest, d);

    }

    return sqrt(next) - sqrt(nearest);

}

// Potential of thunderstorms, which gather into clusters of every size.
float StormAt(vec3 body, vec3 domain, float footprint) {

    float storms = textureLod(stormMap, body, 0.0).r;

    if (storms <= LeastStorms) {

        return NoCloud;

    }

    float clusters = 0.6 * WideWaves(domain, frame.cloudDrift.w, FieldTile, footprint) + 0.55 * WideWaves(domain, frame.cloudDrift.w, 0.6 * StormTile, footprint) + 0.35 * WideNoise(domain, frame.cloudDrift.w, StormTile, footprint).g + 0.45 * WideNoise(domain, frame.cloudDrift.z, ClusterTile, footprint).g;

    return clusters - mix(4.4, 1.55, sqrt(storms)) - 3.0 * smoothstep(0.03, LeastStorms, storms);

}

// Whether storms may stand at a point, or near enough for what they send up to drift over it: anvils spread out to sea from storms that only the land can feed.
bool StormsNear(vec3 body, float here) {

    vec3 east = EastAt(body);
    vec3 north = cross(body, east);
    float storms = here;

    for (int i = 0; i < 6; i++) {

        float turn = 1.0471976 * float(i);

        storms = max(storms, textureLod(stormMap, body + (east * cos(turn) + north * sin(turn)) * (AnvilDrift / frame.cloudWeather.z), 0.0).r);

    }

    return storms > LeastStorms;

}

// Potential of the anvils storms spread: what the high winds have carried off from towers that stand upwind, ever thinner and more frayed.
float AnvilAt(vec3 body, vec3 domain, vec3 shear, float storm, float gathered, float fibres, float footprint) {

    vec4 toLocal = vec4(-frame.cloudRotation.xyz, frame.cloudRotation.w);
    vec3 back = shear * (-AnvilHours * 3600.0 / (float(AnvilSteps) * frame.cloudWeather.z));
    vec3 step = QuaternionRotate(frame.cloudDomain, QuaternionRotate(toLocal, back));
    float anvil = storm;

    // Whatever is smaller than a step would show once for each, in a row like teeth.
    float smeared = max(footprint, length(back) * frame.cloudWeather.z);

    for (int i = 1; i <= AnvilSteps; i++) {

        float age = float(i) / float(AnvilSteps);

        anvil = max(anvil, StormAt(normalize(body + back * float(i)), normalize(domain + step * float(i)), smeared) + gathered - 1.2 * age * age + 0.5 * age * fibres);

    }

    return anvil;

}

// A hurricane's own cloud over whatever the maps hold: a clear eye, the ring of storms round it, a smooth dense canopy frayed by the air that streams out aloft, and rainbands that spiral in, steeper the further out.
void ApplyCyclones(vec3 body, vec3 domain, float footprint, inout CloudColumn c) {

    for (int i = 0; i < 6; i++) {

        vec4 centre = frame.cyclones[i * 2];
        vec4 shape = frame.cyclones[i * 2 + 1];
        vec3 offset = body - centre.xyz;
        float r = length(offset) * frame.cloudWeather.z;

        if (centre.w < 0.12 || r > 1.45 * shape.z) {

            continue;

        }

        vec3 east = normalize(cross(vec3(0.0, 1.0, 0.0), centre.xyz));
        vec3 north = cross(centre.xyz, east);
        float side = centre.y >= 0.0 ? 1.0 : -1.0;
        float angle = atan(dot(offset, north), dot(offset, east)) * side;
        float strength = centre.w;

        // No eyewall is a true circle.
        float eyewall = shape.x * (1.0 + 0.07 * cos(2.0 * angle + shape.y - shape.w * side) + 0.04 * cos(3.0 * angle - 2.0 * shape.y));

        // Noise wound up round the eye as the winds wind up the cloud, tighter the further in.
        float outward = log(max(r / eyewall, 0.2));
        float wind = outward * (5.7 - 0.65 * outward);
        float turned = angle + wind - shape.w * side;
        vec3 wound = vec3(vec2(cos(turned), sin(turned)) * r, shape.y * 90000.0);
        float coils = CrossedWaves(wound / 900000.0, 900000.0, 5.0 * footprint);
        float strands = CrossedWaves(wound / 260000.0, 260000.0, 5.0 * footprint);
        float cells = WideNoise(domain, frame.cloudDrift.z, ClusterTile, footprint).g;

        // Aloft the air streams out, turning the other way, and combs the rim of the canopy into fibres.
        float reach = mix(0.3, 0.5, strength) * shape.z;
        float blown = angle - 0.9 * log(max(r / reach, 0.2)) - shape.w * side;
        float fibres = CrossedWaves(vec3(vec2(cos(blown), sin(blown)) * (0.8 * reach + 0.2 * r), shape.y * 90000.0) / 240000.0, 240000.0, footprint);

        // Weak storms have no eye yet.
        float open = smoothstep(0.42, 0.7, strength);
        float arms = cos(turned) + 0.55 * cos(2.0 * angle + 2.0 * wind + shape.y);
        float canopy = max(reach * (1.0 + 0.16 * cos(angle - shape.y) + 0.12 * arms), 2.5 * eyewall);

        float dense = clamp((canopy * (1.0 + 0.1 * fibres) - r) / (0.2 * canopy), -3.0, 2.6);
        float bands = 0.85 * arms + 0.7 * coils + 0.3 * strands + 0.45 * cells - mix(0.2, 3.4, smoothstep(0.25, 1.25, r / shape.z));
        float share = smoothstep(0.12, 0.35, strength) * (1.0 - smoothstep(1.1, 1.45, r / shape.z));
        float inside = smoothstep(-0.5, 1.5, dense);
        float swirl = max(dense, bands) + 0.25 * strands * (1.0 - inside);

        // The canopy slopes away from the eyewall, barely rippled by the bands beneath it.
        float roof = mix(1.03, 0.86, smoothstep(0.0, 1.1, r / canopy)) + 0.012 * coils + 0.004 * strands;

        c.storm = mix(c.storm, max(swirl, NoCloud), share);
        c.anvil = mix(c.anvil, max(swirl, NoCloud), share);
        c.deck = mix(c.deck, max(swirl - 0.6, NoCloud), share);
        c.low = mix(c.low, max(c.low, swirl + 0.4), share);
        c.rain = mix(c.rain, clamp(0.45 * swirl, 0.0, 1.0), share);
        c.cirrus = max(c.cirrus, share * strength * clamp(0.75 + 0.4 * fibres, 0.0, 1.0) * smoothstep(0.8, 1.05, r / canopy) * (1.0 - smoothstep(1.4, 2.4, r / canopy)));
        c.stormTop = mix(c.stormTop, c.stormTop * mix(0.8, 1.02, strength) * roof, share);
        c.eye = min(c.eye, open > 0.0 ? r - 0.72 * open * eyewall + 1200.0 * coils : 1e6);

        // Low cloud trapped beneath sinking air curls through the calm of the eye.
        float calm = open * (1.0 - smoothstep(0.6, 0.95, r / eyewall));
        float curl = cos(angle - 5.0 * r / eyewall - shape.w * side) + 0.4 * cos(3.0 * angle - 9.0 * r / eyewall + shape.y);

        c.low = mix(c.low, 0.55 + 0.75 * curl + 0.4 * strands, calm);
        c.depth = mix(c.depth, 900.0, calm);
        c.cumuliform = mix(c.cumuliform, 0.3, calm);
        c.rain *= 1.0 - calm;
        c.cirrus *= smoothstep(9000.0, 16000.0, c.eye);

    }

}

// The air over a point of the ground; body and domain are its unit directions on the turning body and in the noise, which drifts with the wind. spacing is how many metres the readings lie apart.
CloudColumn ColumnAt(vec3 body, vec3 domain, float spacing) {

    // Coarser than that, or the grid they are read on would show between them.
    float footprint = max(1.6 * spacing, 2400.0);

    Spline spline = SplineAt(body, textureSize(weatherMap, 0).x);
    vec4 weatherHere = Smoothed(weatherMap, spline);
    vec4 stormHere = Smoothed(stormMap, spline);

    // Winds draw patches of cloud out into streaks and curl them round each other.
    Origins below = OriginsBelow(body);
    float broad = Drawn(below, 700000.0, footprint);
    float narrow = Drawn(below, 160000.0, footprint);
    float streaks = 0.75 * broad + 0.66 * narrow;

    // Clouds of every kind gather into systems up to a thousand kilometres and more across, with clear air between them. In the tropics the weather maps are too smooth to hold any.
    float systems = Drawn(below, 6500000.0, footprint);

    // Rising air keeps to rounder shapes, of every size from single showers to fields a few hundred kilometres wide. They count for more than the noise of single clouds does, for in nature the wider a pattern the stronger it is; the other way about, a sky full of cumulus looks from orbit like so much gravel.
    vec2 clusters = WideNoise(domain, frame.cloudDrift.z, ClusterTile, footprint);
    float fields = WideWaves(domain, frame.cloudDrift.w, FieldTile, footprint);
    float groups = WideWaves(domain, frame.cloudDrift.z, MesoTile, footprint);

    CloudColumn c;

    // Where cumulus crowds together it spreads out beneath the warmer air that caps it, so among the heaps lie wide smooth sheets.
    float spread = smoothstep(0.1, 1.3, 0.7 * broad + 0.5 * clusters.r + 0.4 * fields + 0.3 * systems);

    c.cumuliform = min(weatherHere.g, 1.0) * (1.0 - 0.7 * spread);
    c.base = stormHere.b * 1000.0;
    c.depth = max(stormHere.a * 1000.0, 120.0);
    c.low = NoCloud;

    // Each pattern takes nothing from the share of sky under cloud: that share is what the noise as a whole must come out at.
    if (weatherHere.r > LeastCover) {

        float open = clamp(weatherHere.g - 1.0, 0.0, 1.0);
        float heaps = 1.2 * systems + 0.5 * fields + 0.4 * clusters.g + 0.7 * groups + 0.6 * broad + 0.8 * narrow;
        float sheet = 1.1 * systems + 0.7 * streaks + 0.25 * clusters.r;

        if (weatherHere.g < 1.0 || open > 0.0) {

            // Air overturning beneath a lid settles into cells: over cool water a sheet split by thin seams, behind a cold front rings of cumulus round clear middles (Wood and Hartmann 2006).
            float within = WithinCell(domain * ((frame.cloudWeather.z + frame.cloudDrift.z) / CellWidth) + 0.25 * vec3(clusters, broad));
            float soft = footprint / CellWidth;
            float seen = smoothstep(0.85, 0.3, soft);

            sheet += 0.8 * seen * smoothstep(1.0, 0.8, weatherHere.g) * (smoothstep(0.0, 0.26 + soft, within) - 0.62) / 0.36;
            heaps = mix(heaps, 1.1 * seen * (0.38 - smoothstep(0.03, 0.36 + soft, within)) / 0.36 + 0.5 * streaks + 0.25 * clusters.r, open);

        }

        // Bases that run together fill more of the sky than the noise by itself would, so heaps start out from a little less.
        c.low = Probit(weatherHere.r) * mix(1.8, 2.15, c.cumuliform) + mix(sheet, heaps - 0.2, c.cumuliform);

        // Where all of the sky is taken already, more lift no longer makes cumulus tower as much higher.
        c.low -= 0.6 * max(c.low - 0.8, 0.0) * c.cumuliform;

    }

    // The deck keeps some of its texture where the sky is quite covered.
    c.deck = weatherHere.b > LeastCover ? Probit(min(weatherHere.b, 0.965)) * 1.2 + 0.6 * systems + 0.92 * streaks + 0.15 * clusters.r : NoCloud;
    c.rain = stormHere.g * smoothstep(-0.8, 0.9, c.deck);
    c.stormTop = TropopauseHeight(body.y);
    c.storm = StormAt(body, domain, footprint);

    // Storms keep to the thick of a system, and take up no more of the sky for it.
    float gathered = 0.8 * systems - 0.25;

    // Storms boil up in lobes. The noise they come from is stretched so wide that without these their outlines would run straight, along the grid it is stored on.
    c.storm += c.storm > NoCloud ? gathered + 0.35 * groups : 0.0;
    c.anvil = c.storm;

    if (StormsNear(body, stormHere.r)) {

        Origins aloft = OriginsAloft(body);
        float fibres = 0.7 * Drawn(aloft, 260000.0, footprint) + 0.7 * Drawn(aloft, 60000.0, footprint);

        c.anvil = AnvilAt(body, domain, ShearAt(body, below, aloft), c.storm, gathered, fibres, footprint);

    }

    // Rain falls from the towers, not from the anvils they spread.
    c.rain = max(c.rain, clamp(0.3 + 0.7 * c.storm, 0.0, 1.0));
    c.eye = 1e6;
    c.cirrus = weatherHere.a;

    ApplyCyclones(body, domain, footprint, c);

    // As the maps leave it to be worked out: cloud_maps.glsl.
    c.deckBase = DeckBase(c.base, c.rain);
    c.deckTop = DeckTop(c.deck, c.deckBase, TropopauseHeight(body.y));

    FindExtent(c);

    return c;

}
