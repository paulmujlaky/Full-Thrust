using System.Text.Json;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Scatter;

public enum ScatterKind {

    Tree,
    Palm,
    Shrub,
    Grass,
    Rock,
    Debris,

}

public sealed class ScatterSpecies {

    public required string Name { get; init; }

    public ScatterKind Kind { get; init; }

    // Camera distances where each mesh level ends.
    public required float[] LodDistances { get; init; }

    public bool Impostor { get; init; }
    public bool CastShadows { get; init; }

    public float GroundTint { get; init; }
    public float Translucency { get; init; }
    public float Flexibility { get; init; }
    public float Bury { get; init; }
    public float Conform { get; init; }
    public float Lean { get; init; }
    public float ColorJitter { get; init; }

    public int FirstPrototype { get; init; }
    public int PrototypeCount { get; init; }

    public bool IsFoliage => Kind is ScatterKind.Tree or ScatterKind.Palm or ScatterKind.Shrub or ScatterKind.Grass;

}

// One drawable variant of a species: its chain of models, finest first.
public sealed class ScatterPrototype {

    public required int Species { get; init; }

    public required string[] Models { get; init; }

}

public sealed class ScatterLayer {

    public required string Name { get; init; }

    public int Body { get; init; }

    // Candidate cells per cube face side are 2^CellLevel.
    public int CellLevel { get; init; }

    // Nominal cell edge in metres.
    public double CellSize { get; init; }

    public double Range { get; init; }

    // Nearest camera distance drawn; 0 for a layer that starts at the camera.
    public double Start { get; init; }

    public bool CastShadows { get; init; } = true;

    public int Seed { get; init; }

    public int FirstRule { get; init; }
    public int RuleCount { get; init; }

    // Tallest instance any rule can place, in metres, for culling chunk bounds.
    public float MaxHeight { get; set; }

}

public sealed class ScatterRule {

    public int Species { get; init; }

    // Instances per square metre by TerrainCover and TerrainChannel.
    public required float[] CoverDensity { get; init; }
    public required float[] ChannelDensity { get; init; }

    public float LatitudeMin { get; init; }
    public float LatitudeMax { get; init; }
    public float AltitudeMin { get; init; }
    public float AltitudeMax { get; init; }

    // Cosines of the slope limits: the steepest allowed is the smaller.
    public float SlopeCosMin { get; init; }
    public float SlopeCosMax { get; init; }

    public float ScaleMin { get; init; }
    public float ScaleMax { get; init; }

    public float ClusterSize { get; init; }
    public float Clustering { get; init; }

    public float Shore { get; init; }

    // Pareto exponent of the size distribution between ScaleMin and ScaleMax; 0 spreads sizes evenly.
    public float ScalePower { get; init; }

}

public sealed class ScatterBody {

    public int Body { get; init; }

    public double Radius { get; init; }

    public int FirstLayer { get; init; }
    public int LayerCount { get; init; }

    public required ScatterWindData Wind { get; init; }

}

// Validated scatter for every body, flattened into tables the GPU can index.
public sealed class ScatterCatalog {

    public const int MaxLayersPerBody = 8;

    // A chunk is too coarse for a layer once it holds more cells than this along a side.
    public const int MaxCellsPerSide = 512;

    public const int MaxRulesPerLayer = 16;

    public const int MaxLods = 3;

    // Latitude bands of CanopyShares, equator to pole.
    public const int CanopyBands = 9;

    private static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    private ScatterCatalog() {

    }

    public IReadOnlyList<ScatterBody> Bodies { get; private init; } = [];

    public IReadOnlyList<ScatterSpecies> Species { get; private init; } = [];

    public IReadOnlyList<ScatterPrototype> Prototypes { get; private init; } = [];

    public IReadOnlyList<ScatterLayer> Layers { get; private init; } = [];

    public IReadOnlyList<ScatterRule> Rules { get; private init; } = [];

    // Ground hidden by tree crowns, per latitude band and land cover, for terrain to shade forest past the trees' reach.
    public float[] CanopyShares(ScatterBody body) {

        var shares = new float[CanopyBands * TerrainCovers.Count];
        var degrees = 90 / CanopyBands;

        for (var l = body.FirstLayer; l < body.FirstLayer + body.LayerCount; l++) {

            var layer = Layers[l];
            var area = (float)(layer.CellSize * layer.CellSize);

            // Far layers thin their trees out; the near layer says how much ground the forest covers.
            if (layer.Start > 0) {

                continue;

            }

            for (var r = layer.FirstRule; r < layer.FirstRule + layer.RuleCount; r++) {

                var rule = Rules[r];

                if (Species[rule.Species].Kind is not (ScatterKind.Tree or ScatterKind.Palm)) {

                    continue;

                }

                for (var band = 0; band < CanopyBands; band++) {

                    var inside = 0;

                    for (var latitude = band * degrees; latitude < (band + 1) * degrees; latitude++) {

                        inside += latitude + 0.5 >= rule.LatitudeMin && latitude + 0.5 <= rule.LatitudeMax ? 1 : 0;

                    }

                    for (var c = 0; c < TerrainCovers.Count; c++) {

                        shares[band * TerrainCovers.Count + c] += rule.CoverDensity[c] * area * inside / degrees;

                    }

                }

            }

        }

        // Crowns wider than their cell and seen at a slant hide far more ground than the share of cells holding one.
        for (var i = 0; i < shares.Length; i++) {

            shares[i] = 1 - MathF.Exp(-3 * shares[i]);

        }

        return shares;

    }

    public static ScatterFile Parse(string json) => JsonSerializer.Deserialize<ScatterFile>(json, Options) ?? throw new InvalidDataException("Scatter file is empty.");

    public static ScatterFile LoadFile(string path) => Parse(File.ReadAllText(path));

    // Cells per side of a chunk at this level, or 0 when the chunk is finer than a cell or too coarse to fill in one go.
    public static int CellsPerSide(ScatterLayer layer, int chunkLevel) {

        var shift = layer.CellLevel - chunkLevel;

        if (shift < 0 || shift > 30 || (1 << shift) > MaxCellsPerSide) {

            return 0;

        }

        return 1 << shift;

    }

    // The cube-face grid level whose cells are nearest the wanted spacing on a body of this radius.
    public static int CellLevelFor(double radius, double spacing) {

        var faceEdge = radius * Math.PI / 2;

        return Math.Clamp((int)Math.Round(Math.Log2(faceEdge / spacing)), 0, 30);

    }

    public static ScatterCatalog Build(IEnumerable<(int Body, double Radius, ScatterFile File)> sources) {

        var bodies = new List<ScatterBody>();
        var species = new List<ScatterSpecies>();
        var prototypes = new List<ScatterPrototype>();
        var layers = new List<ScatterLayer>();
        var rules = new List<ScatterRule>();
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var (body, radius, file) in sources) {

            foreach (var data in file.Species) {

                if (names.ContainsKey(data.Name) || string.IsNullOrWhiteSpace(data.Name)) {

                    throw new InvalidDataException($"Scatter species '{data.Name}' is unnamed or defined twice.");

                }

                names[data.Name] = species.Count;
                species.Add(BuildSpecies(data, prototypes, species.Count));

            }

            if (file.Layers.Count > MaxLayersPerBody) {

                throw new InvalidDataException($"Body {body} has {file.Layers.Count} scatter layers; at most {MaxLayersPerBody}.");

            }

            var firstLayer = layers.Count;

            foreach (var data in file.Layers) {

                layers.Add(BuildLayer(data, body, radius, names, species, rules));

            }

            bodies.Add(new ScatterBody { Body = body, Radius = radius, FirstLayer = firstLayer, LayerCount = layers.Count - firstLayer, Wind = file.Wind });

        }

        return new ScatterCatalog { Bodies = bodies, Species = species, Prototypes = prototypes, Layers = layers, Rules = rules };

    }

    public ScatterBody? BodyFor(int body) {

        foreach (var entry in Bodies) {

            if (entry.Body == body) {

                return entry;

            }

        }

        return null;

    }

    private static ScatterSpecies BuildSpecies(ScatterSpeciesData data, List<ScatterPrototype> prototypes, int index) {

        if (!Enum.TryParse<ScatterKind>(data.Kind, true, out var kind)) {

            throw new InvalidDataException($"Scatter species '{data.Name}' has unknown kind '{data.Kind}'.");

        }

        if (data.Variants.Count == 0) {

            throw new InvalidDataException($"Scatter species '{data.Name}' has no variants.");

        }

        var levels = data.Variants[0].Count;

        if (levels == 0 || levels > MaxLods - (data.Impostor ? 1 : 0) || data.Variants.Any(v => v.Count != levels)) {

            throw new InvalidDataException($"Scatter species '{data.Name}' needs the same 1 to {MaxLods} models in every variant, counting its impostor as one.");

        }

        if (data.LodDistances.Length != levels || data.LodDistances.Zip(data.LodDistances.Skip(1)).Any(p => p.Second <= p.First) || data.LodDistances[0] <= 0) {

            throw new InvalidDataException($"Scatter species '{data.Name}' needs one increasing LOD distance per model.");

        }

        if (data.Impostor && kind is ScatterKind.Grass or ScatterKind.Debris) {

            throw new InvalidDataException($"Scatter species '{data.Name}': grass and debris are too small for impostors.");

        }

        var first = prototypes.Count;

        foreach (var variant in data.Variants) {

            prototypes.Add(new ScatterPrototype { Species = index, Models = variant.ToArray() });

        }

        return new ScatterSpecies {

            Name = data.Name,
            Kind = kind,
            LodDistances = data.LodDistances.Select(d => (float)d).ToArray(),
            Impostor = data.Impostor,
            CastShadows = data.CastShadows,

            GroundTint = Unit(data.GroundTint),
            Translucency = Unit(data.Translucency),
            Flexibility = Unit(data.Flexibility),
            Bury = Unit(data.Bury),
            Conform = Unit(data.Conform),
            Lean = (float)(Math.Clamp(data.LeanDeg, 0, 60) * Math.PI / 180),
            ColorJitter = Unit(data.ColorJitter),

            FirstPrototype = first,
            PrototypeCount = data.Variants.Count,

        };

    }

    private static ScatterLayer BuildLayer(ScatterLayerData data, int body, double radius, Dictionary<string, int> names, List<ScatterSpecies> species, List<ScatterRule> rules) {

        if (data.Spacing <= 0 || data.Range <= 0) {

            throw new InvalidDataException($"Scatter layer '{data.Name}' needs a positive spacing and range.");

        }

        if (data.Rules.Count is 0 or > MaxRulesPerLayer) {

            throw new InvalidDataException($"Scatter layer '{data.Name}' needs 1 to {MaxRulesPerLayer} rules.");

        }

        var level = CellLevelFor(radius, data.Spacing);
        var cell = radius * Math.PI / 2 / (1L << level);
        var area = cell * cell;
        var first = rules.Count;
        // Peak density per whole degree of latitude, so rules for different climates share the layer.
        var peak = new double[91, TerrainCovers.Count];

        foreach (var rule in data.Rules) {

            if (!names.TryGetValue(rule.Species, out var index)) {

                throw new InvalidDataException($"Scatter layer '{data.Name}' uses unknown species '{rule.Species}'.");

            }

            var built = BuildRule(rule, index, data.Name);

            // Channel weights share one unit between them, so the strongest positive channel bounds their sum.
            var channel = Math.Max(built.ChannelDensity.Max(), 0);
            var from = (int)Math.Clamp(Math.Ceiling(built.LatitudeMin), 0, 90);
            var to = (int)Math.Clamp(Math.Floor(built.LatitudeMax), 0, 90);

            for (var latitude = from; latitude <= to; latitude++) {

                for (var c = 0; c < TerrainCovers.Count; c++) {

                    peak[latitude, c] += built.CoverDensity[c] + channel;

                }

            }

            rules.Add(built);

        }

        // A cell holds at most one instance, so denser rules would be silently capped.
        var worst = peak.Cast<double>().Max() * area;

        if (worst > 1.0001) {

            throw new InvalidDataException($"Scatter layer '{data.Name}' asks for {worst:F2} instances per {cell:F2} m cell; lower its densities or its spacing.");

        }

        return new ScatterLayer {

            Name = data.Name,
            Body = body,
            CellLevel = level,
            CellSize = cell,
            Range = data.Range,
            Start = Math.Clamp(data.Start, 0, data.Range),
            CastShadows = data.CastShadows,
            Seed = data.Seed,
            FirstRule = first,
            RuleCount = rules.Count - first,

        };

    }

    private static ScatterRule BuildRule(ScatterRuleData data, int species, string layer) {

        var cover = new float[TerrainCovers.Count];
        var channels = new float[TerrainWeights.Count];

        foreach (var (name, perHectare) in data.Density) {

            cover[(int)TerrainCovers.Parse(name)] = (float)(Math.Max(perHectare, 0) / 10000);

        }

        foreach (var (name, perHectare) in data.Channels) {

            if (!Enum.TryParse<TerrainChannel>(name, true, out var channel)) {

                throw new InvalidDataException($"Scatter layer '{layer}' uses unknown channel '{name}'.");

            }

            channels[(int)channel] = (float)(perHectare / 10000);

        }

        if (data.Latitude.Length != 2 || data.Altitude.Length != 2 || data.SlopeDeg.Length != 2 || data.Scale.Length != 2) {

            throw new InvalidDataException($"Scatter layer '{layer}': latitude, altitude, slopeDeg and scale are [min, max].");

        }

        return new ScatterRule {

            Species = species,
            CoverDensity = cover,
            ChannelDensity = channels,

            LatitudeMin = (float)data.Latitude[0],
            LatitudeMax = (float)data.Latitude[1],
            AltitudeMin = (float)data.Altitude[0],
            AltitudeMax = (float)data.Altitude[1],

            SlopeCosMin = (float)Math.Cos(Math.Clamp(data.SlopeDeg[1], 0, 90) * Math.PI / 180),
            SlopeCosMax = (float)Math.Cos(Math.Clamp(data.SlopeDeg[0], 0, 90) * Math.PI / 180),

            ScaleMin = (float)data.Scale[0],
            ScaleMax = (float)data.Scale[1],

            ClusterSize = (float)Math.Max(data.ClusterSize, 1),
            Clustering = Unit(data.Clustering),

            Shore = (float)Math.Max(data.Shore, 0),
            ScalePower = (float)Math.Max(data.ScalePower, 0),

        };

    }

    private static float Unit(double value) => (float)Math.Clamp(value, 0, 1);

}
