using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// A body's surface as a pure function of direction in doubles: its ground, graded round its sites.
public sealed class PlanetTerrain : ITerrain {

    // Metres inland from the sea's waterline that beach sand reaches.
    public const float BeachReach = 45;

    private readonly TerrainSites _sites;
    private readonly IGround _ground;
    private readonly TerrainPaving? _paving;

    public PlanetTerrain(TerrainData data, double radius, Landmass landmass, IReadOnlyList<TerrainPatch>? patches = null, ReliefField? relief = null, TerrainPaving? paving = null) {

        HasOcean = data.Ocean;
        Seed = (uint)data.Seed * 0x9E3779B9u;
        Landmass = landmass;
        Patches = patches ?? [];
        _paving = paving;

        if (HasOcean) {

            Climate = new Climate(landmass);
            _ground = new EarthGround(relief ?? throw new InvalidDataException("A body with an ocean needs measured ground."), Climate, new TerrainPalette(data), Seed);

        } else {

            _ground = new MoonGround(landmass, relief, Patches, radius, Seed);

        }

        _sites = new TerrainSites(data.Sites, radius, HasOcean, direction => {

            _ground.Sample(direction, 1, false, out var sample);

            return sample.Height;

        });

    }

    public Landmass Landmass { get; }

    // What the made ground draws its randomness from.
    public uint Seed { get; }

    public IReadOnlyList<TerrainPatch> Patches { get; }

    public Climate? Climate { get; }

    public bool HasOcean { get; }

    public double MinHeight => _ground.Lowest;

    public double MaxHeight => _ground.Highest;

    public IReadOnlyList<TerrainSite> Sites => _sites.Sites;

    public double Height(double3 direction, double resolution = 1.0) => Shape(direction, resolution).Height;

    public TerrainSample Sample(double3 direction, double resolution) => Graded(direction, resolution, true);

    // Heights and water without what covers them, which costs half as much.
    public TerrainSample Shape(double3 direction, double resolution) => Graded(direction, resolution, false);

    public void Fill(ReadOnlySpan<double3> directions, int width, double resolution, Span<TerrainSample> samples) {

        _ground.Fill(directions, width, resolution, samples);

        for (var i = 0; i < directions.Length; i++) {

            _sites.Apply(directions[i], ref samples[i]);
            _paving?.Apply(directions[i], resolution, ref samples[i]);

        }

    }

    private TerrainSample Graded(double3 direction, double resolution, bool surface) {

        _ground.Sample(direction, resolution, surface, out var sample);
        _sites.Apply(direction, ref sample);

        if (surface) {

            _paving?.Apply(direction, resolution, ref sample);

        }

        return sample;

    }

}
