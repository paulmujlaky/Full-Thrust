using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// A body's surface: its smoothed real landmass refined by procedural layers, all a pure function of direction in doubles.
public sealed class PlanetTerrain : ITerrain {

    private readonly ITerrainLayer[] _layers;
    private readonly TerrainSites _sites;
    private readonly double _radius;
    private readonly bool _ocean;
    private readonly bool _cratered;
    private readonly uint _seed;

    // Metres inland from the sea's waterline that beach sand, then dunes, reach, and the most the dunes rise.
    public const float BeachReach = 45;
    private const float DuneReach = 160;
    private const double DuneHeight = 8;

    public PlanetTerrain(TerrainData data, double radius, Landmass landmass, IReadOnlyList<TerrainPatch>? patches = null) {

        _radius = radius;
        _ocean = data.Ocean;
        _cratered = string.Equals(data.Type, "cratered", StringComparison.OrdinalIgnoreCase);
        _seed = (uint)data.Seed * 0x9E3779B9u;

        Landmass = landmass;
        Patches = patches ?? [];
        Climate = _ocean ? new Climate(landmass) : null;

        var layers = new List<ITerrainLayer>();

        foreach (var layer in data.Layers.Count > 0 ? data.Layers : DefaultLayers(_cratered)) {

            if (!TerrainLayers.Factories.TryGetValue(layer.Type, out var create)) {

                throw new InvalidDataException($"Unknown terrain layer '{layer.Type}'.");

            }

            var count = layers.Count;
            var context = new TerrainLayerContext {

                Radius = radius,
                Seed = _seed,
                Landmass = landmass,
                Climate = Climate,
                Patches = Patches,
                Earlier = (direction, resolution) => Evaluate(direction, resolution, count).Height,

            };

            layers.Add(create(layer, context));

        }

        _layers = layers.ToArray();

        MinHeight = landmass.MinHeight + _layers.Sum(l => l.Lowest);
        MaxHeight = landmass.MaxHeight + _layers.Sum(l => l.Highest);

        _sites = new TerrainSites(data.Sites, radius, _ocean, direction => Evaluate(direction, 1, _layers.Length).Height);

    }

    public Landmass Landmass { get; }

    // What the layers draw their randomness from.
    public uint Seed => _seed;

    public IReadOnlyList<TerrainPatch> Patches { get; }

    public Climate? Climate { get; }

    public bool HasOcean => _ocean;

    public double MinHeight { get; }

    public double MaxHeight { get; }

    public IReadOnlyList<TerrainSite> Sites => _sites.Sites;

    public double Height(double3 direction, double resolution = 1.0) => Sample(direction, resolution).Height;

    public TerrainSample Sample(double3 direction, double resolution) {

        var point = Evaluate(direction, resolution, _layers.Length);
        var sample = new TerrainSample { Height = point.Height, ShoreDistance = (float)TerrainPoint.FarShore };

        if (_cratered) {

            sample.Moisture = (float)point.Mare;
            sample.Feature = (float)point.Ejecta;
            sample.Cover = point.Mare > 0.5 ? TerrainCover.Mare : TerrainCover.Highland;

        } else {

            sample.Moisture = (float)point.Moisture;
            sample.Feature = (float)(0.3 * point.Mountain);

            if (_ocean) {

                var edge = Math.Max(resolution * 0.25, 0.25);
                // A lake deep enough to reach below sea level is still a lake.
                var sea = (float)((1 - Noise.SmoothStep(-edge, edge, point.Height)) * (1 - point.Lake));

                sample.Ocean = sea;
                sample.Water = Math.Max(sea, (float)point.Lake);

                // A bank that sinks below the lake's level outside its rim is dry ground held apart from it, measured from the sea: measured from the lake it read as a waterline the rim never lets the water reach.
                var bank = point.LakeZone > 0 && sea < 0.5f && point.Height >= point.LakeLevel;
                var lakeside = point.Lake > sea || bank;

                sample.WaterLevel = lakeside ? point.LakeLevel : 0;
                sample.ShoreDistance = sample.Water >= 0.5f ? 0 : (float)(lakeside ? point.LakeShore : point.Shore);

            }

            sample.Cover = Classify(point, ref sample);

        }

        _sites.Apply(direction, ref sample);

        return sample;

    }

    private TerrainPoint Evaluate(double3 direction, double resolution, int layers) {

        var point = new TerrainPoint {

            Direction = direction,
            Position = direction * _radius,
            Resolution = Math.Max(resolution, 0.05),

        };

        for (var i = 0; i < layers; i++) {

            _layers[i].Apply(ref point);

        }

        return point;

    }

    // Land cover from temperature and moisture, broken into patches so class borders wander instead of following contours.
    private TerrainCover Classify(in TerrainPoint point, ref TerrainSample sample) {

        if (sample.Water >= 0.5f) {

            return sample.Ocean * 2 >= sample.Water ? TerrainCover.Ocean : TerrainCover.Water;

        }

        var patch = Noise.Fbm(point.Position / 7_000, _seed + 1301, 4, 0.55);
        var temperature = Climate.Temperature(point.Direction, point.CoverHeight) + 2.5 * patch;

        sample.Temperature = (float)temperature;

        var moisture = point.Moisture + 0.1 * Noise.Fbm(point.Position / 2_500, _seed + 1302, 3, 0.5);

        if (temperature < -7) {

            return TerrainCover.Snow;

        }

        if (temperature < 0.5) {

            return moisture < 0.2 ? TerrainCover.Bare : TerrainCover.Tundra;

        }

        if (point.CoverHeight < 3 && moisture > 0.55 && temperature > 12) {

            return temperature > 22 ? TerrainCover.Mangrove : TerrainCover.Wetland;

        }

        // The sea's own shore is beach sand, then dunes held by scrub and grass rather than trees; low ground further inland is plain, marsh or forest like any other.
        if (_ocean && sample.WaterLevel == 0 && sample.ShoreDistance < DuneReach && point.CoverHeight < DuneHeight) {

            return sample.ShoreDistance < BeachReach ? TerrainCover.Bare : temperature > 16 ? TerrainCover.Shrub : TerrainCover.Grass;

        }

        // Warm air dries ground faster, so the tropics need more rain for the same cover.
        var wet = moisture - 0.003 * Math.Max(temperature - 10, 0);

        sample.Canopy = (float)(Noise.SmoothStep(0.31, 0.4, wet) * Noise.SmoothStep(0.5, 3, temperature));

        return wet switch {

            < 0.12 => TerrainCover.Bare,
            < 0.22 => TerrainCover.Sparse,
            < 0.28 => temperature > 16 ? TerrainCover.Shrub : TerrainCover.Grass,
            < 0.36 => TerrainCover.Grass,
            _ => temperature < 5 ? TerrainCover.NeedleForest : temperature < 14 ? TerrainCover.MixedForest : TerrainCover.BroadleafForest,

        };

    }

    private static List<TerrainLayerData> DefaultLayers(bool cratered) => cratered
        ? [new() { Type = "landmass" }, new() { Type = "maria" }, new() { Type = "craters" }]
        : [new() { Type = "landmass" }, new() { Type = "climate" }, new() { Type = "coast" }, new() { Type = "mountains" }, new() { Type = "hills" }, new() { Type = "valleys" }, new() { Type = "lakes" }];

}
