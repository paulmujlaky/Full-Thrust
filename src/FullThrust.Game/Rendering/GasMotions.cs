using Brutal.Numerics;

namespace FullThrust.Game.Rendering;

// Where the gas about each vessel was last frame, so anti-aliasing can follow it: gas writes no velocity of its own.
public sealed class GasMotions {

    // Mirrors the size of plumes in common.glsl, at four vectors each.
    public const int Capacity = 8;

    // Sources of each kind of gas, the stage or the place added. No two may meet; exhaust counts from 0, two for each stage.
    public const int FanSource = 50;
    public const int PushedSource = 70;
    public const int FireSource = 85;
    public const int HeatSource = 100;
    public const int AeroSource = 200;
    public const int PortSource = 400;

    private readonly float4[] _columns = new float4[Capacity * 4];

    private Dictionary<(int Vessel, int Source), (float3 Origin, float3 Axis)> _now = [];
    private Dictionary<(int Vessel, int Source), (float3 Origin, float3 Axis)> _before = [];

    public int Count { get; private set; }

    // Four vectors per column: origin and radius, axis and length, last frame's origin and slope, last frame's axis and how far eddies ran down it since.
    public ReadOnlySpan<float4> Columns => _columns.AsSpan(0, Count * 4);

    public void Begin() {

        (_now, _before) = (_before, _now);
        _now.Clear();
        Count = 0;

    }

    // Render-local cone that holds the gas; what lies outside every cone moves with the scene behind it. `source` tells the columns of one vessel apart; `from` is where it was last frame, for gas that is not fixed to one place.
    public void Track(int vessel, int source, float3 origin, float3 axis, float radius, float slope, float length, float ran = 0, float3? from = null) {

        _now[(vessel, source)] = (origin, axis);

        if (Count >= Capacity) {

            return;

        }

        var (previousOrigin, previousAxis) = _before.TryGetValue((vessel, source), out var before) ? before : (origin, axis);

        previousOrigin = from ?? previousOrigin;

        var slot = Count++ * 4;

        _columns[slot] = new float4(origin, radius);
        _columns[slot + 1] = new float4(axis, length);
        _columns[slot + 2] = new float4(previousOrigin, slope);
        _columns[slot + 3] = new float4(previousAxis, ran);

    }

}
