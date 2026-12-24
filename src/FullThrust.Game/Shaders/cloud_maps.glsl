// Columns of cloud worked out once and read many times over: maps round the eye, each twice as wide as the one before, and a coarser globe for all that lies further off. The maps lie along a face of a cube fixed in the noise clouds are cut from, so their texels float along with the clouds, and nothing crawls as the eye moves or the wind blows. Needs clouds.glsl.

// Mirrors Rendering/Clouds/CloudColumns.cs: maps, the sheets each is made of, and texels across one.
const int ColumnMaps = 5;
const int ColumnSheets = 4;
const float ColumnTexels = 512.0;

// Metres between texels of the finest map.
const float ColumnSpacing = 1000.0;

// Share of a map's width to either side of the eye that is always up to date. Past it, texels wait to be moved round to the other side.
const float MapReach = 0.42;

// Each of these spans so many texels of a column map, and holds for as many again on every side.
const int BoundsSpan = 8;

// Sheets of each map: low clouds (potential, base, depth, how cumuliform), the deck (potential, base, top, rain), storms (potentials of towers and anvils, top, eye), and cirrus with the extent of all. Heights and lengths in km.
layout(set = 0, binding = 32) uniform sampler2DArray cloudColumns;

// The highest and lowest any cloud round here can be, the highest low cloud and the strongest storm.
layout(set = 0, binding = 33) uniform sampler2DArray cloudBounds;

// Potentials of low clouds, deck and storms, with cirrus; then base and depth of the low clouds, how cumuliform they are, and rain.
layout(set = 0, binding = 34) uniform samplerCube cloudGlobe;
layout(set = 0, binding = 35) uniform samplerCube cloudGlobeShape;

const int LowLayer = 1;
const int DeckLayer = 2;
const int StormLayer = 4;
const int AllLayers = 7;

// Where to read a column.
struct ColumnSpot {

    // Direction from the body's centre in render-local axes, and metres along the cube's face.
    vec3 up;
    vec2 place;

    // The map to read, and the share to take from the next one, where the globe follows the last.
    int map;
    float coarser;

    // Metres of map for each of ground, at most.
    float stretch;

};

vec2 GridEye() {

    return vec2(frame.cloudGridEast.w, frame.cloudGridNorth.w);

}

vec3 GridAxes(vec3 v) {

    return vec3(dot(v, frame.cloudGridEast.xyz), dot(v, frame.cloudGridNorth.xyz), dot(v, frame.cloudGridUp.xyz));

}

// Metres along the face to the point under one given in the grid's axes from the body's centre, by angle rather than along the flat, so that texels cover much the same ground from the middle of a face to its corners.
vec2 GridPlace(vec3 g) {

    return atan(g.xy / max(g.z, 1.0)) * frame.cloudWeather.z;

}

// The direction from the body's centre, in render-local axes, over a place on the grid.
vec3 GridDirection(vec2 place) {

    vec2 across = tan(clamp(place / frame.cloudWeather.z, -1.5, 1.5));

    return normalize(frame.cloudGridUp.xyz + frame.cloudGridEast.xyz * across.x + frame.cloudGridNorth.xyz * across.y);

}

// The place of a texel of a map that repeats across the grid, in the repeat that lies nearest the eye.
vec2 GridTexelPlace(ivec2 texel, float texels, float spacing) {

    vec2 uv = (vec2(texel) + 0.5) / texels;
    float width = texels * spacing;

    return (uv + floor(GridEye() / width - uv + 0.5)) * width;

}

ColumnSpot SpotAt(vec3 p, float footprint) {

    ColumnSpot spot;

    vec3 g = GridAxes(p);

    spot.up = p / length(p);
    spot.place = GridPlace(g);
    spot.stretch = length(g) / sqrt(max(g.z * g.z + min(g.x * g.x, g.y * g.y), 1.0));

    // As fine as shows, or as reaches that far.
    vec2 away = abs(spot.place - GridEye());
    float level = log2(max(max(2.0 * max(away.x, away.y) / (MapReach * ColumnTexels), footprint) / ColumnSpacing, 1.0));

    level = min(level, float(ColumnMaps));
    spot.map = int(level);
    spot.coarser = smoothstep(0.7, 1.0, level - float(spot.map));

    return spot;

}

// Metres between the columns read at a spot.
float SpacingAt(ColumnSpot spot) {

    return ColumnSpacing * exp2(float(spot.map));

}

CloudColumn MapColumn(ColumnSpot spot, int map, int layers) {

    CloudColumn c = NoColumn();
    vec2 uv = spot.place / (ColumnTexels * ColumnSpacing * exp2(float(map)));
    float sheet = float(map * ColumnSheets);

    if ((layers & LowLayer) != 0) {

        vec4 low = textureLod(cloudColumns, vec3(uv, sheet), 0.0);

        c.low = low.x;
        c.base = low.y * 1000.0;
        c.depth = low.z * 1000.0;
        c.cumuliform = low.w;

    }

    if ((layers & DeckLayer) != 0) {

        vec4 deck = textureLod(cloudColumns, vec3(uv, sheet + 1.0), 0.0);

        c.deck = deck.x;
        c.deckBase = deck.y * 1000.0;
        c.deckTop = deck.z * 1000.0;
        c.rain = deck.w;

    }

    if ((layers & StormLayer) != 0) {

        vec4 storm = textureLod(cloudColumns, vec3(uv, sheet + 2.0), 0.0);

        c.storm = storm.x;
        c.anvil = storm.y;
        c.stormTop = storm.z * 1000.0;
        c.eye = storm.w * 1000.0;

    } else {

        c.stormTop = TropopauseHeight(SineLatitude(spot.up));

    }

    return c;

}

CloudColumn GlobeColumn(vec3 up) {

    vec3 domain = QuaternionRotate(frame.cloudDomain, up);
    vec4 cover = textureLod(cloudGlobe, domain, 0.0);
    vec4 shape = textureLod(cloudGlobeShape, domain, 0.0);

    CloudColumn c = NoColumn();

    c.low = cover.x;
    c.deck = cover.y;
    c.storm = cover.z;
    c.anvil = cover.z;
    c.cirrus = cover.w;
    c.base = shape.x * 1000.0;
    c.depth = shape.y * 1000.0;
    c.cumuliform = shape.z;
    c.rain = shape.w;
    c.stormTop = TropopauseHeight(SineLatitude(up));
    c.deckBase = DeckBase(c.base, c.rain);
    c.deckTop = DeckTop(c.deck, c.deckBase, c.stormTop);

    return c;

}

CloudColumn MixColumn(CloudColumn a, CloudColumn b, float t) {

    CloudColumn c;

    c.low = mix(a.low, b.low, t);
    c.deck = mix(a.deck, b.deck, t);
    c.storm = mix(a.storm, b.storm, t);
    c.anvil = mix(a.anvil, b.anvil, t);
    c.cumuliform = mix(a.cumuliform, b.cumuliform, t);
    c.base = mix(a.base, b.base, t);
    c.depth = mix(a.depth, b.depth, t);
    c.deckBase = mix(a.deckBase, b.deckBase, t);
    c.deckTop = mix(a.deckTop, b.deckTop, t);
    c.stormTop = mix(a.stormTop, b.stormTop, t);
    c.eye = mix(a.eye, b.eye, t);
    c.rain = mix(a.rain, b.rain, t);
    c.cirrus = mix(a.cirrus, b.cirrus, t);
    c.top = max(a.top, b.top);
    c.bottom = min(a.bottom, b.bottom);
    c.lowTop = max(a.lowTop, b.lowTop);

    return c;

}

// The column over a spot, without the layers not asked for.
CloudColumn ReadColumn(ColumnSpot spot, int layers) {

    if (spot.map >= ColumnMaps) {

        return GlobeColumn(spot.up);

    }

    CloudColumn c = MapColumn(spot, spot.map, layers);

    if (spot.coarser <= 0.0) {

        return c;

    }

    return MixColumn(c, spot.map + 1 < ColumnMaps ? MapColumn(spot, spot.map + 1, layers) : GlobeColumn(spot.up), spot.coarser);

}

float MapCirrus(ColumnSpot spot, int map) {

    if (map >= ColumnMaps) {

        return textureLod(cloudGlobe, QuaternionRotate(frame.cloudDomain, spot.up), 0.0).w;

    }

    return textureLod(cloudColumns, vec3(spot.place / (ColumnTexels * ColumnSpacing * exp2(float(map))), float(map * ColumnSheets + 3)), 0.0).x;

}

float ReadCirrus(ColumnSpot spot) {

    float here = MapCirrus(spot, spot.map);

    return spot.coarser > 0.0 ? mix(here, MapCirrus(spot, spot.map + 1), spot.coarser) : here;

}

// Between which heights a ray may meet cloud for some way round a spot.
struct CloudBounds {

    float top;
    float bottom;
    float lowTop;

    // Whether storms stand here.
    bool stormy;

    // Metres along the ground for which this holds.
    float reach;

};

CloudBounds BoundsAt(ColumnSpot spot) {

    CloudBounds bounds;

    if (spot.map >= ColumnMaps || spot.map == ColumnMaps - 1 && spot.coarser > 0.0) {

        bounds.top = 1.12 * TropopauseHeight(SineLatitude(spot.up));
        bounds.bottom = -500.0;
        bounds.lowTop = bounds.top;
        bounds.stormy = true;
        bounds.reach = 150000.0;

        return bounds;

    }

    int texels = int(ColumnTexels) / BoundsSpan;
    float span = float(BoundsSpan) * ColumnSpacing * exp2(float(spot.map));
    vec4 here = texelFetch(cloudBounds, ivec3(ivec2(floor(spot.place / span)) & (texels - 1), spot.map), 0);

    if (spot.coarser > 0.0) {

        vec4 beyond = texelFetch(cloudBounds, ivec3(ivec2(floor(0.5 * spot.place / span)) & (texels - 1), spot.map + 1), 0);

        here = vec4(max(here.x, beyond.x), min(here.y, beyond.y), max(here.zw, beyond.zw));

    }

    bounds.top = here.x * 1000.0;
    bounds.bottom = here.y * 1000.0;
    bounds.lowTop = here.z * 1000.0;
    bounds.stormy = here.w > LeastStorm;
    bounds.reach = span / spot.stretch;

    return bounds;

}

// The layers a ray may meet at a height.
int LayersAt(CloudBounds bounds, float height) {

    return bounds.stormy ? AllLayers : height < bounds.lowTop ? LowLayer | DeckLayer : DeckLayer;

}
