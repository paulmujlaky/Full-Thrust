using Brutal.Numerics;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Flight;

// Packs how wet and burnt a launch pad is into the spare integers of a structure's draw, with where the structure stands on it.
// Unpacked in Shaders/mesh.frag.
public static class PadSkin {

    // Tells a pad's structure from a stage's skin.
    private const int Marker = 1 << 30;

    private const double Steps = 8;
    private const double Middle = 4096;

    public static int3 Pack(LaunchPad pad, double3 position) {

        var state = Share(pad.Wetness) | (Share(pad.Scorch) << 8) | (Share(pad.Runoff) << 16);

        if (state == 0) {

            return int3.Zero;

        }

        return new int3(Place(position.X) | (Place(position.Z) << 13), Place(position.Y), Marker | state);

    }

    private static int Share(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);

    private static int Place(double metres) => (int)Math.Round(Math.Clamp(metres * Steps + Middle, 0, 2 * Middle - 1));

}
