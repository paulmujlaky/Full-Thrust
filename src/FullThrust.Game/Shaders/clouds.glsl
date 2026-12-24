// One description of every cloud, the same from the pad and from orbit: a column of air read from the weather maps, and the density at a height in it. Needs common.glsl.
// Every shape is a potential in standard deviations of the noise that makes it: cloud fills the air where it is above zero, so a column under a cover c is set -probit(c) below, and the share of sky filled comes out as c however coarse the noise is read.

// Metres over which each use of the noise repeats: single clouds, their billows, patches and clusters of clouds, and thunderstorms.
const float CloudTile = 13000.0;
const float BillowTile = 1900.0;
const float CrispTile = 430.0;
const float ClusterTile = 150000.0;
const float MesoTile = 61000.0;
const float StormTile = 430000.0;

const float CloudNoiseSize = 128.0;

// Mean and spread of the noise's channels.
const float ShapeMean = 0.670;
const float ShapeSpread = 0.0466;
const float CellMean = 0.478;
const float CellSpread = 0.119;

// Extinction per metre of dense cloud: 0.3 g of water a cubic metre in 8 micron droplets gives 0.056, and of ice crystals a tenth of a millimetre long.
const float WaterExtinction = 0.05;
const float IceExtinction = 0.012;

const float NoCloud = -8.0;

struct CloudColumn {

    // Potentials: low clouds, the layered deck, thunderstorms; and how cumuliform the low clouds are.
    float low;
    float deck;
    float storm;
    float cumuliform;

    // Metres above sea level.
    float base;
    float depth;
    float deckBase;
    float deckTop;
    float stormTop;

    // Metres outside a hurricane's eyewall at the sea, negative within the eye.
    float eye;

    float rain;
    float cirrus;

    // Shifts where the noise of single clouds is read, unevenly, so that it never lines up with its own repeats.
    vec2 shift;

    // The highest and lowest cloud can be.
    float top;
    float bottom;

};

struct CloudSample {

    float extinction;

    // Share of ice, and how deep in the cloud the point lies: 0 at its skin, 1 well inside, down to -3 in the air outside.
    float ice;
    float depth;

    // Rain, not cloud.
    float rain;

    // Optical depth of the whole layer of cloud here, from its top to its base.
    float thickness;

};

float Probit(float share) {

    float c = clamp(share, 0.0005, 0.9995);

    return log(c / (1.0 - c)) / 1.702;

}

// How much of the noise's spread is left in a mip, squared.
float SpreadKept(float lod) {

    float width = exp2(lod) / 18.0;

    return 1.0 / (1.0 + width * width);

}

float CloudLod(float footprint, float tile) {

    return max(log2(footprint * CloudNoiseSize / tile), 0.0);

}

// Each field adds two readings of the noise that are turned against each other and repeat over lengths with no common measure, so together they never repeat.
const mat3 Askew = mat3(0.36, 0.48, -0.8, -0.8, 0.6, 0.0, 0.48, 0.64, 0.6);
const float Second = 1.0 / 1.7320508;

// The smooth waves under the noise in standard deviations. Its first channel is these waves remapped by the cells in its second (cloud_noise.comp), which on a level sheet show as bubbles; this undoes the remap.
float Waves(vec2 noise) {

    return (noise.r * (2.0 - noise.g) + noise.g - 1.5) / 0.0591;

}

// Two shapes of the noise in standard deviations: r rounded heaps, g cells.
vec2 WideNoise(vec3 domain, float slide, float tile, float footprint) {

    vec3 p = domain * ((frame.cloudWeather.z + slide) / tile);
    vec2 sum = textureLod(cloudNoise, p, CloudLod(footprint, tile)).rg + textureLod(cloudNoise, Askew * p * Second + 0.37, CloudLod(footprint, tile / Second)).rg;

    return (sum - 2.0 * vec2(ShapeMean, CellMean)) / (1.4142 * vec2(ShapeSpread, CellSpread));

}

CloudColumn NoColumn() {

    return CloudColumn(NoCloud, NoCloud, NoCloud, 1.0, 1000.0, 500.0, 2000.0, 3000.0, 12000.0, 1e6, 0.0, 0.0, vec2(0.0), 0.0, 0.0);

}

CloudColumn MixColumn(CloudColumn a, CloudColumn b, float t) {

    return CloudColumn(
        mix(a.low, b.low, t), mix(a.deck, b.deck, t), mix(a.storm, b.storm, t), mix(a.cumuliform, b.cumuliform, t),
        mix(a.base, b.base, t), mix(a.depth, b.depth, t), mix(a.deckBase, b.deckBase, t), mix(a.deckTop, b.deckTop, t), mix(a.stormTop, b.stormTop, t),
        mix(a.eye, b.eye, t), mix(a.rain, b.rain, t), mix(a.cirrus, b.cirrus, t), mix(a.shift, b.shift, t), max(a.top, b.top), min(a.bottom, b.bottom));

}

// Height of the tropopause, which caps every storm: near 16 km at the equator, 9 at the poles.
float TropopauseHeight(vec3 body) {

    return mix(15800.0, 8800.0, smoothstep(0.2, 0.92, abs(body.y)));

}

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

// The highest the low clouds of a column may rise.
float LowTop(CloudColumn c) {

    return c.base + c.depth * mix(1.05, clamp((c.low + 2.8) / 1.7, 0.25, 2.2), c.cumuliform);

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
    vec3 wander = domain * (frame.cloudWeather.z * 2.0 * PI);

    // Winds draw patches of cloud out into streaks and curl them round each other.
    vec2 meso = textureLod(cloudNoise, domain * ((frame.cloudWeather.z + frame.cloudDrift.z) / MesoTile) + 0.19, max(CloudLod(footprint, MesoTile), 2.5)).rg;
    float patches = Waves(meso);

    c.shift = vec2(0.35 * sin(dot(wander, vec3(0.8, 0.5, -0.33) / 140000.0) + 1.7 * sin(dot(wander, vec3(-0.4, 0.7, 0.59) / 230000.0))), 0.0);
    // Bent gently: a sharper bend would press the noise into curtains, as it is the same at every height.
    c.shift += 0.1 * vec2(
        sin(dot(wander, vec3(0.6, -0.5, 0.62) / 31000.0) + 1.5 * sin(dot(wander, vec3(0.5, 0.77, -0.4) / 47000.0))),
        sin(dot(wander, vec3(-0.7, 0.3, 0.65) / 37000.0) + 1.5 * sin(dot(wander, vec3(0.64, -0.6, 0.48) / 53000.0))));
    c.base = stormHere.b * 1000.0;
    c.depth = max(stormHere.a * 1000.0, 120.0);

    // Cumulus gathers in clusters; a sheet breaks into closed cells tens of kilometres wide, bright in the middle and thin at the seams (Wood and Hartmann 2006).
    float clump = mix(0.75 * cell + 0.35 * cluster, 0.6 * cluster + 0.25 * cell, c.cumuliform);

    c.low = weatherHere.r > 0.01 ? Probit(weatherHere.r) * 1.25 + clump + 0.6 * patches : NoCloud;

    c.deck = weatherHere.b > 0.02 ? Probit(weatherHere.b) * 1.4 + 0.65 * cluster + 0.3 * cell + 0.5 * patches : NoCloud;
    c.rain = stormHere.g * smoothstep(-0.8, 0.9, c.deck);
    c.deckBase = c.base + mix(1500.0, 150.0, c.rain);
    c.stormTop = TropopauseHeight(body);
    c.deckTop = c.deckBase + (c.stormTop * 0.62 - c.deckBase) * smoothstep(-0.5, 3.0, c.deck) * 0.9 + 500.0;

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

    c.top = 0.0;
    c.top = c.low > -2.6 ? LowTop(c) : c.top;
    c.top = c.deck > -2.3 ? max(c.top, c.deckTop) : c.top;
    c.top = c.storm > -2.5 ? max(c.top, c.stormTop * 1.12) : c.top;

    // Rain reaches the ground; clear columns have no bottom to look for.
    c.bottom = c.top <= 0.0 ? 1e6 : c.rain > 0.02 ? -500.0 : min(c.base, c.deckBase) - 60.0;

    return c;

}

// The eyewall leans outward, ever further with height, like the seats of a stadium.
float EyeWall(CloudColumn c, float height, float z) {

    return (c.eye - height * (0.35 + 0.6 * height / c.stormTop)) / 3200.0 + 0.6 * z;

}

// Cloud at a height above sea level in a column; q is the point from the body's centre in the noise's frame, in metres. billows of zero leaves the finest shapes out.
CloudSample CloudAt(CloudColumn c, vec3 q, float height, float footprint, bool billows) {

    CloudSample s = CloudSample(0.0, 0.0, -1.0, 0.0, 0.0);

    if (height > c.top) {

        return s;

    }

    if (height < c.base) {

        if (c.rain <= 0.02 || height < -200.0) {

            return s;

        }

        // Shafts sway and break as they fall.
        vec3 fall = q * (1.0 / 9000.0) * (1.0 - 0.8 * (height + 600.0) / frame.cloudWeather.z);
        float streaks = (textureLod(cloudNoise, fall, CloudLod(footprint, 9000.0)).g - CellMean) / CellSpread;

        s.rain = c.rain * c.rain * clamp(0.65 + 0.4 * streaks, 0.0, 1.6) * smoothstep(-1200.0, 400.0, height);
        s.extinction = 0.0011 * s.rain;

        return s;

    }

    float lod = CloudLod(footprint, CloudTile);
    float kept = SpreadKept(lod);
    vec3 p = q * ((1.0 + frame.cloudDrift.x / frame.cloudWeather.z) / CloudTile) + c.shift.x * vec3(1.0, 0.6, -0.8) + c.shift.y * vec3(-0.5, 0.9, 0.3);
    vec4 shape = textureLod(cloudNoise, p, lod);
    vec4 second = textureLod(cloudNoise, Askew * p * Second + 0.37, max(lod - 0.79, 0.0));
    float z = (0.8 * (shape.r - ShapeMean) + 0.6 * (second.r - ShapeMean)) / ShapeSpread;
    float waves = 0.8 * Waves(shape.rg) + 0.6 * Waves(second.rg);
    float lumps = (shape.b - CellMean) / CellSpread;

    // Low clouds: heaps that narrow as they rise from a level base, or a sheet with a level top.
    float y = (height - c.base) / c.depth;
    float risen = smoothstep(0.05, 0.4, y);
    float heap = c.low + mix(waves, z + 0.25 * lumps, risen) - 1.7 * y;
    float sheet = c.low + 0.65 * waves - 56.0 * pow(max(y - 0.62, 0.0), 2.0);
    float low = mix(sheet, heap, c.cumuliform);

    // The layered deck thins towards its top and its base.
    float across = (height - c.deckBase) / max(c.deckTop - c.deckBase, 1.0);
    float middle = 2.0 * across - 1.0;
    float deck = across > 0.0 && across < 1.0 ? c.deck + 0.6 * waves - (2.8 + 1.1 * max(c.deck, 0.0)) * middle * middle * middle * middle : NoCloud;

    // Thunderstorms: towers off a level base that flare into an anvil where the stratosphere stops them, and burst through it above the strongest updraughts.
    float storm = NoCloud;
    float rise = (height - c.base) / max(c.stormTop - c.base, 1.0);

    if (c.storm > -2.5) {

        float anvil = smoothstep(0.66, 0.9, rise);
        float burst = 1.0 + 0.1 * clamp(c.storm - 0.6, 0.0, 1.0);

        // Anvils spread from towers; where there are none, noise alone must not make one.
        float spread = (0.38 * waves + 0.08 * lumps) * smoothstep(-2.3, -0.8, c.storm);

        storm = c.storm - 0.45 * rise * (1.0 - anvil) + 1.55 * anvil + mix(mix(0.6 * waves, 0.55 * z + 0.3 * lumps, smoothstep(0.02, 0.15, rise)), spread, anvil) - 26.0 * max(rise - burst + 0.03, 0.0);

        storm = min(storm, EyeWall(c, height, z));

    }

    deck = min(deck, EyeWall(c, height, z));

    float potential = max(low, max(deck, storm));
    float ice = storm >= max(low, deck) ? smoothstep(0.5, 0.78, rise) : 0.75 * smoothstep(0.35, 0.65, height / c.stormTop);

    s.ice = ice;
    s.depth = clamp(potential / 1.6, -3.0, 1.0);

    // What the mips have averaged away still fills its share of the air.
    float lost = sqrt(1.0 - kept);

    if (potential < -1.4 - 1.55 * lost) {

        return s;

    }

    float soft = mix(0.13, 0.6, ice);

    if (billows && potential < 1.7 && potential > -0.75) {

        float billowLod = CloudLod(footprint, BillowTile);
        // Ice falls out in smooth sheets, not billows.
        float shown = SpreadKept(billowLod) * smoothstep(5.0, 3.0, billowLod) * (1.0 - 0.7 * ice);

        if (shown > 0.02) {

            vec4 fine = textureLod(cloudNoise, q * ((1.0 + frame.cloudDrift.y / frame.cloudWeather.z) / BillowTile), billowLod);
            float billow = dot(fine.gba - CellMean, vec3(0.5, 0.32, 0.18)) / 0.075;
            float wisp = Waves(fine.rg);

            // Rising tops billow outward; bases, sheets and ice fray into wisps. So does cloud too thin to rise, where billows would show from below as a net of bright cracks.
            float grown = height - c.base;
            float heaped = smoothstep(60.0, 300.0, grown) * smoothstep(0.25, 0.95, c.low + waves) * c.cumuliform;
            float towering = smoothstep(300.0, 1200.0, grown) * smoothstep(0.25, 0.95, c.storm + 0.6 * waves) * (1.0 - ice);
            float puffed = storm > max(low, deck) ? towering : low >= deck ? heaped : 0.0;

            potential += shown * mix(0.34 * wisp, 0.3 * billow, puffed);

            float crispLod = CloudLod(footprint, CrispTile);
            float crisp = SpreadKept(crispLod) * smoothstep(5.0, 3.0, crispLod);

            if (crisp > 0.02 && abs(potential) < 0.7) {

                vec4 curls = textureLod(cloudNoise, q * ((1.0 + frame.cloudDrift.y / frame.cloudWeather.z) / CrispTile) + 0.21, crispLod);
                float curl = dot(curls.gba - CellMean, vec3(0.5, 0.32, 0.18)) / 0.075;

                potential += crisp * mix(0.24 * Waves(curls.rg), 0.13 * curl, puffed);
                soft *= mix(1.0, 0.55, crisp * (1.0 - ice));

            }

        }

    }

    float width = soft + 1.55 * lost;
    float filled = clamp((potential + width) / (2.0 * width), 0.0, 1.0);

    if (filled <= 0.0) {

        return s;

    }

    // Rising air condenses more water the higher it gets above its base.
    float extinction = mix(WaterExtinction * mix(0.45, 1.15, clamp(y * 1.3, 0.0, 1.0)), IceExtinction, ice);
    float thickness = storm >= max(low, deck) ? 3500.0 : max(deck > low ? 0.5 * (c.deckTop - c.deckBase) : 0.6 * c.depth, 200.0);
    float patchy = -log(1.0 - filled * (1.0 - exp(-min(extinction * thickness, 30.0)))) / thickness;

    s.extinction = mix(extinction * filled, min(patchy, extinction), smoothstep(0.0, 0.5, lost)) * smoothstep(-20.0, 70.0, height - c.base);
    // How far the noise stands above the edge of the cloud sets how thick it grows: thin at the rims and seams, deep in the middle.
    float lowThick = 0.7 * WaterExtinction * c.depth * 1.3 * (1.0 - exp(-max((c.low + mix(0.65 * waves, z + 0.25 * lumps, c.cumuliform)), 0.05) / 1.7));
    float deckThick = 0.7 * WaterExtinction * max(c.deckTop - c.deckBase, 0.0) * 1.1 * (1.0 - exp(-max((c.deck + 0.6 * waves), 0.05) / 1.5));
    float stormThick = 0.3 * IceExtinction * c.stormTop * (1.0 - exp(-max((c.storm + 1.55 + 0.45 * waves + 0.3 * lumps), 0.05) / 1.3));

    s.thickness = max(lowThick, max(deckThick, c.storm > -2.5 ? stormThick : 0.0));
    // Clouds too small to be told apart are each as deep as any other.
    s.depth = mix(s.depth, 0.6, smoothstep(0.0, 0.6, lost));

    return s;

}

// Fibres of ice drawn out by the high winds: optical depth of the cirrus where a ray crosses it.
float CirrusDepth(vec3 body, vec3 domain, float amount, float footprint) {

    if (amount <= 0.01) {

        return 0.0;

    }

    // High winds blow mostly along the parallels, so the noise is stretched east and west; it wraps in whole tiles.
    float latitude = asin(clamp(body.y, -1.0, 1.0));
    float longitude = atan(-body.z, body.x) / (2.0 * PI);
    float north = latitude * frame.cloudWeather.z;

    vec4 broad = textureLod(cloudNoise, domain * (frame.cloudWeather.z / 95000.0), CloudLod(footprint, 95000.0));
    float bend = Waves(broad.rg);

    vec3 fibres = vec3(longitude * 180.0, north / 34000.0 + 0.09 * bend, 0.37 + 0.05 * bend);
    vec3 threads = vec3(longitude * 640.0, north / 7000.0 + 0.3 * bend, 0.71 + 0.1 * bend);

    float fibre = Waves(textureLod(cloudNoise, fibres, CloudLod(footprint, 34000.0)).rg);
    float thread = Waves(textureLod(cloudNoise, threads, CloudLod(footprint, 7000.0)).rg);

    float veil = 0.55 * bend + 0.6 * fibre + 0.4 * thread + Probit(clamp(amount * 0.85, 0.0, 0.95)) * 1.1;

    return amount * 1.6 * smoothstep(-0.9, 2.2, veil) * smoothstep(1.0, 0.97, abs(body.y));

}
