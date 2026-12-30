using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Physics;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Flight;

public sealed record PadState(double[] Values, double[] Targets, double[] Flows, double Runoff, double Wetness, double Poured, double Scorch);

// A site's launch mount at work: its moving parts, its water, and what launches have left on it.
public sealed partial class LaunchPad : LandingSpot {

    // Seconds of full thrust that scorch it through.
    private const double ScorchTime = 9;

    private const double FullThrust = 7e7;

    // Height over the mount at which exhaust no longer marks it.
    private const double ScorchReach = 220;

    // Metres from the hull at which the arms start to slow, and the share of their speed they touch it with.
    private const double GentleGap = 1.5;
    private const double GentlePace = 0.2;

    private readonly double[] _values;
    private readonly double[] _targets;
    private readonly double[] _paces;
    private readonly (double3 Center, double3 Half, doubleQuat Turn)[] _boxes;

    public LaunchPad(CelestialBody body, TerrainSite site, LaunchMountData data)
        : base(site.Name, body.Index, site.Direction * (body.Radius + site.Height), site.Frame) {

        Data = data;
        _values = new double[data.Channels.Count];
        _targets = new double[data.Channels.Count];
        _paces = new double[data.Channels.Count];
        _flows = new double[data.Water.Count];
        _boxes = [.. data.Solids.Select(Box)];

        Reset();

    }

    public LaunchMountData Data { get; }

    // The pads whose ground it is put up on for the flights that need it, and whether it is there now.
    public IReadOnlyList<string> InsteadOf { get; init; } = [];

    public bool Standing { get; set; } = true;

    public double Scorch { get; private set; }

    public double3 Mount => Center + Frame * new double3(0, Data.Height, 0);

    // Asked for every step, so without a lambda to allocate.
    public int Channel(string name) {

        for (var i = 0; i < Data.Channels.Count; i++) {

            if (Data.Channels[i].Name == name) {

                return i;

            }

        }

        return -1;

    }

    public double Value(string name) => Channel(name) is >= 0 and var i ? _values[i] : 0;

    public double Value(int channel) => _values[channel];

    public double Target(int channel) => _targets[channel];

    // Heavy machinery starts and stops gently.
    public static double Ease(double share) => share * share * (3 - 2 * share);

    public override double RestHeight => RailHeight;

    public override double3 Divert => Data.Catch is { } tower ? Vector(Aside ?? tower.Divert) : double3.Zero;

    // Its own place for stages that are not to be caught, for a pad that shares another's design.
    public double[]? Aside { get; init; }

    public override bool Open => Data.Catch is not null;

    public override bool Ready => Data.Catch is not { } tower || Value(tower.Lower) <= 0;

    public override double Reach => Data.Catch?.Reach ?? 0;

    // Metres over the site of the rails of the tower's arms.
    public double RailHeight => Data.Catch is { } tower ? tower.Rail - tower.Travel * Ease(Value(tower.Lower)) : Data.Height;

    public bool ArmsClosed => Data.Catch is { } tower && Ease(Value(tower.Close)) >= tower.Bearing;

    // Where an arm hinges and how it is turned from standing closed, in the pad's axes; side 1 is the southern arm and -1 the northern.
    public (double3 Hinge, doubleQuat Turn) Arm(int side) {

        var tower = Data.Catch!;
        var open = (1 - Ease(Value(tower.Close))) * tower.SwingDeg * Math.PI / 180;

        return (Vector(tower.Hinge) - new double3(0, tower.Travel * Ease(Value(tower.Lower)), 0), doubleQuat.CreateFromAxisAngle(double3.UnitY, -side * open));

    }

    public ShapeElement[] ArmShape(int side) => [.. Data.Catch!.Beams.Select(b => {

        var (center, half, turn) = Box(b);

        return new ShapeElement(ShapePrimitive.Box, new double3(center.X, center.Y, center.Z * side), turn, half);

    })];

    // Metres between a round hull and the nearer arm, level with the rails.
    public double ArmGap(double3 offset, double radius) {

        var tower = Data.Catch!;
        var gap = double.MaxValue;

        for (var side = -1; side <= 1; side += 2) {

            var place = doubleQuat.Conjugate(Arm(side).Turn) * new double3(offset.X - tower.Hinge[0], 0, offset.Z - tower.Hinge[2]);

            gap = Math.Min(gap, ArmClearance - place.Z * side - radius);

        }

        return gap;

    }

    // Share of their speed the arms close at, by the metres left to a hull: quickly, and slower as they reach it, to nudge it rather than knock it.
    public static double ArmPace(double gap) => Math.Clamp(gap / GentleGap, GentlePace, 1);

    // Seconds the arms still take, once they set out, until they can bear a round hull that stands in their middle.
    public double SecondsToClose(double radius) {

        const double Step = 0.1;

        var tower = Data.Catch!;
        var reach = Vector(tower.Hinge) * new double3(1, 0, 1);
        var closed = Value(tower.Close);
        var steps = 0;

        for (; Ease(closed) < tower.Bearing; steps++) {

            var gap = ArmClearance - radius + reach.Length() * Math.Sin((1 - Ease(closed)) * tower.SwingDeg * Math.PI / 180);

            closed += Step * ArmPace(gap) / Data.Channels[Channel(tower.Close)].Seconds;

        }

        return steps * Step;

    }

    // From the middle of the closed arms to the face of either.
    public double ArmClearance => Data.Catch is { Beams: [var rail, ..] } ? rail.Min[2] : double.MaxValue;

    public bool ArmsOpen => Data.Catch is { } tower && Value(tower.Close) <= 0;

    // From the middle of the arms' rails to the part of a vessel that lands on them, in the pad's axes.
    public override double3 Offset(Vessel vessel, CelestialSystem system, double time) {

        var stage = vessel.Vehicle.Stages[Math.Max(vessel.LowestStage, 0)];
        var point = vessel.Position + vessel.Rotation * (stage.Axis + new double3(0, stage.Base + (stage.Data.Catch?.Height ?? 0), 0));

        return ToPad(system.WorldToBodyFixed(Body, point, time)) - new double3(0, RailHeight, 0);

    }

    // Whether a round hull of this radius overlaps a solid at a point of its axis.
    public bool Strikes(double3 local, double radius) {

        foreach (var (center, half, turn) in _boxes) {

            var offset = doubleQuat.Conjugate(turn) * (local - center);

            if (Math.Abs(offset.Y) < half.Y && Math.Abs(offset.X) < half.X + radius && Math.Abs(offset.Z) < half.Z + radius) {

                return true;

            }

        }

        return false;

    }

    // `pace` is the share of its full speed it moves at.
    public void Set(int channel, double target, double pace = 1) {

        if (channel >= 0) {

            _targets[channel] = Math.Clamp(target, 0, 1);
            _paces[channel] = pace;

        }

    }

    // Everything back where it stands for a vehicle being loaded; the marks of earlier launches stay.
    public void Reset() {

        for (var i = 0; i < _values.Length; i++) {

            _values[i] = _targets[i] = Data.Channels[i].Start;
            _paces[i] = 1;

        }

        Array.Clear(_flows);

    }

    public PadState Save() => new([.. _values], [.. _targets], [.. _flows], Runoff, Wetness, _poured, Scorch);

    public void Restore(PadState state) {

        state.Values.CopyTo(_values, 0);
        state.Targets.CopyTo(_targets, 0);
        state.Flows.CopyTo(_flows, 0);
        Runoff = state.Runoff;
        Wetness = state.Wetness;
        _poured = state.Poured;
        Scorch = state.Scorch;

    }

    public void Update(double deltaTime) {

        for (var i = 0; i < _values.Length; i++) {

            var step = deltaTime * _paces[i] / Math.Max(Data.Channels[i].Seconds, 1e-3);

            _values[i] += Math.Clamp(_targets[i] - _values[i], -step, step);

        }

        RunWater(deltaTime);

    }

    public void Burn(double thrust, double height, double deltaTime) {

        var near = 1 - Math.Clamp(height / ScorchReach, 0, 1);
        var heat = thrust / FullThrust * near * near * deltaTime;

        Scorch = Math.Min(Scorch + heat * (1 - 0.6 * Boiling()) / ScorchTime, 1);
        Boil(heat);

    }

    public bool InTrench(double3 local) => Data.Trench is { } t && Math.Abs(local.X) < t.HalfWidth && Math.Abs(local.Z) < t.HalfLength;

    // Height over the site of the highest surface under a point of the pad's frame, or null off its solid parts.
    public override double? SurfaceBelow(double3 local) {

        double? top = null;

        if (Data.Trench is { } trench && InTrench(local)) {

            top = trench.HeightAt(local.Z);

        }

        foreach (var (center, half, turn) in _boxes) {

            var offset = doubleQuat.Conjugate(turn) * (local - center);
            var height = center.Y + half.Y;

            if (Math.Abs(offset.X) <= half.X && Math.Abs(offset.Z) <= half.Z && height <= local.Y && height > (top ?? double.MinValue)) {

                top = height;

            }

        }

        return top;

    }

    public ShapeElement[] Shape() => [.. _boxes.Select(b => new ShapeElement(ShapePrimitive.Box, b.Center, b.Turn, b.Half))];

    private static (double3 Center, double3 Half, doubleQuat Turn) Box(SolidData solid) {

        var min = Vector(solid.Min);
        var max = Vector(solid.Max);

        return ((min + max) * 0.5, (max - min) * 0.5, doubleQuat.CreateFromAxisAngle(double3.UnitY, solid.YawDeg * Math.PI / 180));

    }

    public static double3 Vector(double[] values) => values is [var x, var y, var z] ? new double3(x, y, z) : throw new InvalidDataException("A pad position needs three numbers.");

}
