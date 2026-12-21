using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace FullThrust.Game.Rendering.Volumetrics;

// Mirrors HullPrimitive in Shaders/volumetric.glsl: a capped cone between two end centres.
[StructLayout(LayoutKind.Sequential)]
public struct HullPrimitive {

    // xyz render-local aft centre, w its radius.
    public float4 Aft;

    // xyz render-local fore centre, w its radius.
    public float4 Fore;

}

// Solid shapes that volumes wrap, deflect off or stop at, such as vessel hulls; volumes index into Primitives through Indices.
public interface IHullSource {

    const int Capacity = 128;
    const int IndexCapacity = 512;

    int Count { get; }

    int IndexCount { get; }

    ReadOnlySpan<HullPrimitive> Primitives { get; }

    ReadOnlySpan<int> Indices { get; }

    void Update();

}
