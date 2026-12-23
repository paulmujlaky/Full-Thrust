using Brutal.Numerics;

namespace FullThrust.Game.Rendering;

// How coarse geometry may be in one view before it shows: a floor in metres, and metres for each metre from the eye.
public readonly record struct ViewDetail(float3 Eye, float Floor, float Slope) {

    // Shares of a pixel or shadow texel a surface may lie off by.
    private const float PixelShare = 0.5f;
    private const float TexelShare = 0.75f;

    public static ViewDetail ForCamera(in FrameContext frame) {

        float4x4.Invert(frame.View, out var inverse);

        var pixel = 2 / (MathF.Abs(frame.Projection.Y.Y) * frame.Extent.Height);

        return new ViewDetail(new float3(inverse.W.X, inverse.W.Y, inverse.W.Z), 0, pixel * PixelShare);

    }

    // Parallel light: a texel is the same size everywhere.
    public static ViewDetail ForTexel(float texel) => new(float3.Zero, texel * TexelShare, 0);

    public static ViewDetail ForLight(float3 origin, in float4x4 projection, int resolution) => new(origin, 0, 2 / (MathF.Abs(projection.Y.Y) * resolution) * TexelShare);

    public float Allowance(float3 center, float radius) => Slope > 0 ? Floor + Slope * MathF.Max((center - Eye).Length() - radius, 0) : Floor;

}
