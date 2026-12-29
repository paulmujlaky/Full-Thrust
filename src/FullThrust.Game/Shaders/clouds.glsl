// One description of every cloud, the same from the pad and from orbit: a column of air, and what fills it at each height. The columns come out of the maps in cloud_maps.glsl. Needs common.glsl.
// Every shape is a potential in standard deviations of the noise that makes it: cloud fills the air where it is above zero, so a column under a cover c is set -probit(c) below, and the share of sky filled comes out as c however coarse the noise is read.

// Metres over which each use of the noise repeats: single clouds, their billows, the lumps on those and the grain of the lumps, clusters and patches of clouds, thunderstorms, and whole fields of either.
const float CloudTile = 26000.0;
const float BillowTile = 3800.0;
const float CrispTile = 860.0;
const float GrainTile = 200.0;
const float ClusterTile = 150000.0;
const float MesoTile = 61000.0;
const float StormTile = 430000.0;
const float FieldTile = 1100000.0;

const float CloudNoiseSize = 128.0;

// Smooth waves, rounded heaps, lumps and torn fibres, from cloud_shapes.comp. Standard deviations the range of each spans.
layout(set = 0, binding = 41) uniform sampler3D cloudShapes;

const float ShapesRange = 8.0;

// Mean and spread of the noise's channels.
const float ShapeMean = 0.670;
const float ShapeSpread = 0.0466;
const float CellMean = 0.478;
const float CellSpread = 0.119;

// Extinction per metre of dense cloud: half a gram of water a cubic metre in 9 micron droplets gives 0.083, and of ice crystals a tenth of a millimetre long.
const float WaterExtinction = 0.085;
const float IceExtinction = 0.012;

const float NoCloud = -8.0;

// What a ray takes for its width, in halves of a texel of the resolved image.
const float RayWidth = 1.3;

// Potentials below which a layer is not worth looking for.
const float LeastLow = -2.6;
const float LeastDeck = -1.8;
const float LeastStorm = -2.5;

// The steepest the base of the clouds slopes across the ground.
const float BaseSlope = 0.05;

// By how much more the sides of thunderstorms fall away than their potential does on the maps.
const float TowerSteepness = 4.0;

// How much of a storm's strength still counts where the stratosphere stops it, and the highest that lets any rise, as a share of the height of the tropopause.
const float CapStrength = 1.6;
const float HighestStorm = 1.18;

// How much the noise of single clouds counts for in the layered deck. More of it, and from orbit the edges of a deck break up into beads.
const float DeckGrain = 0.3;

// Metres the level top of a deck nears as it thickens, however much more air rises: the rest goes into turrets. Were the whole top to follow the maps, decks would look like hills.
const float DeckLevel = 3100.0;

// Standard deviations of the heaps from where turrets begin to where they stand tallest, and the most a turret grows with each, as a share of that.
const vec2 TurretHeaps = vec2(-1.2, 3.0);
const float TurretSlope = 1.5 / 4.2;

// Share of the steepest climb turrets could add that rays allow for: found as NoiseRise was, for hardly any climb so fast for long.
const float TurretRise = 0.3;

// How much further billows stand out of turrets than out of other clouds, for the potential of a deck falls away steeply at its top.
const float TurretRelief = 1.5;

// Share of the depth of low clouds up to which their bases run together.
const float MergedUpTo = 0.6;

// The steepest a potential climbs along a ray, in standard deviations a metre, where it matters: found by sending rays through the noise, nearly none meets cloud sooner, with what the maps rise by across the ground. The lumps of the noise, which small clouds are made of, climb faster.
const float NoiseRise = 1.0 / 350.0;
const float LumpRise = 1.0 / 230.0;

struct CloudColumn {

    // Potentials: low clouds, the layered deck, thunderstorms and the anvils they spread; and how cumuliform the low clouds are.
    float low;
    float deck;
    float storm;
    float anvil;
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

    // The highest and lowest any cloud can be.
    float top;
    float bottom;

};

// The noise at a point that shapes the clouds there, in standard deviations.
struct CloudNoise {

    // Smooth waves, rounded heaps and the lumps upon them.
    float waves;
    float heaps;
    float lumps;

    // What of it is too fine to be seen, which still fills its share of the air.
    float lost;

};

// The deck where the heaps of the noise stand so high, in metres.
struct DeckForm {

    // Height of its middle, and how far it can reach from there down to its base and up to its top.
    float middle;
    float below;
    float above;

    // By how much the tallest turrets overtop the level between them.
    float turrets;

};

// How far within the outline of each layer a point lies, in standard deviations: x the low clouds, y the deck, z the storms.
struct CloudShape {

    vec3 potential;

    // The most it comes to at any height here.
    vec3 crest;

    // How the potential changes with every metre of height, and how steeply the noise in it may climb along a ray.
    vec3 steep;
    vec3 rise;

    // By how much outlines are smeared where the noise is too fine to be seen, and how much further within them the best of the heights that a ray stands for lies.
    vec3 width;
    vec3 smear;

    // Share of the water of dense cloud that each layer holds: sheets thin out towards their edges.
    vec3 body;

    // The deck here, and the share of what it loses towards its top that the tallest turret would still lose.
    DeckForm deck;
    float tallest;

    float ice;

    // Metres above sea level of the level base of whichever layer is here, and how far up and down one ray stands for.
    float bed;
    float blur;

};

// What clouds make of the air at a point.
struct Filling {

    // Share of it that they fill as densely as cloud can, on the whole of what a ray stands for.
    float share;

    // How far they go on above and below, in half widths of the ray: from 1 on all of it meets them there, at -1 none.
    vec2 reach;

};

struct CloudSample {

    // Standard deviations within the outline of the cloud, negative in the air outside.
    float inside;

    // Metres a ray may go on from here before it can meet cloud.
    float room;

    // What a straight ray meets a metre, on the whole, and the share of the air the cloud fills where it is too fine to be seen.
    float extinction;
    float filled;

    // How far the cloud goes on above and below, as in Filling.
    vec2 reach;

    // How far billows stand out of the cloud here, or are sunk between others.
    float relief;

    CloudNoise noise;
    CloudShape shape;

};

float Probit(float share) {

    float c = clamp(share, 0.0005, 0.9995);

    return log(c / (1.0 - c)) / 1.702;

}

// How much of the noise's spread is left in a mip, squared, where its shapes are so many texels wide.
float SpreadKept(float lod, float texels) {

    float width = exp2(lod) / texels;

    return 1.0 / (1.0 + width * width);

}

// The mip of the noise that shows no more than a footprint does. It rests on whole mips and passes quickly from each to the next, for a reading between two costs as much as one of both.
float CloudLod(float footprint, float tile) {

    float lod = max(log2(footprint * CloudNoiseSize / tile), 0.0);
    float whole = floor(lod);

    return whole + smoothstep(0.35, 0.65, lod - whole);

}

// The mip of the noise of single clouds. Shapes as small as a footprint would only sparkle.
float ShapesLod(float footprint) {

    // Seen from high above, where single clouds are hardly wider than a pixel, a mip finer would leave specks for edges.
    return CloudLod(mix(1.4, 2.8, frame.aerialPerspective.w) * footprint, CloudTile);

}

// Smooth waves, rounded heaps, lumps and torn fibres at a point given in tiles, in standard deviations.
vec4 ShapesOf(vec3 p, float lod) {

    return (textureLod(cloudShapes, p, lod) - 0.5) * ShapesRange;

}

// Standard deviations of that noise a footprint averages away, which still fill their share of the air.
float LostAt(float footprint) {

    // Measured against the finest mip, which up close loses nothing. What a footprint spans by itself still counts, as far as that mip's own texels would.
    float averaged = 1.55 * sqrt(max(1.0 - SpreadKept(ShapesLod(footprint), 9.0) / SpreadKept(0.0, 9.0), 0.0));

    return max(averaged, min(footprint / 350.0, 0.17));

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

// Smooth waves of every length from a fifth of a tile down, in standard deviations, at a point given in tiles.
float CrossedWaves(vec3 p, float tile, float footprint) {

    return 0.8 * Waves(textureLod(cloudNoise, p, CloudLod(footprint, tile)).rg) + 0.6 * Waves(textureLod(cloudNoise, Askew * p * Second + 0.37, CloudLod(footprint, tile / Second)).rg);

}

float WideWaves(vec3 domain, float slide, float tile, float footprint) {

    return CrossedWaves(domain * ((frame.cloudWeather.z + slide) / tile), tile, footprint);

}

CloudColumn NoColumn() {

    return CloudColumn(NoCloud, NoCloud, NoCloud, NoCloud, 1.0, 1000.0, 500.0, 2000.0, 3000.0, 12000.0, 1e6, 0.0, 0.0, 0.0, 1e6);

}

// Sine of the latitude on the turning body of a direction in render-local axes.
float SineLatitude(vec3 up) {

    vec4 q = frame.cloudRotation;

    return dot(up, vec3(2.0 * (q.x * q.y + q.w * q.z), 1.0 - 2.0 * (q.x * q.x + q.z * q.z), 2.0 * (q.y * q.z - q.w * q.x)));

}

// Height of the tropopause, which caps every storm: near 16 km at the equator, 9 at the poles.
float TropopauseHeight(float sineLatitude) {

    return mix(15800.0, 8800.0, smoothstep(0.2, 0.92, abs(sineLatitude)));

}

// The highest the low clouds of a column may rise.
float LowTop(CloudColumn c) {

    return c.base + c.depth * mix(1.05, clamp((c.low + 2.8) / 1.7, 0.25, 2.2), c.cumuliform);

}

float DeckBase(float base, float rain) {

    return base + mix(1500.0, 150.0, rain);

}

float DeckTop(float deck, float deckBase, float tropopause) {

    return deckBase + (tropopause * 0.62 - deckBase) * smoothstep(-0.5, 3.0, deck) * 0.9 + 500.0;

}

// Between which heights a column holds anything at all.
void FindExtent(inout CloudColumn c) {

    c.top = c.low > LeastLow ? LowTop(c) : 0.0;
    c.top = c.deck > LeastDeck ? max(c.top, c.deckTop) : c.top;
    c.top = max(c.storm, c.anvil) > LeastStorm ? max(c.top, HighestStorm * c.stormTop) : c.top;

    // Rain reaches the ground; clear columns have no bottom to look for.
    c.bottom = c.top <= 0.0 ? 1e5 : c.rain > 0.02 ? -500.0 : min(c.base, c.deckBase) - 60.0;

}

// The eyewall leans outward, ever further with height, like the seats of a stadium.
float EyeWall(CloudColumn c, float height, float z) {

    return (c.eye - height * (0.35 + 0.6 * height / c.stormTop)) / 3200.0 + 0.25 * z;

}

// Metres along a ray until it stands some way higher, over ground that curves away beneath it.
float RiseTo(float gap, float climb) {

    float root = sqrt(climb * climb + 2.0 * gap / frame.cloudWeather.z);

    return climb > 0.0 ? 2.0 * gap / (climb + root) : (root - climb) * frame.cloudWeather.z;

}

// Metres along a ray until it stands some way lower, or a very long way when the ground curves away first.
float FallTo(float gap, float climb) {

    float squared = climb * climb - 2.0 * gap / frame.cloudWeather.z;

    return climb < 0.0 && squared > 0.0 ? 2.0 * gap / (sqrt(squared) - climb) : 1e7;

}

// Metres along a ray before a potential that lies a gap below the outline of a cloud can come up to it, where it changes by steep with every metre of height. Where the layer thins away from its middle the nearer slope is the gentler, so a step this long never passes through the outline.
float RoomTo(float gap, float rise, float steep, float climb) {

    return max(gap, 0.0) / max(rise + steep * climb, 0.2 * rise);

}

// How much of the way low clouds have come from scattered puffs to great heaps.
float GrownLarge(CloudColumn c) {

    return smoothstep(-0.9, 0.5, c.low);

}

// How far the bases of heaps run together, in standard deviations at their foot: where they stand thick what rises between them clouds over as well, and only their tops part. Without this a field of cumulus looks from orbit like foam, full of holes.
float MergedAt(CloudColumn c) {

    return 0.9 * smoothstep(0.0, 1.2, c.low);

}

// Metres up and down that one ray stands for: half a texel where it runs level, for far off a layer of cloud seen edge on is thinner than that and would break up into dots. Steep rays pass through any layer whole.
float BlurOf(float footprint, float climb) {

    return footprint / RayWidth * smoothstep(0.3, 0.05, abs(climb));

}

// Metres along a ray that stays below the base of the low clouds, whether this column has any or only the next one, where it may lie lower.
float RoomBelow(CloudColumn c, float height, float climb) {

    float gap = c.base - 25.0 - height;

    return gap > 0.0 ? RiseTo(gap, climb + BaseSlope) : 0.0;

}

// Share of the water of dense cloud in a sheet, by how far within its outline the whole of it lies.
float SheetBody(float least, float full, float potential) {

    return mix(least, 1.0, smoothstep(0.0, full, potential));

}

// Extinction per metre in the thick of a cloud at a height, which turns to ice towards the tropopause.
float DenseExtinction(float height, float tropopause) {

    return mix(0.8 * WaterExtinction, IceExtinction, 0.75 * smoothstep(0.35, 0.65, height / tropopause));

}

// Metres by which the noise of single clouds is read aside and higher up or lower down, in long gentle swells. Where the ground runs level with the faces of the tile, copies of it would otherwise lie side by side, and from orbit clouds stand in rows.
vec3 SwellAt(vec3 q) {

    float lift = dot(sin(q * vec3(3.3e-5, 2.9e-5, 2.5e-5)), vec3(8000.0));

    return q * (lift / frame.cloudWeather.z) + 2600.0 * sin(q.yzx * 6.7e-5);

}

// q is the point from the body's centre in the noise's frame, in metres.
CloudNoise NoiseAt(vec3 q, float footprint) {

    CloudNoise n;

    vec3 p = (q * (1.0 + frame.cloudDrift.x / frame.cloudWeather.z) + SwellAt(q)) / CloudTile;
    vec3 shapes = ShapesOf(p, ShapesLod(footprint)).rgb;

    n.waves = shapes.r;
    n.heaps = shapes.g;
    n.lumps = shapes.b;
    n.lost = LostAt(footprint);

    return n;

}

// How much a deck loses from its middle to its top or its base.
float DeckHold(CloudColumn c) {

    return 2.8 + 1.1 * max(c.deck, 0.0);

}

// Real decks end level where warmer air caps them, and only their strongest updraughts break through, in turrets.
DeckForm DeckAt(CloudColumn c, float heaps) {

    float grown = max(c.deckTop - c.deckBase - 500.0, 0.0);
    float level = 500.0 + grown / (1.0 + grown / DeckLevel);
    float turrets = max(c.deckTop - c.deckBase - level, 0.0);

    return DeckForm(c.deckBase + 0.5 * level, 0.5 * level, 0.5 * level + turrets * smoothstep(TurretHeaps.x, TurretHeaps.y, heaps), turrets);

}

// The height at which the stratosphere stops a storm, in shares of the way from its base to the tropopause: the strongest updraughts burst through that.
float StormCap(CloudColumn c) {

    return 0.97 + 0.1 * clamp(c.storm - 0.6, 0.0, 1.0);

}

// Clouds of a column at a height above sea level, blurred over some way up and down.
CloudShape ShapeAt(CloudColumn c, CloudNoise n, float height, float blur) {

    CloudShape s;

    // Low clouds: heaps that narrow as they rise, or a sheet with a level top, both off a level base. Where little rises, what does is small.
    float y = (height - c.base) / c.depth;
    float over = max(y - 0.62, 0.0);
    float large = GrownLarge(c);

    // So high up that only the rarest lumps would reach there, cloud gives out sooner, or bits of it would hang in the air above the rest.
    float stray = max(1.7 * y - c.low - 1.9, 0.0) * smoothstep(0.0, 0.3, y);
    float merged = MergedAt(c);
    float heap = c.low + merged * max(1.0 - y / MergedUpTo, 0.0) + mix(n.lumps, mix(n.waves, n.heaps, smoothstep(0.05, 0.4, y)), large) - 1.7 * y - 1.5 * stray;
    float sheet = c.low + 0.65 * n.waves - 56.0 * over * over;

    float tapering = (stray > 0.0 ? 4.25 : 1.7) + (y < MergedUpTo ? merged / MergedUpTo : 0.0);

    s.potential.x = mix(sheet, heap, c.cumuliform);
    s.crest.x = c.low + mix(0.65 * n.waves, merged + mix(n.lumps, max(n.waves, n.heaps), large), c.cumuliform);
    s.steep.x = -mix(112.0 * over, tapering, c.cumuliform) / c.depth;

    // A ray on its way down meets bases that run together sooner than the slope of the tops would have it.
    s.rise = vec3(mix(NoiseRise, mix(LumpRise, NoiseRise, large) + merged / (MergedUpTo * c.depth), c.cumuliform), NoiseRise, NoiseRise);
    s.body.x = mix(SheetBody(0.2, 2.6, c.low + 0.65 * n.waves), 1.0, c.cumuliform);

    float lower = max(over - blur / c.depth, 0.0);

    s.smear.x = mix(56.0 * (over * over - lower * lower), tapering * clamp(y, 0.0, blur / c.depth), c.cumuliform);

    // The layered deck thins towards its top and its base.
    s.deck = DeckAt(c, n.heaps);

    float upper = height > s.deck.middle ? 1.0 : 0.0;
    float extent = mix(s.deck.below, s.deck.above, upper);
    float middle = (height - s.deck.middle) / extent;
    float hold = DeckHold(c);

    float inner = max(abs(middle) - blur / extent, 0.0);
    float edge = hold * middle * middle * middle * middle;

    s.crest.y = c.deck + DeckGrain * n.waves;
    s.potential.y = s.crest.y - edge;
    s.smear.y = edge - hold * inner * inner * inner * inner;
    s.steep.y = -4.0 * hold * middle * middle * middle / extent;
    s.body.y = SheetBody(0.05, 3.2, s.crest.y);

    // Turrets lift the top along with the heaps, the more so the further up.
    float swing = upper * 4.0 * TurretSlope * s.deck.turrets / extent;
    float taller = extent / mix(extent, s.deck.below + s.deck.turrets, upper);

    s.rise.y *= 1.0 + TurretRise * swing * edge;
    s.tallest = taller * taller * taller * taller;

    // Thunderstorms: towers off a level base that flare into an anvil where the stratosphere stops them, and burst through it above the strongest updraughts.
    float full = max(c.stormTop - c.base, 1.0);
    float rise = (height - c.base) / full;
    float spreading = smoothstep(0.66, 0.9, rise);

    s.potential.z = NoCloud;
    s.crest.z = NoCloud;
    s.steep.z = 0.0;
    s.smear.z = 0.0;
    s.body.z = 1.0;

    if (max(c.storm, c.anvil) > LeastStorm) {

        float cap = StormCap(c);
        float capped = max(rise - cap, 0.0);

        // Towers stand on what lies below them, so the noise only shapes their sides: were it to count for more, bits of cloud would hang about them.
        float tower = TowerSteepness * (c.storm - 0.45 * rise) + mix(0.6 * n.waves, 0.4 * n.heaps + 0.15 * n.lumps, smoothstep(0.02, 0.15, rise));

        // Anvils spread from towers; where there are none, noise alone must not make one. Their edges are torn, but the thick of them lies smooth.
        float anvil = c.anvil + 1.55 + (0.38 * n.waves + 0.08 * n.lumps) * smoothstep(-2.3, -0.8, c.anvil) * mix(1.0, 0.25, smoothstep(0.6, 2.4, c.anvil + 1.55));

        // Even the strongest ends in the air that is searched for it, or its top would be cut off flat and lie in the shade of what is missing.
        s.potential.z = min(min(mix(tower, anvil, spreading) - 26.0 * capped, CapStrength + 26.0 * (cap - rise)), EyeWall(c, height, n.heaps));
        s.crest.z = max(TowerSteepness * c.storm + max(0.6 * n.waves, 0.4 * n.heaps + 0.15 * n.lumps), anvil);
        s.steep.z = (6.0 * spreading * (1.0 - spreading) - (capped > 0.0 ? 26.0 : 0.0)) / full;
        s.smear.z = 6.0 * spreading * (1.0 - spreading) * blur / full + 26.0 * min(capped, blur / full);
        s.body.z = mix(1.0, SheetBody(0.12, 1.6, anvil), spreading);

    }

    s.potential.y = c.eye < 1e5 ? min(s.potential.y, EyeWall(c, height, n.heaps)) : s.potential.y;

    bool towers = s.potential.z >= max(s.potential.x, s.potential.y);

    s.ice = towers ? smoothstep(0.5, 0.78, rise) : 0.75 * smoothstep(0.35, 0.65, height / c.stormTop);

    // Rising air clouds over at one height, so whatever lies above, the base is level.
    s.bed = !towers && s.potential.y > s.potential.x ? c.deckBase : c.base;

    // Each layer loses as much to the mips as the noise counts for in it.
    s.width = mix(0.13, 0.6, s.ice) + n.lost * vec3(mix(0.65, mix(1.7, 1.0, large), c.cumuliform), DeckGrain + min(swing * min(edge, max(s.crest.y, 0.0)), 1.2), mix(0.6, 0.35, spreading));
    s.blur = blur;

    return s;

}

// What a shape fills; grown is how far billows push its outline out. Where a ray only grazes a layer, no more of it is filled than lies between the layer's top and its base.
Filling FillingOf(CloudColumn c, CloudShape s, float grown, float height) {

    vec3 share = s.body * smoothstep(vec3(0.0), 2.0 * s.width, min(s.potential + s.smear, s.crest) + grown + s.width);

    Filling filling;

    filling.reach = vec2(1.0);

    if (s.blur > 0.0) {

        // Where each layer ends goes by how it falls away with height, and so does how many metres a standard deviation more would raise that by.
        float brim = max(sqrt(max(s.crest.x + s.width.x, 0.0) / 56.0), 0.03);
        float sheet = c.depth * (0.62 + brim) + c.base - height;
        float heap = 1.0 / max(-s.steep.x, 0.5 / c.depth);

        float held = max(s.crest.y + s.width.y, 0.05);
        float kept = sqrt(sqrt(held / DeckHold(c)));
        float middle = height - s.deck.middle;

        float full = max(c.stormTop - c.base, 1.0);
        float cap = max(StormCap(c) * full + c.base - height, 0.0);

        vec3 lift = vec3(mix(c.depth / (112.0 * brim), heap, c.cumuliform), 0.25 * s.deck.above * kept / held, full / 26.0);
        vec3 above = vec3(mix(sheet, (s.potential.x + s.width.x) * heap, c.cumuliform), s.deck.above * kept - middle, cap + (min(s.potential.z, CapStrength) + s.width.z) * lift.z) + grown * lift;
        vec3 beneath = vec3(height - c.base, s.deck.below * kept + middle, height - c.base);

        above /= s.blur;
        beneath /= s.blur;
        share *= clamp(0.5 * (clamp(above, -1.0, 1.0) + clamp(beneath, -1.0, 1.0)), 0.0, 1.0);
        filling.reach = share.z >= max(share.x, share.y) ? vec2(above.z, beneath.z) : share.y > share.x ? vec2(above.y, beneath.y) : vec2(above.x, beneath.x);

    }

    filling.share = max(share.x, max(share.y, share.z)) * smoothstep(-20.0, 35.0, height + s.blur - s.bed);

    return filling;

}

// How much of finer shapes still shows in a mip.
float FinerShown(float lod) {

    return SpreadKept(lod, 9.0) * smoothstep(4.0, 2.0, lod);

}

float BillowsShown(float footprint) {

    return FinerShown(CloudLod(footprint, BillowTile));

}

// Metres along a ray before anything within a width of it can meet the cloud of a shape; shown is how much of the billows shows.
float RoomFor(CloudShape s, float shown, float climb, float width) {

    // How far beyond the outline finer shapes may reach.
    vec3 fringe = s.width + 0.17 + 0.5 * shown * vec3(1.0, TurretRelief, 1.0);
    vec3 gap = -s.potential - s.smear - fringe - width * (s.rise + abs(s.steep));

    // Where a layer is nowhere thick enough, it has to thicken first.
    vec3 lack = max(-s.crest - fringe - width * s.rise, 0.0) / vec3(s.rise.x, NoiseRise, s.rise.z);

    // However fast turrets rise, none outgrows the tallest.
    float steep = s.tallest * s.steep.y;
    float over = s.tallest * (s.crest.y - s.potential.y) - s.crest.y - s.smear.y - fringe.y - width * (NoiseRise + abs(steep));

    lack.y = max(lack.y, RoomTo(over, NoiseRise, steep, climb));

    float room = min(max(RoomTo(gap.x, s.rise.x, s.steep.x, climb), lack.x), max(RoomTo(gap.y, s.rise.y, s.steep.y, climb), lack.y));

    return s.potential.z > NoCloud ? min(room, max(RoomTo(gap.z, s.rise.z, s.steep.z, climb), lack.z)) : room;

}

// How the outline of a shape falls away with height.
float SteepestOf(CloudShape s) {

    return s.potential.z >= max(s.potential.x, s.potential.y) ? s.steep.z : s.potential.y > s.potential.x ? s.steep.y : s.steep.x;

}

// Cloud at a height above sea level in a column, over blur metres up and down; climb is how steeply the ray through it rises. billows of false leaves the finest shapes out.
CloudSample CloudAt(CloudColumn c, vec3 q, float height, float blur, float climb, float footprint, bool billows) {

    CloudSample s;

    s.noise = NoiseAt(q, footprint);
    s.shape = ShapeAt(c, s.noise, height, blur);
    s.relief = 0.0;

    float low = s.shape.potential.x;
    float deck = s.shape.potential.y;
    float storm = s.shape.potential.z;
    float ice = s.shape.ice;
    float potential = max(low, max(deck, storm));

    float shown = billows ? BillowsShown(footprint) : 0.0;
    float room = RoomFor(s.shape, shown, climb, 0.0);

    // Finer shapes matter only near the outline. They come from the volume of the whole ones: the noise shared with the ground has so few cells to a tile that some of its layers are denser than others, and would lie in stripes along every circle of latitude.
    float near = smoothstep(-1.1, -0.6, potential) * (1.0 - smoothstep(1.4, 1.9, potential));

    if (shown > 0.02 && near > 0.0) {

        vec3 finer = q * (1.0 + frame.cloudDrift.y / frame.cloudWeather.z);
        vec4 fine = ShapesOf(finer / BillowTile, CloudLod(footprint, BillowTile));

        // Rising tops billow outward; bases, sheets and ice fray into wisps. So does cloud too thin to rise, where billows would show from below as a net of bright cracks.
        float grown = height - c.base;
        float lifted = smoothstep(60.0, 300.0, grown);
        float upper = smoothstep(0.1, 0.6, (height - s.shape.deck.middle) / s.shape.deck.above);
        float heaped = lifted * smoothstep(0.25, 0.95, c.low + mix(s.noise.lumps, s.noise.heaps, GrownLarge(c))) * c.cumuliform;
        float towering = smoothstep(300.0, 1200.0, grown) * smoothstep(0.25, 0.95, c.storm + 0.6 * s.noise.waves) * (1.0 - ice);
        float turreted = upper * smoothstep(200.0, 1200.0, s.shape.deck.turrets) * (1.0 - ice);
        bool decked = deck > low && deck >= storm;
        float puffed = decked ? turreted : low >= storm ? heaped : towering;

        // What neither billows nor is torn: the tops of sheets, away from their thin rims.
        float calm = (decked ? upper : lifted) * smoothstep(0.5, 1.5, max(s.shape.crest.x, max(s.shape.crest.y, s.shape.crest.z)));
        vec4 kinds = vec4(calm * (1.0 - puffed), puffed, puffed, (1.0 - calm) * (1.0 - puffed));

        // Ice falls out in smooth sheets, not billows.
        float amount = shown * near * (1.0 - 0.7 * ice) * (decked ? mix(1.0, TurretRelief, turreted) : 1.0);

        s.relief = amount * dot(fine, vec4(0.34, 0.25, 0.25, 0.34) * kinds);

        float crispLod = CloudLod(footprint, CrispTile);
        float crisp = FinerShown(crispLod);

        // Lumps upon the billows, which only matter where the outline is near.
        if (crisp > 0.02 && potential + s.relief + max(s.shape.width.x, max(s.shape.width.y, s.shape.width.z)) > -0.6) {

            vec4 curls = ShapesOf(finer / CrispTile + 0.21, crispLod);

            s.relief += crisp * near * dot(curls, vec4(0.24, 0.06, 0.15, 0.24) * kinds);
            s.shape.width *= mix(1.0, 0.55, crisp * (1.0 - ice));

            float grainLod = CloudLod(footprint, GrainTile);
            float grain = FinerShown(grainLod);

            // Without a grain clouds close by would look like wax.
            if (grain > 0.02) {

                vec4 grains = ShapesOf(finer / GrainTile + 0.43, grainLod);

                s.relief += grain * near * dot(grains, vec4(0.07, 0.03, 0.05, 0.07) * kinds);
                s.shape.width *= mix(1.0, 0.75, grain * (1.0 - ice));

            }

        }

    }

    vec3 within = min(s.shape.potential + s.shape.smear, s.shape.crest) + s.relief + s.shape.width;

    s.inside = min(max(within.x, max(within.y, within.z)), (height - s.shape.bed + 20.0 + s.shape.blur) / 40.0);

    s.room = max(room, RoomBelow(c, height + s.shape.blur, climb));
    s.extinction = 0.0;
    s.filled = 0.0;
    s.reach = vec2(-1.0);

    if (s.inside <= 0.0) {

        return s;

    }

    Filling filling = FillingOf(c, s.shape, s.relief, height);

    s.filled = filling.share;
    s.reach = filling.reach;

    // Rising air condenses more water the higher it gets above its base.
    float extinction = mix(WaterExtinction * mix(0.45, 1.15, clamp((height - c.base) / c.depth * 1.3, 0.0, 1.0)), IceExtinction, ice);

    // Cloud in patches too small to tell apart lets more light by than the same water spread evenly.
    float across = storm >= max(low, deck) ? 3500.0 : max(deck > low ? 0.5 * (s.shape.deck.below + s.shape.deck.above) : 0.6 * c.depth, 200.0);
    float patchy = -log(1.0 - s.filled * (1.0 - exp(-min(extinction * across, 30.0)))) / across;

    s.extinction = mix(extinction * s.filled, min(patchy, extinction), smoothstep(0.0, 0.8, s.noise.lost));

    return s;

}

// Optical depth of the cloud above a point and below it, taking the noise found there to hold all the way up and down. What is too fine to be seen is met from above by its tops, so it counts only for what lies below.
vec2 CloudAround(CloudColumn c, CloudNoise n, float height) {

    vec2 finer = vec2(0.0, n.lost);
    vec2 heap = c.low + mix(n.lumps, n.heaps, GrownLarge(c)) + finer;
    float merged = MergedAt(c);

    heap = max(max(heap / 1.7, min((heap + merged) / (1.7 + merged / MergedUpTo), MergedUpTo)), 0.0);

    vec2 sheet = max(c.low + 0.65 * (n.waves + finer), 0.0);
    vec2 roof = c.base + c.depth * mix(0.62 * smoothstep(0.0, 0.4, sheet) + sqrt(sheet / 56.0), heap, c.cumuliform);

    vec2 around = 0.8 * WaterExtinction * mix(SheetBody(0.2, 2.6, c.low + 0.65 * n.waves), 1.0, c.cumuliform) * max(vec2(roof.x - max(height, c.base), min(height, roof.y) - c.base), 0.0);

    DeckForm deck = DeckAt(c, n.heaps);
    vec2 kept = pow(clamp((c.deck + DeckGrain * (n.waves + finer)) / DeckHold(c), 0.0, 1.0), vec2(0.25));
    vec2 top = deck.middle + kept * vec2(deck.above, DeckAt(c, n.heaps + n.lost).above);
    vec2 bottom = deck.middle - kept * deck.below;

    around += DenseExtinction(deck.middle, c.stormTop) * SheetBody(0.05, 3.2, c.deck + DeckGrain * n.waves) * max(vec2(top.x - max(height, bottom.x), min(height, top.y) - bottom.y), 0.0);

    if (max(c.storm, c.anvil) > LeastStorm) {

        float tower = smoothstep(-0.2, 0.4, TowerSteepness * (c.storm - 0.15) + 0.4 * (n.heaps + n.lost));
        float anvil = smoothstep(-0.2, 0.4, c.anvil + 1.55 + 0.38 * n.waves);
        float bed = mix(mix(c.base, c.stormTop, 0.78), c.base, tower);

        around += anvil * mix(SheetBody(0.12, 1.6, c.anvil + 1.55 + 0.38 * n.waves), 1.0, tower) * DenseExtinction(height, c.stormTop) * max(vec2(c.stormTop - max(height, bed), min(height, c.stormTop) - bed), 0.0);

    }

    return around;

}

// Extinction of the rain below a column's cloud, whose shafts sway and break as they fall.
float RainAt(CloudColumn c, vec3 q, float height, float footprint) {

    if (c.rain <= 0.02 || height > c.base || height < -200.0) {

        return 0.0;

    }

    vec3 fall = q * (1.0 / 9000.0) * (1.0 - 0.8 * (height + 600.0) / frame.cloudWeather.z);
    float streaks = (textureLod(cloudNoise, fall, CloudLod(footprint, 9000.0)).g - CellMean) / CellSpread;

    return 0.0011 * c.rain * c.rain * clamp(0.65 + 0.4 * streaks, 0.0, 1.6) * smoothstep(-1200.0, 400.0, height);

}
