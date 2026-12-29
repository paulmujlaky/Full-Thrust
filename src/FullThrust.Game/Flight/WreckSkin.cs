using Brutal.Numerics;
using FullThrust.Core.Flight;

namespace FullThrust.Game.Flight;

// How torn and burnt a piece of wreckage looks, packed for Shaders/mesh_shard.glsl.
public static class WreckSkin {

    private const int Marker = 1 << 28;

    // Steps to a metre that its metal is bent by.
    private const float BendSteps = 256;

    public static int3 Pack(Wreck wreck, double time) {

        var burnt = wreck.Burns > 0 ? 0.55 + 0.45 * (1 - wreck.Fire) : 0.35 + 0.3 * HullShell.Noise(wreck.Id);
        var glow = wreck.Fire * Math.Exp(-(time - wreck.Born) * 0.02);
        var bend = Math.Min(wreck.Size * (wreck.Kind == WreckKind.Shell ? 0.09 : 0.03), 0.6);

        return new int3(0, (int)(bend * BendSteps), Marker | (int)(burnt * 255) | (int)(glow * 255) << 8 | (wreck.Id & 255) << 16);

    }

}
