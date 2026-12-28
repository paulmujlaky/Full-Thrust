using Brutal.Numerics;

namespace FullThrust.Game.Flight;

// Packs how a canopy is shaped by the air into the spare integers of its draw. Unpacked in Shaders/mesh_cloth.glsl.
public static class ClothSkin {

    // Tells cloth from a stage's skin and a pad's structure.
    private const int Marker = 1 << 29;

    // Seconds after which its ripples repeat.
    private const double Loop = 32;

    // `press` points towards what flattens it, in the canopy's own frame, as a share of its radius.
    public static int3 Pack(double time, double flutter, double limp, double3 press, double seed) {

        var turn = Math.Atan2(press.Z, press.X) / Math.Tau;

        return new int3(
            Share(time / Loop - Math.Floor(time / Loop), 4095) | Share(flutter, 1023) << 12 | Share(limp, 511) << 22,
            Share(Math.Sqrt(press.X * press.X + press.Z * press.Z), 1023) | Share(turn - Math.Floor(turn), 1023) << 10 | Share(seed, 1023) << 20,
            Marker);

    }

    public static bool IsCloth(int3 skin) => (skin.Z & Marker) != 0;

    // Sums what shapes the cloth, each a share of its range, to tell when it changes.
    public static double Ripple(int3 skin) => (skin.X & 4095) / 4095.0 + ((skin.X >> 22) & 511) / 511.0 + (skin.Y & 1023) / 1023.0 + ((skin.Y >> 10) & 1023) / 1023.0;

    private static int Share(double value, int steps) => (int)Math.Round(Math.Clamp(value, 0, 1) * steps);

}
