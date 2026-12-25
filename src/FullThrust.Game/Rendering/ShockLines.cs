using System.Runtime.InteropServices;
using Brutal.Numerics;
using Brutal.VulkanApi;
using FullThrust.Game.Flight.Effects;

namespace FullThrust.Game.Rendering;

// Mirrors ShockLine in Shaders/post_effects.comp (std430, 32 bytes).
[StructLayout(LayoutKind.Sequential)]
public struct GpuShockLine {

    // Pixels of the output it runs from and to.
    public float4 Ends;

    // x pixels it bends the light by where it begins, y pixels either side it does so over, zw metres before the eye at either end.
    public float4 Look;

}

// Where a cone of shocked air is seen edge on, its light crosses the most of it: two lines from its apex.
public static class ShockLines {

    public const int Capacity = AeroSystem.MaxShocks * 2;

    // Radians the density step of a shock turns grazing light by near the ground, and how thick the step seems, in metres.
    private const float Bend = 1.2e-2f;
    private const float Thickness = 0.8f;

    // Pixels at 1080p that no lens takes it past, and the narrowest that weather behind it can show.
    private const float MostBend = 9.0f;
    private const float LeastWidth = 4.0f;
    private const float MostWidth = 9.0f;

    // Of its width: bent further, what lies behind would fold over into a drawn edge.
    private const float Fold = 0.8f;

    private const float NearPlane = -0.5f;

    public static int Trace(List<ShockFront> fronts, in FrameContext frame, Span<GpuShockLine> lines) {

        var count = 0;
        var size = new float2(frame.OutputExtent.Width, frame.OutputExtent.Height);
        var scale = size.Y / 1080;
        var pixel = 2 / (MathF.Abs(frame.Projection.Y.Y) * size.Y);

        foreach (var front in fronts) {

            var apex = ToView(front.Apex, 1, frame.View);
            var axis = ToView(front.Axis, 0, frame.View);
            var along = float3.Dot(axis, apex);
            var across = apex - axis * along;
            var aside = across.Length();
            var cosine = front.Slope * along / MathF.Max(aside, 1e-3f);

            // From within the cone, or down its axis, no edge of it shows. Written so that NaN is left out too: one such line blanks the whole view.
            if (!(MathF.Abs(cosine) < 0.999f)) {

                continue;

            }

            var first = across / aside;
            var second = float3.Cross(axis, first);
            var sine = MathF.Sqrt(1 - cosine * cosine);

            for (var side = -1; side <= 1; side += 2) {

                var way = axis + (first * cosine + second * (sine * side)) * front.Slope;
                var from = apex + way * (front.From / front.Slope);
                var to = apex + way * ((front.From + front.Length) / front.Slope);

                if (from.Z > NearPlane && to.Z > NearPlane) {

                    continue;

                }

                from = from.Z > NearPlane ? float3.Lerp(from, to, (NearPlane - from.Z) / (to.Z - from.Z)) : from;
                to = to.Z > NearPlane ? float3.Lerp(to, from, (NearPlane - to.Z) / (from.Z - to.Z)) : to;

                var width = Math.Clamp(Thickness / (-from.Z * pixel), LeastWidth * scale, MostWidth * scale);
                var bend = MathF.Min(MathF.Min(Bend * front.Strength / pixel, MostBend * scale * MathF.Min(front.Strength, 1)), Fold * width);

                if (bend < 0.08f) {

                    continue;

                }

                lines[count++] = new GpuShockLine {

                    Ends = new float4(ToPixel(from, frame.Projection, size), ToPixel(to, frame.Projection, size)),
                    Look = new float4(bend, width, -from.Z, -to.Z),

                };

            }

        }

        return count;

    }

    private static float3 ToView(float3 v, float w, in float4x4 view) => (view.X * v.X + view.Y * v.Y + view.Z * v.Z + view.W * w).XYZ;

    private static float2 ToPixel(float3 v, in float4x4 projection, float2 size) {

        var clip = projection.X * v.X + projection.Y * v.Y + projection.Z * v.Z + projection.W;

        return new float2(clip.X / clip.W * 0.5f + 0.5f, clip.Y / clip.W * 0.5f + 0.5f) * size;

    }

}
