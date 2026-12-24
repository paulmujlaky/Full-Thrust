using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Physics;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;

namespace FullThrust.Core.Flight;

public sealed record PadState(double[] Values, double[] Targets, double Runoff, double Wetness, double Scorch);

// A site's launch mount at work: its moving parts, its water, and what launches have left on it.
public sealed class LaunchPad {

    public const string Water = "water";

    // Seconds for the pad to soak through, to drain once the water stops, and to dry out.
    private const double SoakTime = 6;
    private const double DrainTime = 22;
    private const double DryTime = 900;

    // Seconds of full thrust that scorch it through.
    private const double ScorchTime = 9;

    private const double FullThrust = 7e7;

    // Height over the mount at which exhaust no longer marks it.
    private const double ScorchReach = 220;

    private readonly double[] _values;
    private readonly double[] _targets;
    private readonly (double3 Center, double3 Half, doubleQuat Turn)[] _boxes;

    public LaunchPad(CelestialBody body, TerrainSite site, LaunchMountData data) {

        Body = body.Index;
        Data = data;
        Center = site.Direction * (body.Radius + site.Height);
        Frame = SpaceMath.FromTo(double3.UnitY, site.Direction);
        _values = new double[data.Channels.Count];
        _targets = new double[data.Channels.Count];
        _boxes = [.. data.Solids.Select(Box)];

        Reset();

    }

    public int Body { get; }

    public LaunchMountData Data { get; }

    // The site's centre and axes, fixed to the body.
    public double3 Center { get; }

    public doubleQuat Frame { get; }

    // Water still running off after the supply stops, 0 to 1.
    public double Runoff { get; private set; }

    public double Wetness { get; private set; }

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

    // Metres over the site of the rails of the tower's arms.
    public double RailHeight => Data.Catch is { } tower ? tower.Rail - tower.Travel * Ease(Value(tower.Lower)) : Data.Height;

    public bool ArmsClosed => Data.Catch is { } tower && Ease(Value(tower.Close)) >= tower.Bearing;

    public bool ArmsOpen => Data.Catch is { } tower && Value(tower.Close) <= 0;

    // From the middle of the arms' rails to the part of a vessel that lands on them, in the pad's axes.
    public double3 CatchOffset(Vessel vessel, CelestialSystem system, double time) {

        var stage = vessel.Vehicle.Stages[Math.Max(vessel.LowestStage, 0)];
        var point = vessel.Position + vessel.Rotation * new double3(0, stage.Base + (stage.Data.Catch?.Height ?? 0), 0);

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

    public void Set(int channel, double target) {

        if (channel >= 0) {

            _targets[channel] = Math.Clamp(target, 0, 1);

        }

    }

    // Everything back where it stands for a vehicle being loaded; the marks of earlier launches stay.
    public void Reset() {

        for (var i = 0; i < _values.Length; i++) {

            _values[i] = _targets[i] = Data.Channels[i].Start;

        }

    }

    public PadState Save() => new([.. _values], [.. _targets], Runoff, Wetness, Scorch);

    public void Restore(PadState state) {

        state.Values.CopyTo(_values, 0);
        state.Targets.CopyTo(_targets, 0);
        Runoff = state.Runoff;
        Wetness = state.Wetness;
        Scorch = state.Scorch;

    }

    public void Update(double deltaTime) {

        for (var i = 0; i < _values.Length; i++) {

            var step = deltaTime / Math.Max(Data.Channels[i].Seconds, 1e-3);

            _values[i] += Math.Clamp(_targets[i] - _values[i], -step, step);

        }

        var water = Value(Water);

        Runoff += (water - Runoff) * (1 - Math.Exp(-deltaTime / (water > Runoff ? SoakTime : DrainTime)));
        Wetness = Math.Clamp(Math.Max(Wetness - deltaTime / DryTime, Runoff), 0, 1);

    }

    public void Burn(double thrust, double height, double deltaTime) {

        var near = 1 - Math.Clamp(height / ScorchReach, 0, 1);

        Scorch = Math.Min(Scorch + thrust / FullThrust * near * near * deltaTime / ScorchTime, 1);

    }

    public double3 ToPad(double3 bodyFixed) => doubleQuat.Conjugate(Frame) * (bodyFixed - Center);

    public double3 FromPad(double3 local) => Center + Frame * local;

    public bool InTrench(double3 local) => Data.Trench is { } t && Math.Abs(local.X) < t.HalfWidth && Math.Abs(local.Z) < t.HalfLength;

    // Height over the site of the highest surface under a point of the pad's frame, or null off its solid parts.
    public double? SurfaceBelow(double3 local) {

        double? top = null;

        if (Data.Trench is { } trench && InTrench(local)) {

            top = double.Lerp(trench.Ridge, trench.Floor, Math.Min(Math.Abs(local.Z) / trench.Cover, 1));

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
