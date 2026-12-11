using FullThrust.Core.Scatter;

namespace FullThrust.Core.Terrain;

// Serialized terrain parameters for a body. Heights in metres relative to the body's radius.
public sealed class TerrainData {

    // continental or cratered.
    public string Type { get; set; } = "continental";

    // Where heights come from: procedural, or baked tiles at Path (see TerrainFactory).
    public string Source { get; set; } = "procedural";

    // Baked tile pack, relative to a data/terrain folder.
    public string Path { get; set; } = "";

    // Scales the slope-driven relief synthesised below baked data.
    public double DetailGain { get; set; } = 1;

    // Linear gain and saturation applied to baked imagery, matching it to the renderer's albedo scale.
    public double AlbedoGain { get; set; } = 1;

    public double AlbedoSaturation { get; set; } = 1;

    // Detail material channel for each land cover class, by name; classes left out use TerrainPalette's defaults.
    public Dictionary<string, string> CoverMaterials { get; set; } = [];

    public int Seed { get; set; } = 1;

    // Heights below zero are covered by water; ground contact treats the sea surface as solid.
    public bool Ocean { get; set; }

    // Night-side city lights: luminance of a dense core in cd/m2, 0 for none.
    public double CityLights { get; set; }

    // Mean spacing in metres of the places on the town and city lattices.
    public double TownSpacing { get; set; } = 9000;

    public double CitySpacing { get; set; } = 70000;

    // Share of habitable land inside settled regions.
    public double Settled { get; set; } = 0.35;

    // Street grids inside places, in metres: the side of a block and the lit width of a street.
    public double BlockLength { get; set; } = 140;

    public double StreetWidth { get; set; } = 14;

    // Mean spacing in metres of the lit farmsteads scattered through settled country.
    public double FarmSpacing { get; set; } = 1500;

    // Large-scale shape: features per unit radius for continents or maria.
    public double ContinentFrequency { get; set; } = 1.6;

    public double OceanDepth { get; set; } = 4000;

    public double MountainHeight { get; set; } = 4500;

    // Spectral detail: amplitude at the base wavelength, decaying as (wavelength ratio)^Roughness.
    public double DetailAmplitude { get; set; } = 300;

    public double DetailWavelength { get; set; } = 100_000;

    public double Roughness { get; set; } = 0.8;

    public double MareDepth { get; set; } = 1800;

    public double LargestCrater { get; set; } = 60_000;

    public double SmallestCrater { get; set; } = 40;

    public double CraterDensity { get; set; } = 0.55;

    public double OrbitalDetailScale { get; set; } = 1;

    public Dictionary<string, double[]> Colors { get; set; } = [];

    // Detail materials drawn over the palette colours up close, keyed by TerrainChannel name.
    public List<TerrainMaterialData> Materials { get; set; } = [];

    public List<SiteData> Sites { get; set; } = [];

    // Linear albedo a forest canopy averages to from afar, its shade included; empty leaves forest to the imagery.
    public double[] CanopyAlbedo { get; set; } = [];

    // Ground scatter definition relative to data/scatter; empty leaves the ground bare.
    public string Scatter { get; set; } = "";

    // Web map tiles streamed at run time over the baked imagery; null for none.
    public ImageryData? Imagery { get; set; }

}

// A Web Mercator (EPSG:3857) tile service of 256-pixel JPEG or PNG tiles.
public sealed class ImageryData {

    // {z}, {x} and {y} are replaced by the zoom, column and row.
    public string Url { get; set; } = "";

    // Shown in the credits; the licence of most open imagery requires it.
    public string Attribution { get; set; } = "";

    // The finest zoom the service holds real data at; coarser levels follow one zoom apart.
    public int MaxZoom { get; set; } = 14;

    public double Gain { get; set; } = 1;

    public double Saturation { get; set; } = 1;

    // Downloaded tiles kept on disk, oldest dropped first past this.
    public double CacheMegabytes { get; set; } = 4096;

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

    // Land cover laid over the graded ground, e.g. mown grass; a TerrainCover name.
    public string Cover { get; set; } = "Grass";

    // Half-width in metres of the square paved slab at the centre, whose surround is worn to gravel; 0 for none.
    public double Pad { get; set; }

    // Areas kept clear of ground scatter: the pad, its roads and service yards.
    public List<ClearingData> Clearings { get; set; } = [];

}
