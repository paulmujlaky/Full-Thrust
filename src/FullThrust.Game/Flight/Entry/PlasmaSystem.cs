using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight.Exhaust;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Entry;

// Mirrors Plasma in Shaders/plasma_common.glsl (std430, 128 bytes). Its maps lie across the gas: x along Across, y along Beside, depth along Gas.
[StructLayout(LayoutKind.Sequential)]
public struct GpuPlasma {

    // xyz render-local middle of the maps, w metres downstream of it the wake shows.
    public float4 Center;

    // xyz the way the gas runs, w half the depth of the maps in metres.
    public float4 Gas;

    // xyz the way across the gas the body is longest and w half the maps' width, then the third way and half their height.
    public float4 Across;
    public float4 Beside;

    // rgb cd/m2 of fresh gas seen through the layer, w how far thin air softens the shock, 0 to 1.
    public float4 Hot;

    // rgb of gas that has cooled, w metres the gas has run.
    public float4 Cool;

    // Where last frame's maps hold a point of these: rows of two by two and offset, then w metres deeper it lay and share of the new frame.
    public float4 Before0;
    public float4 Before1;

}

// The glowing gas about whatever falls through the air fast enough, whatever its shape: the maps of WindMaps hold all the renderer knows of it.
public sealed class PlasmaSystem {

    // Mirrored in Shaders/plasma_common.glsl.
    public const int MaxPlasmas = 4;

    public const int MapWidth = 256;
    public const int MapHeight = 128;

    // Tells the plasma's cone of motion from the exhausts of the same vessel.
    private const int MotionSource = 100;

    // cd/m2 through the layer below which there is nothing to see, even by night.
    private const double Faintest = 15;

    // cd/m2 square on to the layer at this speed once the air is thick enough to glow for its whole depth, and how steeply speed brings it up.
    private const double HotLight = 1.2e4;
    private const double HotPower = 16;
    private const double CoolLight = 1.5e2;
    private const double CoolPower = 7;
    private const double EntrySpeed = 7400;

    // Density, near 90 km, from which the glow no longer grows in step with the air, and those near 112 and 97 km between which it sets in.
    private const double FullAir = 3.4e-6;
    private const double FirstAir = 7e-8;
    private const double SetAir = 9e-7;

    private const double IonAir = 4e-5;

    // Density, near 83 km, at which the shock is as soft as it is sharp.
    private const double SoftAir = 1.1e-5;

    // Share of the body's half width the maps reach past it, and metres on top.
    private const float Margin = 1.0f;
    private const float Rim = 1.5f;

    // Half widths of the body the wake shows for.
    private const float WakeLength = 11;

    // Seconds the maps take to follow a change.
    private const double Settling = 0.12;

    // How quickly the maps turn to follow a body's longest side.
    private const double Turning = 3;

    // Candela of the lights that stand in for the glow before and behind the body, and how far off they hang.
    private const float FrontLight = 2.6e6f;
    private const float BackLight = 6e4f;
    private const float LightGap = 9;

    // Metres a second the patterns in the gas run past: far slower than the gas, or no two frames would share any.
    private const double Rush = 260;

    // The gas's colours at a luminance of 1.
    private static readonly float3 Coral = Even(1.0f, 0.13f, 0.04f);
    private static readonly float3 Violet = Even(0.6f, 0.2f, 1.2f);
    private static readonly float3 Crimson = Even(1.0f, 0.08f, 0.02f);
    private static readonly float3 Amber = Even(1.0f, 0.42f, 0.08f);

    // What is kept from frame to frame of the maps about one vessel.
    private sealed class Slot {

        public int Vessel = -1;
        public bool Lit;
        public bool Fresh;

        // In the vessel's own axes.
        public double3 Along;

        // From the vessel's origin, in world axes.
        public float3 Center;

        public float3 Gas;
        public float3 Across;
        public float3 Beside;
        public float2 Half;

    }

    private readonly FlightSimulation _simulation;
    private readonly FloatingOrigin _origin;
    private readonly FlightController _flight;
    private readonly ModelLibrary _models;
    private readonly PointLights _lights;
    private readonly GasMotions _motions;

    private readonly GpuPlasma[] _plasmas = new GpuPlasma[MaxPlasmas];
    private readonly float4x4[] _views = new float4x4[MaxPlasmas * 2];
    private readonly Slot[] _slots = [.. Enumerable.Range(0, MaxPlasmas).Select(_ => new Slot())];
    private readonly List<float3> _corners = [];

    private double _run;
    private int _frame;

    public PlasmaSystem(FlightSimulation simulation, FloatingOrigin origin, FlightController flight, ModelLibrary models, PointLights lights, GasMotions motions) {

        _simulation = simulation;
        _origin = origin;
        _flight = flight;
        _models = models;
        _lights = lights;
        _motions = motions;

    }

    public bool Any { get; private set; }

    public ReadOnlySpan<GpuPlasma> Plasmas => _plasmas;

    public bool Glows(int slot) => _slots[slot].Lit;

    // Projections of the body as the oncoming air sees it and as it looks from behind, in pairs.
    public ReadOnlySpan<float4x4> Views => _views;

    // Metres across a texel of a slot's maps.
    public float Texel(int slot) => 2 * _plasmas[slot].Across.W / MapWidth;

    public void Update(double deltaTime) {

        _run = (_run + Rush * deltaTime) % 1e5;
        _frame++;
        Any = false;

        foreach (var slot in _slots) {

            slot.Lit = false;

        }

        foreach (var vessel in _simulation.Vessels) {

            var (hot, cool) = Glow(vessel.Environment.Air.Density, vessel.Environment.AirSpeed);

            if (hot + cool > Faintest && Find(vessel.Id) is var index and >= 0) {

                Shroud(vessel, index, (float)hot, (float)cool, deltaTime);
                Any = true;

            }

        }

        foreach (var slot in _slots) {

            slot.Vessel = slot.Lit ? slot.Vessel : -1;

        }

    }

    // cd/m2 through the layer at its thickest, from gas fresh through the shock and from gas that has cooled.
    public static (double Hot, double Cool) Glow(double density, double speed) {

        if (density < FirstAir) {

            return (0, 0);

        }

        var air = density / FullAir;
        var depth = air / Math.Pow(1 + air, 0.9) * Smooth(Math.Log(density / FirstAir) / Math.Log(SetAir / FirstAir));
        var fast = speed / EntrySpeed;

        return (HotLight * depth * Math.Pow(fast, HotPower), CoolLight * depth * Math.Pow(fast, CoolPower));

    }

    // Of air fresh through the shock: nitrogen's red bands give way to its ions' violet as the air thickens, all the way by 75 km.
    private static float3 Nitrogen(double density) => float3.Lerp(Coral, Violet, (float)Math.Min(density / IonAir, 1));

    // Of gas that has cooled: crimson high up, tan where the air is thick enough to stay hot and dusty with soot.
    private static float3 Cooled(double density) => float3.Lerp(Crimson, Amber, (float)Smooth(Math.Log(density / 2e-5) / Math.Log(12)));

    private int Find(int vessel) {

        var free = -1;

        for (var i = 0; i < MaxPlasmas; i++) {

            if (_slots[i].Vessel == vessel) {

                return i;

            }

            free = free < 0 && _slots[i].Vessel < 0 ? i : free;

        }

        if (free >= 0) {

            _slots[free].Vessel = vessel;
            _slots[free].Fresh = true;

        }

        return free;

    }

    private void Shroud(Vessel vessel, int index, float hot, float cool, double deltaTime) {

        var slot = _slots[index];
        var gas = SpaceMath.ToFloat(-vessel.Environment.AirVelocity / vessel.Environment.AirSpeed);

        Measure(vessel);

        if (_corners.Count == 0) {

            return;

        }

        slot.Lit = true;

        var across = Lengthwise(vessel, slot, gas, deltaTime);
        var beside = float3.Cross(gas, across);
        var low = new float3(float.MaxValue);
        var high = new float3(float.MinValue);

        foreach (var corner in _corners) {

            var place = new float3(float3.Dot(corner, across), float3.Dot(corner, beside), float3.Dot(corner, gas));

            low = float3.Min(low, place);
            high = float3.Max(high, place);

        }

        var middle = (low + high) * 0.5f;
        var reach = (high - low) * 0.5f;
        var girth = MathF.Min(reach.X, reach.Y);
        var margin = girth * Margin + Rim;
        var texel = MathF.Max((reach.X + margin) * 2 / MapWidth, (reach.Y + margin) * 2 / MapHeight);
        var half = new float2(texel * MapWidth, texel * MapHeight) * 0.5f;
        var depth = reach.Z + Rim;
        var center = across * middle.X + beside * middle.Y + gas * middle.Z;
        var density = vessel.Environment.Air.Density;
        var local = _origin.ToLocal(vessel.Position) + center;
        var fresh = Nitrogen(density) * hot;
        var cooled = Cooled(density) * cool;

        _plasmas[index] = new GpuPlasma {

            Center = new float4(local, reach.Z + girth * WakeLength),
            Gas = new float4(gas, depth),
            Across = new float4(across, half.X),
            Beside = new float4(beside, half.Y),
            Hot = new float4(fresh, (float)(1 / (1 + density / SoftAir))),
            Cool = new float4(cooled, (float)_run),

        };

        Remember(slot, index, center, gas, across, beside, half, deltaTime);
        Look(index, local, gas, across, beside, half, depth);

        var front = local - gas * reach.Z;

        _motions.Track(vessel.Id, MotionSource, front, gas, reach.X + margin, 0.03f, _plasmas[index].Center.W + reach.Z);

        // Larger than the gap to the skin, so the glow lies evenly over it.
        _lights.Add(front - gas * LightGap, 12, (fresh + cooled) * (FrontLight / (float)HotLight), shadowless: true);
        _lights.Add(local + gas * (reach.Z + LightGap * 1.4f), 12, (fresh + cooled) * (BackLight / (float)HotLight), shadowless: true);

    }

    // Corners of the boxes round everything the vessel is drawn from, from its origin in world axes.
    private void Measure(Vessel vessel) {

        _corners.Clear();

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s]) {

                Enclose(vessel, _flight.StageModel(vessel.Vehicle, s), new double3(0, vessel.Vehicle.Stages[s].Base, 0), doubleQuat.Identity);

            }

        }

        for (var p = 0; p < vessel.Parts.Length; p++) {

            if (vessel.Parts[p]) {

                Enclose(vessel, _flight.PartModel(vessel.Vehicle, p), vessel.PartPoses[p].Position, vessel.PartPoses[p].Rotation);

            }

        }

    }

    private void Enclose(Vessel vessel, int model, double3 position, doubleQuat rotation) {

        if (!_models.TryGetBounds(model, out var min, out var max)) {

            return;

        }

        for (var i = 0; i < 8; i++) {

            var corner = new double3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);

            _corners.Add(SpaceMath.ToFloat(vessel.Rotation * (position + rotation * corner)));

        }

    }

    // The way across the gas the body is longest. Seen end on it has none, and the maps then turn with the body.
    private float3 Lengthwise(Vessel vessel, Slot slot, float3 gas, double deltaTime) {

        var kept = slot.Fresh ? float3.UnitY : SpaceMath.ToFloat(vessel.Rotation * slot.Along);

        kept -= gas * float3.Dot(kept, gas);
        kept = float3.Normalize(kept.LengthSquared() > 1e-4f ? kept : float3.Cross(gas, MathF.Abs(gas.Y) < 0.9f ? float3.UnitY : float3.UnitX));

        var side = float3.Cross(gas, kept);
        var mean = float2.Zero;

        foreach (var corner in _corners) {

            mean += new float2(float3.Dot(corner, kept), float3.Dot(corner, side)) / _corners.Count;

        }

        var even = 0.0f;
        var skew = 0.0f;
        var all = 0.0f;

        foreach (var corner in _corners) {

            var x = float3.Dot(corner, kept) - mean.X;
            var y = float3.Dot(corner, side) - mean.Y;

            even += x * x - y * y;
            skew += 2 * x * y;
            all += x * x + y * y;

        }

        var longer = MathF.Sqrt(even * even + skew * skew) / MathF.Max(all, 1e-6f);
        var pull = slot.Fresh ? 1 : 1 - Math.Exp(-deltaTime * Turning * longer * longer);
        var turn = 0.5f * MathF.Atan2(skew, even) * (float)pull;
        var across = kept * MathF.Cos(turn) + side * MathF.Sin(turn);

        slot.Along = doubleQuat.Conjugate(vessel.Rotation) * SpaceMath.ToDouble(across);

        return across;

    }

    private void Remember(Slot slot, int index, float3 center, float3 gas, float3 across, float3 beside, float2 half, double deltaTime) {

        ref var plasma = ref _plasmas[index];

        if (slot.Fresh) {

            (slot.Center, slot.Gas, slot.Across, slot.Beside, slot.Half) = (center, gas, across, beside, half);

        }

        var offset = center - slot.Center;
        var share = slot.Fresh ? 1 : (float)(1 - Math.Exp(-deltaTime / Settling));

        plasma.Before0 = new float4(float3.Dot(across, slot.Across) * half.X, float3.Dot(beside, slot.Across) * half.Y, float3.Dot(offset, slot.Across), 0) / slot.Half.X;
        plasma.Before1 = new float4(float3.Dot(across, slot.Beside) * half.X, float3.Dot(beside, slot.Beside) * half.Y, float3.Dot(offset, slot.Beside), 0) / slot.Half.Y;
        plasma.Before0.W = -float3.Dot(offset, gas);
        plasma.Before1.W = share;

        (slot.Center, slot.Gas, slot.Across, slot.Beside, slot.Half) = (center, gas, across, beside, half);
        slot.Fresh = false;

    }

    // Reverse-Z both ways: the surface the gas meets first is nearest in one, the one it leaves last in the other.
    private void Look(int index, float3 local, float3 gas, float3 across, float3 beside, float2 half, float depth) {

        // Shifted by parts of a texel from frame to frame, so that the settled maps are smooth along edges.
        var shift = new float2(Halton(_frame % 16 + 1, 2) - 0.5f, Halton(_frame % 16 + 1, 3) - 0.5f) * new float2(2.0f / MapWidth, 2.0f / MapHeight);
        var x = across / half.X;
        var y = beside / half.Y;

        for (var i = 0; i < 2; i++) {

            var z = gas * ((i == 0 ? -0.5f : 0.5f) / depth);

            float4x4 view;

            view.X = new float4(x.X, y.X, z.X, 0);
            view.Y = new float4(x.Y, y.Y, z.Y, 0);
            view.Z = new float4(x.Z, y.Z, z.Z, 0);
            view.W = new float4(shift.X - float3.Dot(local, x), shift.Y - float3.Dot(local, y), 0.5f - float3.Dot(local, z), 1);

            _views[index * 2 + i] = view;

        }

    }

    private static float Halton(int index, int radix) {

        var share = 1.0f;
        var sum = 0.0f;

        for (var i = index; i > 0; i /= radix) {

            share /= radix;
            sum += share * (i % radix);

        }

        return sum;

    }

    private static double Smooth(double x) {

        x = Math.Clamp(x, 0, 1);

        return x * x * (3 - 2 * x);

    }

    // A colour at a luminance of 1.
    private static float3 Even(float r, float g, float b) => new float3(r, g, b) / (0.2126f * r + 0.7152f * g + 0.0722f * b);

}
