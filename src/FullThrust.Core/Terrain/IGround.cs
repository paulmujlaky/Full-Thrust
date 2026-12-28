using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// A body's surface before any of it is graded for sites.
public interface IGround {

    // Bounds for culling, in metres over the reference sphere.
    double Lowest { get; }
    double Highest { get; }

    // Resolution in metres: detail finer than this is skipped. Without surface only heights and water are filled in.
    void Sample(double3 direction, double resolution, bool surface, out TerrainSample sample);

    // A whole grid, row by row, whose points lie about a resolution apart.
    void Fill(ReadOnlySpan<double3> directions, int width, double resolution, Span<TerrainSample> samples) {

        for (var i = 0; i < directions.Length; i++) {

            Sample(directions[i], resolution, true, out samples[i]);

        }

    }

}
