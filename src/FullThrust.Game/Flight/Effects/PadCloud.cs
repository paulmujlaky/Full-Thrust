using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;

namespace FullThrust.Game.Flight.Effects;

[InlineArray(PadCloud.FlowSamples / 2)]
public struct PadFlows {

    private float4 _element;

}

// Mirrors PadState in Shaders/pad_cloud_common.glsl (std430), without the solid cells that follow it.
[StructLayout(LayoutKind.Sequential)]
public struct PadHeader {

    public float4 Center;
    public float4 Turn;
    public float4 Step;
    public float4 Exhaust;
    public float4 State;
    public float4 Wind;
    public float4 Folds;
    public float4 Drift;
    public float4 Trench;
    public float4 Solid;
    public PadFlows Flows;

}

// What works on the air over the launch pad nearest the camera: its water, the exhaust that beats on it, and the wind. The air itself moves on the GPU: Rendering/Effects/PadCloudRenderer.cs.
public sealed class PadCloud(FlightSimulation simulation, CelestialSystem bodies, FloatingOrigin origin) {

    // Mirrored in Shaders/pad_cloud_common.glsl.
    public const int CellsX = 80;
    public const int CellsY = 48;
    public const int CellsZ = 160;
    public const float CellSize = 7;
    public const int FlowSamples = 64;

    private const double FlowInterval = 0.1;

    public static readonly float3 Size = new float3(CellsX, CellsY, CellsZ) * CellSize;

    private const double Sight = 80_000;

    // Metres from which a vessel still fires at a pad.
    private const double FiredFrom = 600;

    // Largest step the air stays sensible over; warp beyond it clears it.
    private const double LongestStep = 0.25;

    // Seconds the last of the smoke hangs about for.
    private const double Linger = 420;

    // Newtons that count as a whole exhaust, and the metres over the mount from which one is spent on the way down.
    private const double FullExhaust = 5e7;
    private const double SpentHeight = 140;

    // How much farther down the exhaust of solid motors carries, thick as it is with smoke.
    private const double SolidCarries = 0.9;

    // How wide a column is as it leaves the bells, how much it widens each metre, and the radius of the opening in the mount.
    private const double ColumnRadius = 4.6;
    private const double ColumnSpread = 0.085;
    private const double Opening = 6.6;

    // Seconds over which a pad heats under exhaust and cools after it.
    private const double HeatTime = 2.5;
    private const double CoolTime = 24;

    // Metres a second that a bank of smoke climbs and runs outwards while exhaust feeds it, and the seconds it takes to come to rest.
    private const double BankClimb = 9;
    private const double BankRun = 20;
    private const double BankRest = 7;

    // How hard the water of a pad with a single system runs beside one that has several, and how fast it is thrown.
    private const float LoneFlow = 0.45f;
    private const float LoneReach = 0.55f;

    private readonly float2[] _flows = new float2[FlowSamples];

    private double _sinceFlow;
    private double _idle = Linger;
    private double _warmth;
    private double _pending;
    private bool _clear = true;

    private double2 _foldSpeed;
    private double2 _foldPlace;
    private double2 _blown;

    private double _blast;
    private double _through;
    private double _reach;
    private double3 _foot;
    private double _bells;
    private double _solid;

    private PadHeader _header;

    public LaunchPad? Pad { get; private set; }

    // Surface wind in world axes, m/s.
    public float3 Wind { get; set; }

    // Whether anything hangs over the pad, or is about to.
    public bool Active => Pad is not null && _idle < Linger;

    public bool Wet { get; private set; }

    public float3 Center => _header.Center.XYZ;

    public void Clear() {

        Array.Clear(_flows);

        _idle = Linger;
        _warmth = 0;
        _pending = 0;
        _clear = true;

    }

    public void Update(double deltaTime, double time, double3 camera) {

        var pad = Nearest(time, camera);

        if (pad != Pad || deltaTime > LongestStep) {

            Clear();
            Pad = pad;

        }

        if (pad is null) {

            return;

        }

        if (deltaTime > 0 && deltaTime <= LongestStep) {

            FeelExhaust(pad, time);

            _warmth += (_blast - _warmth) * (1 - Math.Exp(-deltaTime / (_blast > _warmth ? HeatTime : CoolTime)));
            _pending += deltaTime;

            DriftFolds(deltaTime);
            RunWater(pad, deltaTime);

            _idle = _blast > 0.02 || pad.Flow() > 0.02 ? 0 : _idle + deltaTime;

        }

        Describe(pad, time);

    }

    // Everything the shaders need, with the time that has passed since it was last taken.
    public PadHeader Take(out bool moved) {

        var header = _header;

        moved = _pending > 0 || _clear;
        header.Step.X = (float)Math.Min(_pending, LongestStep);
        header.Step.Y = _clear ? 1 : 0;
        _pending = 0;
        _clear = false;

        return header;

    }

    // One bit for each cell within the pad's solid parts.
    public static uint[] SolidCells(LaunchPad pad) {

        var cells = new uint[CellsX * CellsY * CellsZ / 32];
        var corner = new double3(-0.5 * CellsX, 0, -0.5 * CellsZ);

        // A slab fills whole words, so no two threads share one.
        Parallel.For(0, CellsZ, z => {

            for (var i = 0; i < CellsX * CellsY; i++) {

                var place = (corner + new double3(i % CellsX + 0.5, i / CellsX + 0.5, z + 0.5)) * CellSize;
                var solid = pad.InTrench(place) && place.Y < pad.Data.Trench!.HeightAt(place.Z) || pad.Strikes(place, 0);

                if (solid) {

                    var index = z * CellsX * CellsY + i;

                    cells[index >> 5] |= 1u << (index & 31);

                }

            }

        });

        return cells;

    }

    // The nearest pad, but rather one that still has smoke over it, and rather still the one closest under an engine that runs: pads stand side by side.
    private LaunchPad? Nearest(double time, double3 camera) {

        LaunchPad? nearest = null;
        var least = double.MaxValue;

        foreach (var pad in simulation.Pads) {

            var place = bodies.BodyFixedToWorld(pad.Body, pad.Center, time).Position;
            var distance = (place - camera).Length();

            if (!pad.Standing || pad.Data.Trench is null || distance > Sight) {

                continue;

            }

            var fired = simulation.Vessels.Where(v => v.Thrust > 0).Select(v => (v.Position - place).Length()).DefaultIfEmpty(double.MaxValue).Min();

            distance = fired < FiredFrom ? fired : distance + (pad == Pad && Active ? Sight : 2 * Sight);

            if (distance < least) {

                nearest = pad;
                least = distance;

            }

        }

        return nearest;

    }

    // The strongest exhaust that points down at the pad.
    private void FeelExhaust(LaunchPad pad, double time) {

        _blast = 0;

        var unturn = doubleQuat.Conjugate(pad.Frame) * doubleQuat.Conjugate(bodies[pad.Body].RotationAt(time));

        foreach (var vessel in simulation.Vessels) {

            if (vessel.Thrust <= 0 || vessel.Environment.Body != pad.Body || vessel.LowestStage < 0) {

                continue;

            }

            var bells = pad.ToPad(bodies.WorldToBodyFixed(pad.Body, vessel.Position + vessel.Rotation * vessel.Vehicle.Stages[vessel.LowestStage].Origin, time));
            var down = unturn * (vessel.Rotation * -double3.UnitY);
            var height = Math.Max(bells.Y - pad.Data.Height, 0);

            if (down.Y > -0.5 || height > SpentHeight * (1 + SolidCarries) * 2.5 || Math.Abs(bells.X) > 120 || Math.Abs(bells.Z) > 120) {

                continue;

            }

            var solid = SolidShare(vessel);
            var spent = SpentHeight * (1 + SolidCarries * solid);
            var power = Math.Min(Math.Sqrt(vessel.Thrust / FullExhaust), 1.2) * Math.Exp(-height * height / (spent * spent));

            if (power <= _blast) {

                continue;

            }

            _blast = power;
            _solid = solid;
            _bells = bells.Y;
            _foot = bells + down * ((pad.Data.Trench!.Deck - bells.Y) / down.Y);
            _reach = ColumnRadius + ColumnSpread * height;

            var narrow = Math.Min(Opening, _reach);
            var off = double.Hypot(_foot.X, _foot.Z);

            _through = pad.Data.Trench.Open ? 0 : Math.Clamp((Opening + _reach - off) / (2 * narrow), 0, 1) * narrow * narrow / (_reach * _reach);

        }

    }

    // Share of a vessel's exhaust that is smoke of solid motors.
    private static double SolidShare(Vessel vessel) {

        var solid = 0.0;

        for (var e = 0; e < vessel.Engines.Length; e++) {

            solid += vessel.Vehicle.Engines[e].Engine.Solid ? vessel.Engines[e].Thrust : 0;

        }

        return Math.Min(solid / vessel.Thrust * 1.6, 1);

    }

    private void DriftFolds(double deltaTime) {

        var ease = 1 - Math.Exp(-deltaTime / (_blast > 0.1 ? 1 : BankRest));

        _foldSpeed += (new double2(BankClimb, BankRun) * Math.Min(_blast, 1) - _foldSpeed) * ease;
        _foldPlace += _foldSpeed * deltaTime;
        _blown += new double2(_header.Wind.X, _header.Wind.Z) * deltaTime;

    }

    // The first of the pad's systems floods its trench and the last its deck; exhaust boils some of what they throw, and the rest runs on through a launch.
    private void RunWater(LaunchPad pad, double deltaTime) {

        var systems = pad.Data.Water.Count;
        var boiled = Math.Min(_blast, 1);
        var flow = systems > 0 ? new float2((float)(pad.Flow(0) * (1 - 0.6 * boiled)), (float)(pad.Flow(systems - 1) * (1 - 0.2 * boiled))) : float2.Zero;

        // One alone only pours into the trench, and leaves it as a torrent rather than in fountains.
        if (systems == 1) {

            flow = new float2(flow.X * (pad.Data.Trench!.Open ? 1 : LoneFlow), 0);

        }

        for (_sinceFlow += deltaTime; _sinceFlow >= FlowInterval; _sinceFlow -= FlowInterval) {

            Array.Copy(_flows, 0, _flows, 1, FlowSamples - 1);
            _flows[0] = flow;

        }

        Wet = false;

        foreach (var sample in _flows) {

            Wet |= sample.X > 0.02f || sample.Y > 0.02f;

        }

    }

    private void Describe(LaunchPad pad, double time) {

        var trench = pad.Data.Trench!;
        var turn = doubleQuat.Normalize(bodies[pad.Body].RotationAt(time) * pad.Frame);
        var turned = SpaceMath.ToFloat(turn);
        var wind = SpaceMath.ToFloat(doubleQuat.Conjugate(turn) * new double3(Wind.X, Wind.Y, Wind.Z));
        var steaming = _warmth * Math.Min(pad.Runoff * 2, 1) * (1 - Math.Min(_blast * 2, 1));

        _header = new PadHeader {

            Center = new float4(origin.ToLocal(bodies.BodyFixedToWorld(pad.Body, pad.Center, time).Position), (float)(time % 3600)),
            Turn = new float4(turned.X, turned.Y, turned.Z, turned.W),

            Step = new float4(0, 0, (float)_blast, (float)pad.Boiling()),
            Exhaust = new float4((float)_foot.X, (float)_foot.Z, (float)_reach, (float)_through),
            State = new float4((float)steaming, (float)trench.Deck, (float)_bells, (float)_sinceFlow),

            Wind = new float4(wind, pad.Data.Water.Count == 1 && !trench.Open ? LoneReach : 1),
            Folds = new float4((float)_foldPlace.X, (float)_foldPlace.Y, 0, 0),
            Drift = new float4((float)_foldSpeed.X, (float)_foldSpeed.Y, (float)_blown.X, (float)_blown.Y),
            Trench = new float4((float)trench.HalfWidth, (float)trench.HalfLength, (float)trench.Cover, (float)trench.Rim),
            Solid = new float4((float)_solid, trench.Open ? 1 : 0, 0, 0),

        };

        for (var i = 0; i < FlowSamples / 2; i++) {

            _header.Flows[i] = new float4(_flows[2 * i].X, _flows[2 * i].Y, _flows[2 * i + 1].X, _flows[2 * i + 1].Y);

        }

    }

}
