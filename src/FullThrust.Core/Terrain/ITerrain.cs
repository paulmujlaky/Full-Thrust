using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

public struct TerrainSample {

    // Shore distances stop counting here, in metres.
    public const float FarShore = 5000;

    // Metres above the body's reference radius (sea level when there is an ocean).
    public double Height;

    // 0..1 inputs for surface colouring: wetness on continents, maria on cratered bodies.
    public float Moisture;

    // 0..1 local feature strength: mountain belts on continents, fresh crater rims and rays on cratered bodies.
    public float Feature;

    // 0..1 share of open sea here.
    public float Ocean;

    // 0..1 share of any water, sea or lake: where it passes one half the water surface at WaterLevel is the ground, even over land below it.
    public float Water;

    // Metres of the nearest water surface: zero for the sea, a lake's own level under it and on its banks.
    public double WaterLevel;

    // Metres across the ground to the edge of that water, negative under it: beaches, wet sand and shore plants keep to the water's side whatever the ground's height.
    public float ShoreDistance;

    // 0..1 how sandy the sea's shore is here, rather than grown over to the water's edge.
    public float Sand;

    // 0..1 how far land shuts the sea here in, as in a lagoon; told only by its shores and over its shallows.
    public float Shelter;

    // Mean annual temperature in degrees Celsius, for snow and the palette.
    public float Temperature;

    // 0..1 how much of the ground a forest canopy covers, smooth across forest edges.
    public float Canopy;

    // The land cover class here, for materials and ground scatter.
    public TerrainCover Cover;

    // On ground that was measured: what covers it by shares, and how its colour differs from what those covers have on average.
    public GroundShares Shares;
    public float3 Tone;

    // What people laid here; see TerrainPaving.
    public Paving Paving;

}

// Height field over a body's surface, sampled by body-fixed unit direction.
public interface ITerrain {

    bool HasOcean { get; }

    // Conservative bounds for culling and LOD.
    double MinHeight { get; }
    double MaxHeight { get; }

    IReadOnlyList<TerrainSite> Sites { get; }

    // Resolution in metres: detail finer than this is skipped (LOD); physics uses about a metre.
    TerrainSample Sample(double3 direction, double resolution);

    // Heights and water alone, where that is cheaper.
    TerrainSample Shape(double3 direction, double resolution) => Sample(direction, resolution);

    // A whole grid, row by row, whose points lie about a resolution apart, where that is cheaper.
    void Fill(ReadOnlySpan<double3> directions, int width, double resolution, Span<TerrainSample> samples) {

        for (var i = 0; i < directions.Length; i++) {

            samples[i] = Sample(directions[i], resolution);

        }

    }

    double Height(double3 direction, double resolution = 1.0);

}

public static class TerrainExtensions {

    // What craft rest on and what the mesh shows: the sea surface over open sea, the terrain everywhere else.
    public static double GroundHeight(this ITerrain terrain, double3 direction, double resolution = 1.0) {

        if (!terrain.HasOcean) {

            return terrain.Height(direction, resolution);

        }

        return Ground(terrain.Shape(direction, resolution));

    }

    public static double Ground(in TerrainSample sample) => sample.Water >= 0.5f ? Math.Max(sample.Height, sample.WaterLevel) : sample.Height;

    // What the terrain mesh shows: the floor under open sea, which the ocean surface is drawn over, and the ground or a lake's level surface elsewhere.
    public static double Mesh(in TerrainSample sample) => sample.Water >= 0.5f && sample.Ocean * 2 >= sample.Water ? sample.Height : Ground(sample);

}

public readonly struct TerrainSite {

    public readonly string Name;

    public readonly double Latitude;
    public readonly double Longitude;

    // Body-fixed unit direction to the site centre.
    public readonly double3 Direction;

    public readonly double Height;
    public readonly double Radius;
    public readonly double Blend;

    // Turns the site's own axes, x and z across its ground and y up, into the body's.
    public readonly doubleQuat Frame;

    public TerrainSite(string name, double latitude, double longitude, double3 direction, double height, double radius, double blend, doubleQuat frame) {

        Name = name;
        Latitude = latitude;
        Longitude = longitude;
        Direction = direction;
        Height = height;
        Radius = radius;
        Blend = blend;
        Frame = frame;

    }

}
