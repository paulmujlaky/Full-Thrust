namespace FullThrust.Core.Scatter;

// A body's ground scatter as serialized: the plants and rocks it can show and the layers that place them.
public sealed class ScatterFile {

    public List<ScatterSpeciesData> Species { get; set; } = [];

    public List<ScatterLayerData> Layers { get; set; } = [];

    public ScatterWindData Wind { get; set; } = new();

}

public sealed class ScatterSpeciesData {

    public string Name { get; set; } = "";

    // tree, palm, shrub, grass, rock or debris; sets the shading model and the defaults below.
    public string Kind { get; set; } = "tree";

    // Each variant is a chain of models relative to data/models, finest first.
    public List<List<string>> Variants { get; set; } = [];

    // Camera distance at which each mesh level hands over to the next; one entry per model in a variant.
    public double[] LodDistances { get; set; } = [];

    // Draws an octahedral impostor from the last mesh level out to the layer's range.
    public bool Impostor { get; set; }

    public bool CastShadows { get; set; } = true;

    // How far the ground colour beneath tints the plant, 0 to 1.
    public double GroundTint { get; set; }

    // Share of sunlight passing through leaves to their shaded side.
    public double Translucency { get; set; }

    // How far wind bends it: 0 rigid, 1 grass.
    public double Flexibility { get; set; }

    // Share of the model's height sunk below the ground, so rocks sit in it rather than on it.
    public double Bury { get; set; }

    // 0 grows straight up, 1 follows the ground's slope.
    public double Conform { get; set; }

    // Random tilt from the growth axis, in degrees.
    public double LeanDeg { get; set; }

    // Per-instance brightness and hue spread, 0 to 1.
    public double ColorJitter { get; set; } = 0.15;

}

public sealed class ScatterLayerData {

    public string Name { get; set; } = "";

    // Wanted spacing of candidate cells in metres; the grid rounds it to a power of two across each cube face.
    public double Spacing { get; set; } = 5;

    // Camera distance beyond which the layer neither generates nor draws.
    public double Range { get; set; } = 1000;

    // Camera distance the layer starts at, fading in just beyond it; a far layer of sparse, larger trees takes over where a near one ends.
    public double Start { get; set; }

    public bool CastShadows { get; set; } = true;

    public int Seed { get; set; } = 1;

    public List<ScatterRuleData> Rules { get; set; } = [];

}

// Where one species grows within a layer and how densely.
public sealed class ScatterRuleData {

    public string Species { get; set; } = "";

    // Instances per hectare by land cover class.
    public Dictionary<string, double> Density { get; set; } = [];

    // Instances per hectare added per unit of a terrain palette channel (rock, snow, ejecta...); negative values thin it.
    public Dictionary<string, double> Channels { get; set; } = [];

    // Absolute latitude in degrees and height above sea level in metres, each [min, max] with soft edges.
    public double[] Latitude { get; set; } = [0, 90];
    public double[] Altitude { get; set; } = [-100, 9000];

    // 0 desert to 1 rainforest, [min, max].
    public double[] Moisture { get; set; } = [0, 1];

    // How far it keeps to where bedrock comes to the surface, 0 to 1.
    public double Outcrop { get; set; }

    public double[] SlopeDeg { get; set; } = [0, 35];

    public double[] Scale { get; set; } = [0.8, 1.2];

    // Noise wavelength in metres and how strongly it gathers instances into clumps, 0 to 1.
    public double ClusterSize { get; set; } = 60;
    public double Clustering { get; set; } = 0.5;

    // Density multiplier near open water: above 1 favours shores, 0 keeps clear of them.
    public double Shore { get; set; } = 1;

    // Above 0, sizes follow a power law between the scale bounds, many small and few large, as boulders on airless bodies do.
    public double ScalePower { get; set; }

    // How far the species keeps its cover shut where others grow in stands with gaps between, 0 to 1: rainforest does.
    public double Closed { get; set; }

}

public sealed class ScatterWindData {

    // Metres per second and the compass direction it blows towards, in degrees from north towards east. Only where the weather's own wind is not known.
    public double Speed { get; set; } = 4;
    public double DirectionDeg { get; set; } = 30;

    // Seconds between gusts at that speed, which sets how large they are in any wind.
    public double GustPeriod { get; set; } = 7;

}

// A circle or a corridor kept clear of scatter around a site, in the site's local metres (x and z as the pad model).
public sealed class ClearingData {

    // One point is a circle; more make a corridor along the polyline.
    public List<double[]> Points { get; set; } = [];

    public double Radius { get; set; } = 10;

    // Metres over which density recovers beyond the radius.
    public double Blend { get; set; } = 10;

    // Whether only trees are kept away, on open land that no map tells from wooded.
    public bool Trees { get; set; }

}
