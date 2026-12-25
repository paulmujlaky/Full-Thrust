using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight.Exhaust;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Entry;

// Mirrors Plasma in Shaders/plasma_common.glsl (std430, 128 bytes). Light is in cd/m2 for each metre looked through.
[StructLayout(LayoutKind.Sequential)]
public struct GpuPlasma {

    // xyz render-local middle of the body, w how far downstream of it the wake shows.
    public float4 Center;

    // xyz the way the gas runs, w how thick the hot layer stands, 1 at the height of an entry.
    public float4 Gas;

    // xyz the way across the gas the body is longest, w half of all there is to see that way.
    public float4 Across;

    // x reach upstream of the middle, y half of all there is to see the third way, z metres the gas has run.
    public float4 Extent;

    // rgb just behind the shock, over the skin, and in the wake.
    public float4 Shock;
    public float4 Layer;
    public float4 Wake;

    // First and count of its hulls, then of its strips.
    public int4 Runs;

}

// A body seen from upstream as a rounded bar: xyz render-local ends and w its radius at each. The wake hangs from it.
[StructLayout(LayoutKind.Sequential)]
public struct GpuPlasmaStrip {

    public float4 From;
    public float4 To;

}

// The glowing gas about whatever falls through the air fast enough.
public sealed class PlasmaSystem {

    // Mirrored in Shaders/plasma_common.glsl.
    public const int MaxPlasmas = 4;
    public const int MaxStrips = 32;
    public const int MaxHulls = 64;

    // Tells the plasma's cone of motion from the exhausts of the same vessel.
    private const int MotionSource = 100;

    // Flux on the hull at which it is at its brightest, and the share of that light below which there is nothing to see.
    private const double FullFlux = 220_000;
    private const double Faintest = 0.002;

    // Speeds between which the shocked air grows hot enough to shine.
    private const double DarkSpeed = 1900;
    private const double BrightSpeed = 5200;

    // Air this thin no longer holds a sharp shock, and the layer swells.
    private const double ThinAir = 1.2e-5;

    // Densities, near 95 and 68 km, between which its colour turns.
    private const double VioletAir = 1.2e-6;
    private const double OrangeAir = 1e-4;

    // cd/m2 per metre at the height of an entry.
    private const float ShockLight = 4e3f;
    private const float LayerLight = 5e3f;
    private const float WakeLight = 1.5e3f;

    // Candela of the lights that stand in for the glow before and behind the body, and how far off they hang.
    private const float FrontLight = 2.6e6f;
    private const float BackLight = 6e5f;
    private const float LightGap = 9;

    // Metres of wake to a metre across the body.
    private const float WakeLength = 26;

    // Metres a second the patterns in the gas run past: far slower than the gas, or no two frames would share any.
    private const double Rush = 260;

    private static readonly float3 Violet = Even(0.68f, 0.45f, 1.0f);
    private static readonly float3 Blush = Even(1.0f, 0.60f, 0.66f);
    private static readonly float3 Pink = Even(1.0f, 0.52f, 0.72f);
    private static readonly float3 Amber = Even(1.0f, 0.57f, 0.31f);
    private static readonly float3 Rose = Even(0.95f, 0.45f, 0.73f);
    private static readonly float3 Ember = Even(1.0f, 0.46f, 0.28f);

    private readonly FlightSimulation _simulation;
    private readonly FloatingOrigin _origin;
    private readonly ExhaustSystem _exhaust;
    private readonly PointLights _lights;

    private readonly GpuPlasma[] _plasmas = new GpuPlasma[MaxPlasmas];
    private readonly GpuPlasmaStrip[] _strips = new GpuPlasmaStrip[MaxStrips];
    private readonly GpuHullSdf[] _hulls = new GpuHullSdf[MaxHulls];

    private int _strips0;
    private int _hulls0;
    private double _run;

    public PlasmaSystem(FlightSimulation simulation, FloatingOrigin origin, ExhaustSystem exhaust, PointLights lights) {

        _simulation = simulation;
        _origin = origin;
        _exhaust = exhaust;
        _lights = lights;

    }

    public int StepCount { get; set; } = 30;

    public int Count { get; private set; }

    public ReadOnlySpan<GpuPlasma> Plasmas => _plasmas.AsSpan(0, Count);

    public ReadOnlySpan<GpuPlasmaStrip> Strips => _strips.AsSpan(0, _strips0);

    public ReadOnlySpan<GpuHullSdf> Hulls => _hulls.AsSpan(0, _hulls0);

    // After the exhaust's update, which poses the hulls.
    public void Update(double deltaTime) {

        Count = 0;
        _strips0 = 0;
        _hulls0 = 0;
        _run = (_run + Rush * deltaTime) % 1e5;

        foreach (var vessel in _simulation.Vessels) {

            var share = Brightness(vessel);

            if (share > Faintest && Count < MaxPlasmas) {

                Shroud(vessel, (float)share);

            }

        }

    }

    // Share of the light at the height of an entry.
    public static double Brightness(Vessel vessel) {

        var fast = Math.Clamp((vessel.Environment.AirSpeed - DarkSpeed) / (BrightSpeed - DarkSpeed), 0, 1);

        return Math.Pow(vessel.HeatFlux / FullFlux, 1.7) * fast * fast * (3 - 2 * fast);

    }

    private void Shroud(Vessel vessel, float share) {

        var strips = _strips0;
        var hulls = _hulls0;
        var gas = -vessel.Environment.AirVelocity / vessel.Environment.AirSpeed;

        AddHulls(vessel);
        AddStrips(vessel);

        if (_strips0 == strips) {

            return;

        }

        // Violet where the air is thin, then orange once it is thick enough to glow as one hot body.
        var ripe = Smooth((float)(Math.Log(Math.Max(vessel.Environment.Air.Density, 1e-9) / VioletAir) / Math.Log(OrangeAir / VioletAir)));
        var rarefied = (float)Math.Sqrt(ThinAir / Math.Max(vessel.Environment.Air.Density, 1e-9));
        var thickness = 1 + 1.6f * MathF.Min(rarefied, 2);
        var middle = Middle(strips, out var long3);
        var away = SpaceMath.ToFloat(gas);
        var across = long3 - away * float3.Dot(long3, away);

        across = float3.Normalize(across.LengthSquared() > 1e-4f ? across : float3.Cross(away, MathF.Abs(away.Y) < 0.9f ? float3.UnitY : float3.UnitX));

        var beside = float3.Cross(across, away);
        var reach = float3.Zero;
        var girth = 0.0f;

        for (var i = strips; i < _strips0; i++) {

            foreach (var end in (ReadOnlySpan<float4>)[_strips[i].From, _strips[i].To]) {

                var offset = end.XYZ - middle;

                reach = float3.Max(reach, new float3(-float3.Dot(offset, away), MathF.Abs(float3.Dot(offset, across)), MathF.Abs(float3.Dot(offset, beside))) + new float3(end.W));
                girth = MathF.Max(girth, end.W);

            }

        }

        var margin = 1.2f + girth * 0.55f * thickness;
        var wake = WakeLength * girth * (0.35f + 0.65f * Smooth(share / 0.5f));

        _plasmas[Count++] = new GpuPlasma {

            Center = new float4(middle, wake),
            Gas = new float4(away, thickness),
            Across = new float4(across, reach.Y + margin),
            Extent = new float4(reach.X + margin, reach.Z + margin, (float)_run, 0),
            Shock = new float4(float3.Lerp(Violet, Blush, ripe * 0.8f) * (ShockLight * share), 0),
            Layer = new float4(float3.Lerp(Pink, Amber, ripe) * (LayerLight * share), 0),
            Wake = new float4(float3.Lerp(Rose, Ember, ripe) * (WakeLight * share), 0),
            Runs = new int4(hulls, _hulls0 - hulls, strips, _strips0 - strips),

        };

        _exhaust.Motions.Track(vessel.Id, MotionSource, middle - away * reach.X, away, reach.Y + margin, 0.03f, reach.X + wake);

        var glow = float3.Lerp(Pink, Amber, ripe) * share;

        // Larger than the gap to the skin, so the glow lies evenly over it.
        _lights.Add(middle - away * (girth + LightGap), 12, glow * FrontLight, shadowless: true);
        _lights.Add(middle + away * (girth + LightGap * 1.4f), 12, float3.Lerp(Rose, Ember, ripe) * (share * BackLight), shadowless: true);

    }

    private void AddHulls(Vessel vessel) {

        var (first, count) = _exhaust.HullsOf(vessel);

        count = Math.Min(count, MaxHulls - _hulls0);
        _exhaust.Hulls.Slice(first, count).CopyTo(_hulls.AsSpan(_hulls0));
        _hulls0 += count;

    }

    private void AddStrips(Vessel vessel) {

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (!vessel.Stages[s]) {

                continue;

            }

            var stage = vessel.Vehicle.Stages[s];
            var radius = stage.Radius;
            var shoulder = stage.Top - stage.Data.NoseLength * 0.9;

            AddStrip(vessel, new double3(0, stage.Base + radius * 0.5, 0), new double3(0, shoulder, 0), radius, radius);

            if (stage.Data.NoseLength > 0) {

                AddStrip(vessel, new double3(0, shoulder, 0), new double3(0, stage.Top - radius * 0.4, 0), radius, radius * 0.35);

            }

        }

        for (var p = 0; p < vessel.Parts.Length; p++) {

            if (!vessel.Parts[p] || vessel.Vehicle.Parts[p].Data.Surface is not { } surface) {

                continue;

            }

            var pose = vessel.PartPoses[p];
            var middle = pose.Position + pose.Rotation * VehicleDefinition.Vector(surface.Center, "center");
            var hinge = vessel.Vehicle.Parts[p].Steer is { } motion ? pose.Rotation * double3.Normalize(VehicleDefinition.Vector(motion.Axis, "axis")) : pose.Rotation * double3.UnitY;
            var width = Math.Sqrt(surface.Area) * 0.32;

            AddStrip(vessel, middle - hinge * (surface.Area / (width * 4) - width), middle + hinge * (surface.Area / (width * 4) - width), width, width);

        }

    }

    private void AddStrip(Vessel vessel, double3 from, double3 to, double near, double far) {

        if (_strips0 == MaxStrips) {

            return;

        }

        _strips[_strips0++] = new GpuPlasmaStrip {

            From = new float4(_origin.ToLocal(vessel.Position + vessel.Rotation * from), (float)near),
            To = new float4(_origin.ToLocal(vessel.Position + vessel.Rotation * to), (float)far),

        };

    }

    // The middle of the vessel's strips and the way they run on the whole.
    private float3 Middle(int first, out float3 along) {

        var low = _strips[first].From.XYZ;
        var high = _strips[first].To.XYZ;

        along = high - low;

        for (var i = first + 1; i < _strips0; i++) {

            var to = _strips[i].To.XYZ;

            if (float3.Dot(to - high, along) > 0) {

                high = to;

            }

        }

        along = high - low;

        return (low + high) * 0.5f;

    }

    private static float Smooth(float x) {

        x = Math.Clamp(x, 0, 1);

        return x * x * (3 - 2 * x);

    }

    // A colour at a luminance of 1.
    private static float3 Even(float r, float g, float b) => new float3(r, g, b) / (0.2126f * r + 0.7152f * g + 0.0722f * b);

}
