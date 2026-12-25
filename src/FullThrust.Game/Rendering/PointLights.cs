using Brutal.Numerics;

namespace FullThrust.Game.Rendering;

// Point lights such as plumes and reentry plasma, added while volumes are collected and written to the next frame's uniforms.
public sealed class PointLights {

    private readonly float4[] _positions = new float4[LightVectors.MaxPointLights];
    private readonly float4[] _intensities = new float4[LightVectors.MaxPointLights];
    private readonly float4[] _directions = new float4[LightVectors.MaxPointLights];

    public int Count { get; private set; }

    public void Clear() => Count = 0;

    // Position is render-local, radius softens the falloff near the source, intensity is in candela; once full the dimmest gives way, and false means this one is.
    // A light that skips clouds is one they already carry by other means, as lightning's channel glow.
    // One without shadows also skips clouds; it suits a light far larger than what it shines on.
    public bool Add(float3 position, float radius, float3 intensity, float4 beam = default, bool skipsClouds = false, bool shadowless = false) {

        var slot = Count;

        if (slot == LightVectors.MaxPointLights) {

            slot = Dimmest();

            if (Brightness(_intensities[slot]) >= Brightness(new float4(intensity, 0))) {

                return false;

            }

        } else {

            Count++;

        }

        _positions[slot] = new float4(position, radius);
        _intensities[slot] = new float4(intensity, shadowless ? 2 : skipsClouds ? 1 : 0);
        _directions[slot] = beam;

        return true;

    }

    private int Dimmest() {

        var dimmest = 0;

        for (var i = 1; i < Count; i++) {

            if (Brightness(_intensities[i]) < Brightness(_intensities[dimmest])) {

                dimmest = i;

            }

        }

        return dimmest;

    }

    private static float Brightness(float4 intensity) => intensity.X + intensity.Y + intensity.Z;

    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        var start = (int)uniforms.LightCount.X;
        var count = enabled ? Math.Min(Count, LightVectors.MaxPointLights - start) : 0;

        for (var i = 0; i < count; i++) {

            uniforms.LightPositions[start + i] = _positions[i];
            uniforms.LightIntensities[start + i] = _intensities[i];
            uniforms.LightDirections[start + i] = _directions[i];

        }

        uniforms.LightCount = new float4(start + count, 0, 0, 0);
        Count = 0;

    }

}
