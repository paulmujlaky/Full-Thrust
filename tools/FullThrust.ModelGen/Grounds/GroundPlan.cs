using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.ModelGen.Grounds;

// data/models/recipes-grounds.json: what is drawn of the maps, and what they do not know.
public sealed class GroundPlan {

    public List<GroundWork> Works { get; set; } = [];

    public List<GroundRegion> Regions { get; set; } = [];

}

// The trench and fittings of one launch pad, in its site's axes; see PadWorks.
public sealed class GroundWork {

    public string Site { get; set; } = "";

    // Relative to data/models.
    public string Model { get; set; } = "";

    // Metres of paving round the trench, and the concrete's colour.
    public double Lip { get; set; } = 8;

    public double[]? Color { get; set; }

    // The slabs' texture set, for one that is not concrete.
    public string Set { get; set; } = "concrete_floor_worn_001";

    // Along z, from where to where a deck lies over the trench, and half its hole's width and length.
    public double[]? Cover { get; set; }

    public double[] Opening { get; set; } = [3, 3];

    // Height of the ground and half the trench's width for a site without a pit, whose trench is another model's.
    public double Top { get; set; }

    public double HalfWidth { get; set; }

    public bool Deflector { get; set; }

    public bool Mains { get; set; }

    public List<GroundRail> Rails { get; set; } = [];

    // Middle, size and height.
    public List<double[]> Rooms { get; set; } = [];

    public List<double[]> Lamps { get; set; } = [];

    // Plain slabs of concrete: middle, size, and height over the ground.
    public List<double[]> Slabs { get; set; } = [];

}

public sealed class GroundRail {

    public double[] From { get; set; } = [];

    public double[] To { get; set; } = [];

    public double Gauge { get; set; } = 7;

}

public sealed class GroundRegion {

    // Of its model under data/models/site/grounds; data/celestial stands it at the same middle.
    public string Name { get; set; } = "";

    // The answer under external/osm it is read from; empty where only patches are laid.
    public string Map { get; set; } = "";

    // Its middle, and the bounds of what belongs to it: south, west, north, east.
    public double LatitudeDeg { get; set; }

    public double LongitudeDeg { get; set; }

    public double[] Bounds { get; set; } = [];

    // Whether the ground round the works is mown grass; it is graded earth otherwise.
    public bool Lawns { get; set; }

    // Whether small buildings of no known use are homes, how many in a hundred larger ones are offices, and how many storeys flats have.
    public bool Homes { get; set; }

    public int Offices { get; set; } = 45;

    public int Storeys { get; set; } = 3;

    public GroundAssembly? AssemblyBuilding { get; set; }

    // Where streets are drawn in full, with kerbs, lines and parked cars, and the map's own lawns are laid; the highway is wherever it goes.
    public GroundStreets? Streets { get; set; }

    // Round these sites models of their own stand in for whatever the map has.
    public List<GroundClearing> Clearings { get; set; } = [];

    // Features left out altogether, by their numbers on the map.
    public List<long> Skip { get; set; } = [];

    // What is known better of single buildings and tanks, by the same numbers.
    public Dictionary<string, GroundBuilding> Buildings { get; set; } = [];

    // Ground that the map leaves out.
    public List<GroundPatch> Patches { get; set; } = [];

}

public sealed class GroundStreets {

    public string Site { get; set; } = "";

    // Metres round this place, in the site's axes.
    public double[] At { get; set; } = [0, 0];

    public double Radius { get; set; }

}

public sealed class GroundClearing {

    public string Site { get; set; } = "";

    // Metres round the site's middle, or this far off it along the site's own axes, within which no buildings, and no roads, are drawn.
    public double[] At { get; set; } = [0, 0];

    public double Buildings { get; set; }

    public double Roads { get; set; }

}

public sealed class GroundBuilding {

    public double? Height { get; set; }

    // Metres over the ground at which its walls start, for the top of a model that stands there.
    public double? From { get; set; }

    // A WallStyle and a RoofStyle, where the map's tags do not tell; Sphere for a tank and Mast for a tower of lattice.
    public string? Style { get; set; }

    public string? Roof { get; set; }

    public double[]? Color { get; set; }

    public bool? Windows { get; set; }

    // Its walls' texture set, under polyhaven or external/ambientcg, in place of the style's.
    public string? Set { get; set; }

    // A band round the top of its walls: colour and height.
    public double[]? Trim { get; set; }

    // Metres between the piers that stand out from its fronts.
    public double Piers { get; set; }

    // Which way its great door looks, by the compass.
    public double? Door { get; set; }

    // Whether it is ULA's Vertical Integration Facility.
    public bool Vertical { get; set; }

    public List<GroundFace> Faces { get; set; } = [];

}

// One side of a building, out of a photograph or laid with a texture set.
public sealed class GroundFace {

    // Which way it looks, by the compass.
    public double Bearing { get; set; }

    // Under external/photos, and the wall's corners in it: upper left, upper right, lower right, lower left.
    public string? Photo { get; set; }

    public double[][] Corners { get; set; } = [];

    // A texture set, or GlassWall for one of dark glass.
    public string? Set { get; set; }

    // Paint over the set, in place of its own colours.
    public double[]? Color { get; set; }

    // Where the X of SpaceX hangs: its middle as shares of the wall's length and height, and its width in metres.
    public double[]? Emblem { get; set; }

    // Metres one laying of the set covers.
    public double[] Tile { get; set; } = [26, 28];

    // Between which shares of the wall's height.
    public double From { get; set; }

    public double To { get; set; } = 1;

}

// Where the Vehicle Assembly Building stands, by the middle of its high bays, and how far it is turned.
public sealed class GroundAssembly {

    public double LatitudeDeg { get; set; }

    public double LongitudeDeg { get; set; }

    public double YawDeg { get; set; }

}

public sealed class GroundPatch {

    public string Site { get; set; } = "";

    // A PavingKind.
    public string Kind { get; set; } = "";

    // In the site's axes: a disc with one point and a radius, a road with more and a width, an area without either.
    public List<double[]> Points { get; set; } = [];

    public double Radius { get; set; }

    public double Width { get; set; }

    // Whether the lawns on the map are left out of it.
    public bool Lawns { get; set; }

}

// Reads roads, aprons and lawns off a map.
public static class PavingReader {

    // Metres across, by what the map calls a road; those it does not list are left out.
    private static readonly Dictionary<string, float> Widths = new() {

        ["motorway"] = 11, ["trunk"] = 9, ["primary"] = 7.6f, ["secondary"] = 7.4f, ["tertiary"] = 7.2f, ["unclassified"] = 6.6f, ["residential"] = 6.4f, ["service"] = 6,
        ["motorway_link"] = 6.5f, ["primary_link"] = 6, ["secondary_link"] = 6, ["tertiary_link"] = 6, ["living_street"] = 6, ["pedestrian"] = 3, ["footway"] = 1.7f, ["cycleway"] = 2.6f, ["track"] = 4, ["path"] = 1.4f,

    };

    // Metres across each of the two lanes the crawlers' treads run on.
    private const float CrawlerLane = 12.2f;

    public static TerrainPaving.Shape? Read(MapFeature feature, bool lawns, bool tended) {

        var surface = feature["surface"];
        var laid = surface is "concrete" or "concrete:plates" ? PavingKind.Concrete : surface is "gravel" or "dirt" or "unpaved" or "ground" or "sand" or "compacted" or "fine_gravel" or "earth" or "grass" or "shells" ? PavingKind.Gravel : (PavingKind?)null;

        if (feature["highway"] is { Length: > 0 } road) {

            if (feature["tunnel"].Length > 0 || feature["bridge"].Length > 0 || feature["layer"].StartsWith('-') || !Widths.TryGetValue(road, out var width)) {

                return null;

            }

            var kind = laid ?? (road is "track" or "path" ? PavingKind.Gravel : road is "footway" or "pedestrian" ? PavingKind.Concrete : PavingKind.Asphalt);

            if (feature["area"] == "yes" && feature.Closed) {

                return Area(feature, kind);

            }

            if (feature["name"] == "Crawlerway") {

                return Line(feature, kind, CrawlerLane);

            }

            width = feature.Number("width") ?? (feature.Number("lanes") is { } lanes && road is not "service" ? Math.Max(lanes * 3.65f, 4) : feature["service"] is "driveway" or "alley" ? 4.6f : width);

            return Line(feature, kind, width);

        }

        // Ballast.
        if (feature["railway"] == "rail") {

            return feature["tunnel"].Length > 0 || feature["bridge"].Length > 0 ? null : Line(feature, PavingKind.Gravel, 4.4f);

        }

        if (feature["amenity"] == "parking" && feature.Closed) {

            return Area(feature, laid ?? PavingKind.Asphalt);

        }

        switch (feature["aeroway"]) {

            case "apron" or "helipad" or "landingpad" when feature.Closed:

                return Area(feature, laid ?? PavingKind.Concrete);

            case "runway" or "taxiway" when !feature.Closed:

                return Line(feature, laid ?? PavingKind.Asphalt, feature.Number("width") ?? (feature["aeroway"] == "runway" ? 45 : 20));

            case "launch_complex" when lawns && feature.Closed:

                return Area(feature, PavingKind.Lawn);

        }

        if (tended && feature.Closed && feature["building"].Length == 0 && (feature["landuse"] is "grass" or "village_green" || feature["leisure"] == "park")) {

            return Area(feature, PavingKind.Lawn);

        }

        if (tended && feature.Closed && feature["landuse"] == "construction") {

            return Area(feature, PavingKind.Gravel);

        }

        return lawns && feature.Closed && feature["landuse"] is "grass" or "industrial" && feature["building"].Length == 0 ? Area(feature, PavingKind.Lawn) : null;

    }

    private static TerrainPaving.Shape Line(MapFeature feature, PavingKind kind, float width) => new(kind, width / 2, [feature.Outline]);

    public static TerrainPaving.Shape Area(MapFeature feature, PavingKind kind) => new(kind, 0, [.. feature.Rings.Where(r => r.Length > 3).Select(Open)]);

    // Without the last point where it repeats the first.
    public static float2[] Open(float2[] ring) => (ring[0] - ring[^1]).Length() < 0.05f ? ring[..^1] : ring;

}
