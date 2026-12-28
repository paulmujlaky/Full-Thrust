using Brutal.Numerics;

namespace FullThrust.Core.Rendering;

// After Overclock.js (MIT), wind-waves-wgsl.js.
// A tile laid out again and again shows, so the sea is cut into triangular patches about a tile wide that each read it at an offset of their own: foam_web.glsl.
public static class SeaPatches {

    // The offsets start anew after this many patches, a power of two; must match PatchPeriod in foam_web.glsl.
    public const int Period = 1024;

    // A plane point in tiles with +x turned to heading, wrapped to [0, 1), then its place in the lattice of patches, wrapped where the offsets start anew, so that neither changes for a point on the sea when the floating origin moves.
    public static double4 Place(double2 plane, double heading, double tile) {

        var cos = Math.Cos(heading);
        var sin = Math.Sin(heading);
        var x = (cos * plane.X + sin * plane.Y) / tile;
        var y = (cos * plane.Y - sin * plane.X) / tile;
        var lattice = Skew(new double2(x, y));

        return new double4(Wrap(x, 1), Wrap(y, 1), Wrap(lattice.X, Period), Wrap(lattice.Y, Period));

    }

    // Must match PatchSkew in foam_web.glsl.
    public static double2 Skew(double2 tiles) => new(tiles.X - 0.57735027 * tiles.Y, 1.1547005 * tiles.Y);

    private static double Wrap(double x, double period) => x - period * Math.Floor(x / period);

}
