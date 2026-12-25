using Brutal.Numerics;
using FullThrust.Core.Space;

namespace FullThrust.Game.Flight.Exhaust;

// Cold gas leaving a port this frame: it gives no light and shows only where the sun strikes the ice in it.
public readonly record struct GasJet(double3 Position, double3 Direction, float Radius) {

    // Metres it can be seen for, and how much it widens each metre.
    public float Length { get; init; } = 20;

    public float Spread { get; init; } = 0.45f;

    // 0 to 1 of the port's full flow.
    public float Strength { get; init; } = 1;

    // Share of the light a full jet stops across one radius at its port; past 1 it is dense, and stays so for some way out.
    public float Depth { get; init; } = 0.9f;

    public float3 Albedo { get; init; } = new(0.92f, 0.95f, 1.0f);

    // Metres from the port between which the gas lies: a pulse has a head that runs out and, once the valve shuts, a tail that follows.
    public float Tail { get; init; }

    public float Head { get; init; } = float.MaxValue;

    public float Seed { get; init; }

}

public sealed partial class ExhaustSystem {

    public const int MaxJets = 48;

    // Jets narrower than this many pixels at their widest are left out.
    private const double FaintestJet = 2;

    private readonly GasJet[] _jets = new GasJet[MaxJets];

    private int _jetCount;

    public int JetStepCount { get; set; } = 10;

    // For the coming frame only: whatever makes a jet adds it again before each update.
    public void AddJet(in GasJet jet) {

        if (_jetCount < MaxJets && jet.Strength > 0.01f && jet.Tail < jet.Length) {

            _jets[_jetCount++] = jet;

        }

    }

    private void EmitJets(double3 cameraPosition, float cameraFovYRad) {

        CollectPorts();

        for (var i = 0; i < _jetCount && _volumeCount < MaxVolumes; i++) {

            ref readonly var jet = ref _jets[i];

            var length = MathF.Min(jet.Length, jet.Head);
            var width = jet.Radius + jet.Spread * length;
            var pixels = width * ReferenceHeight / (Math.Max((cameraPosition - jet.Position).Length(), 1) * Math.Tan(cameraFovYRad * 0.5));

            if (pixels < FaintestJet) {

                continue;

            }

            var axis = double3.Normalize(jet.Direction);
            var right = double3.Normalize(double3.Cross(axis, Math.Abs(axis.Y) < 0.9 ? double3.UnitY : double3.UnitX));

            _volumes[_volumeCount++] = new GpuPlumeVolume {

                OriginRadius = new float4(_origin.ToLocal(jet.Position), jet.Radius),
                AxisLength = new float4(SpaceMath.ToFloat(axis), length),
                RightSpread = new float4(SpaceMath.ToFloat(right), jet.Spread),
                Shape = new float4(jet.Tail, jet.Length, 0.0f, 0.0f),
                Flow = new float4(jet.Strength, 1.0f, jet.Seed, 0.0f),
                Surface = new float4(jet.Albedo, jet.Depth / jet.Radius),
                LayerRange = new int4(0, 0, (int)PlumeVolumeScope.Jet, JetStepCount),
                HullRange = new int4(0, 0, 0, 1),
                Bounds = new float4(jet.Radius * 1.6f, jet.Spread * 1.6f, 1.0f, 0.0f),
                Rival = NoRival,

            };

        }

        _jetCount = 0;

    }

}
