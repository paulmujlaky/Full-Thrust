using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// One point of a body's surface as the generator's layers build it up.
public struct TerrainPoint {

    public double3 Direction;

    // On the reference sphere, metres from the body centre: noise coordinates, exact in doubles.
    public double3 Position;

    // Metres between samples: layers leave out detail finer than this.
    public double Resolution;

    public double Height;

    // The coarse landmass under the point, and the real relief it smooths away.
    public double Base;
    public double Relief;

    // Rise of the coarse landmass per metre, measured only near sea level.
    public double BaseSlope;

    // 0..1 strength of the mountain belt the point lies in.
    public double Mountain;

    // 0..1 annual moisture on continental bodies.
    public double Moisture;

    // 0..1 lunar maria, and fresh crater rims and rays.
    public double Mare;
    public double Ejecta;

    // 1 under a lake, and the level of its surface in metres.
    public double Lake;
    public double LakeLevel;

    // Above zero on a lake's graded banks, rising towards the water: LakeLevel is the nearest lake's there.
    public double LakeZone;

}

// A stage of a body's surface generator; layers run in order and each refines what the ones before it left.
public interface ITerrainLayer {

    // Furthest the layer can move the height down and up, in metres, for culling bounds.
    double Lowest { get; }
    double Highest { get; }

    void Apply(ref TerrainPoint point);

}

// Creates a layer from its JSON settings; earlier is the generator up to the layer, for layers that look at the ground around them.
public delegate ITerrainLayer TerrainLayerFactory(TerrainLayerData data, TerrainLayerContext context);

public sealed class TerrainLayerContext {

    public required double Radius { get; init; }

    public required uint Seed { get; init; }

    public required Landmass Landmass { get; init; }

    public required Climate? Climate { get; init; }

    // Height from the layers before this one, at a direction and resolution.
    public required Func<double3, double, double> Earlier { get; init; }

}
