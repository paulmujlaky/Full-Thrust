using FullThrust.Core.Scatter;

namespace FullThrust.Core.Terrain;

// Serialized terrain parameters for a body. Heights in metres relative to the body's radius.
public sealed class TerrainData {

    // continental or cratered.
    public string Type { get; set; } = "continental";

    // Which generator builds the surface (see TerrainFactory).
    public string Source { get; set; } = "planet";

    // Coarse landmass for the planet source, relative to a data/landmass folder.
    public string Landmass { get; set; } = "";

    // The planet source's generator stages, in order; empty for the type's defaults.
    public List<TerrainLayerData> Layers { get; set; } = [];

    // Detail material channel for each land cover class, by name; classes left out use TerrainPalette's defaults.
    public Dictionary<string, string> CoverMaterials { get; set; } = [];

    public int Seed { get; set; } = 1;

    // Heights below zero are covered by water; ground contact treats the sea surface as solid.
    public bool Ocean { get; set; }

    public double OrbitalDetailScale { get; set; } = 1;

    public Dictionary<string, double[]> Colors { get; set; } = [];

    // Detail materials drawn over the palette colours up close, keyed by TerrainChannel name.
    public List<TerrainMaterialData> Materials { get; set; } = [];

    // Detail materials laid by land cover up close, such as forest litter; each takes a channel slot that has no material.
    public List<GroundCoverData> GroundCovers { get; set; } = [];

    public List<SiteData> Sites { get; set; } = [];

    // Linear albedo a forest canopy averages to from afar, its shade included; empty for none.
    public double[] CanopyAlbedo { get; set; } = [];

    // Ground scatter definition relative to data/scatter; empty leaves the ground bare.
    public string Scatter { get; set; } = "";

}

public sealed class TerrainMaterialData {

    public string Channel { get; set; } = "";

    // Folder under data/textures/terrain holding the texture set.
    public string Texture { get; set; } = "";

    // Metres covered by one repeat of the texture.
    public double TileSize { get; set; } = 4;

    // A broader texture set, usually aerial, whose variation shows through the detail one up close and replaces it with distance; empty for none.
    public string Macro { get; set; } = "";

    public double MacroTileSize { get; set; } = 30;

    // Metres between the texture's lowest and highest points, for parallax; 0 leaves it flat.
    public double Relief { get; set; } = 0.04;

    // Roughness the texture's own map is lifted to start from, its variation kept above: some scans were taken damp.
    public double RoughnessFloor { get; set; }

}

public sealed class GroundCoverData {

    // TerrainCover names this material lies on.
    public List<string> Covers { get; set; } = [];

    // Folder under data/textures/terrain holding the texture set.
    public string Texture { get; set; } = "";

    public double TileSize { get; set; } = 3;

    public double Relief { get; set; } = 0.03;

    public double RoughnessFloor { get; set; }

    // Linear albedo it averages to; empty takes the texture's own mean.
    public double[] Color { get; set; } = [];

}

// A flattened area, e.g. a launch complex. Angles in degrees.
public sealed class SiteData {

    public string Name { get; set; } = "";

    public double LatitudeDeg { get; set; }

    public double LongitudeDeg { get; set; }

    // Fully flat within Radius, blending back to natural terrain over Blend metres.
    public double Radius { get; set; } = 150;

    public double Blend { get; set; } = 800;

    // The pad never sits lower than this, keeping coastal sites dry.
    public double MinimumHeight { get; set; } = 5;

    // Metres around the site raised out of the sea, so a coastal site keeps a stretch of land however the coast was smoothed; 0 for none.
    public double Land { get; set; }

    // Latitude and longitude the raised land stretches to, as a cape joining the site to the mainland; empty keeps it round.
    public double[] LandToward { get; set; } = [];

    // Land cover laid over the graded ground, e.g. mown grass; a TerrainCover name.
    public string Cover { get; set; } = "Grass";

    // Half-width in metres of the square paved slab at the centre, whose surround is worn to gravel; 0 for none.
    public double Pad { get; set; }

    // Areas kept clear of ground scatter: the pad, its roads and service yards.
    public List<ClearingData> Clearings { get; set; } = [];

    // Models stood on the graded ground: towers, lights and service equipment.
    public List<StructureData> Structures { get; set; } = [];

}

// A model placed in its site's frame, the one clearings use: x and z across the ground, y up, metres from the site centre.
public sealed class StructureData {

    // Defaults to the model's file name.
    public string Name { get; set; } = "";

    // Relative to data/models.
    public string Model { get; set; } = "";

    public double[] Position { get; set; } = [0, 0, 0];

    // Turn about the site's up axis.
    public double YawDeg { get; set; }

}

// One stage of a body's generator: its type picks the layer, the other properties tune it.
public sealed class TerrainLayerData {

    public string Type { get; set; } = "";

    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement> Settings { get; set; } = [];

    public double Get(string name, double fallback) {

        foreach (var (key, value) in Settings) {

            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase) && value.ValueKind == System.Text.Json.JsonValueKind.Number) {

                return value.GetDouble();

            }

        }

        return fallback;

    }

}
