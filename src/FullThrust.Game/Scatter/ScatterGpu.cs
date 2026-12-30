using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace FullThrust.Game.Scatter;

// Mirrors of the tables in Shaders/scatter_common.glsl; unsigned vectors travel as int4 with the same bits.
[StructLayout(LayoutKind.Sequential)]
public struct ScatterVertex {

    public float3 Position;

    // Octahedral snorm16x2.
    public uint Normal;

    // snorm8x4: xyz tangent, w bitangent sign.
    public uint Tangent;

    public float2 Uv;

    // Low 16 bits the material, bits 16-23 baked occlusion.
    public uint Material;

    // unorm8x4: branch sway, leaf flutter, phase.
    public uint Wind;

}

[StructLayout(LayoutKind.Sequential)]
public struct GpuScatterPrototype {

    public float4 Bounds;
    public float4 Lods;
    public int4 Info;
    public float4 Shading;
    public float4 Placement;

}

[InlineArray(5)]
public struct CoverDensities {

    private float4 _element;

}

[InlineArray(2)]
public struct ChannelDensities {

    private float4 _element;

}

[StructLayout(LayoutKind.Sequential)]
public struct GpuScatterRule {

    public CoverDensities Cover;
    public ChannelDensities Channels;

    public float4 Band;
    public float4 Shape;
    public float4 Cluster;

    public int4 Species;

    public float4 Climate;

}

[StructLayout(LayoutKind.Sequential)]
public struct GpuScatterLayer {

    public int4 Info;
    public float4 Params;

}

[StructLayout(LayoutKind.Sequential)]
public struct GpuScatterChunk {

    public float4x4 Model;
    public float4 Morph;

}

[StructLayout(LayoutKind.Sequential)]
public struct GpuScatterBlock {

    public int4 Info;
    public int4 Threads;

}

[InlineArray(MaxClearings * 2)]
public struct ClearingCapsules {

    public const int MaxClearings = 8;

    private float4 _element;

}

[StructLayout(LayoutKind.Sequential)]
public struct GpuScatterGeneration {

    public int4 A;
    public int4 B;
    public int4 Counts;
    public float4 Body;
    public float4 Center;

    public ClearingCapsules Clearings;

}

[InlineArray(ScatterViews.Count * 6)]
public struct ViewPlanes {

    private float4 _element;

}

[StructLayout(LayoutKind.Sequential)]
public struct ScatterViews {

    public const int Count = 5;

    public ViewPlanes Planes;

    public float4 Camera;
    public int4 Counts;
    public float4 Time;
    public float4 Wind;

    // x: metres within which plants that cast no shadows of their own still cast into the first cascade, 0 for none; y: the shadow map's side in texels.
    public float4 Shadows;

    public float4 WindBefore;
    public float4 GustX;
    public float4 GustZ;
    public float4 Gusts;
    public float4 GustsBefore;

}

[StructLayout(LayoutKind.Sequential)]
public struct GpuScatterMaterial {

    public float4 BaseColor;
    public int4 Textures;
    public float4 Params;

    // Linear mean base colour, rgb.
    public float4 Mean;

}

// Mirrors Shaders/scatter_push.glsl.
[StructLayout(LayoutKind.Sequential)]
public struct ScatterDrawPush {

    public int4 View;

}

public static class ScatterPacking {

    public static uint Snorm16x2(float2 v) {

        var x = (uint)(ushort)(short)MathF.Round(Math.Clamp(v.X, -1, 1) * 32767);
        var y = (uint)(ushort)(short)MathF.Round(Math.Clamp(v.Y, -1, 1) * 32767);

        return x | (y << 16);

    }

    public static uint Snorm8x4(float4 v) {

        static uint Pack(float f) => (byte)(sbyte)MathF.Round(Math.Clamp(f, -1, 1) * 127);

        return Pack(v.X) | (Pack(v.Y) << 8) | (Pack(v.Z) << 16) | (Pack(v.W) << 24);

    }

    public static uint Unorm8x4(float4 v) {

        static uint Pack(float f) => (byte)MathF.Round(Math.Clamp(f, 0, 1) * 255);

        return Pack(v.X) | (Pack(v.Y) << 8) | (Pack(v.Z) << 16) | (Pack(v.W) << 24);

    }

    public static float2 OctEncode(float3 n) {

        n /= MathF.Abs(n.X) + MathF.Abs(n.Y) + MathF.Abs(n.Z);

        if (n.Z >= 0) {

            return new float2(n.X, n.Y);

        }

        return new float2((1 - MathF.Abs(n.Y)) * (n.X >= 0 ? 1 : -1), (1 - MathF.Abs(n.X)) * (n.Y >= 0 ? 1 : -1));

    }

}
