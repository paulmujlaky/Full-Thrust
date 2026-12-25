using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Effects;

public enum VaporKind {

    // Round the hull or a part of it as the air speeds past, a wake torn off one, or the core of a vortex.
    Shell,
    Wake,
    Rope,

}

// Mirrors Vapor in Shaders/vapor_common.glsl (std430, 128 bytes).
[StructLayout(LayoutKind.Sequential)]
public struct GpuVapor {

    // xyz render-local place the air speeds up at, w radius of what it goes round.
    public float4 OriginRadius;

    // xyz unit way the air goes, w metres until the cloud ends.
    public float4 AxisLength;

    // xyz unit across it, away from the hull, w farthest the cloud reaches from the axis.
    public float4 RightReach;

    // x suction over what the air needs to cloud; of a shell, y power it falls outward with, z metres to the shock, w metres the shock takes.
    public float4 Suction;

    // x extinction per metre, which a shell gains with each metre the air goes on; y how far the shock leans back per metre outward, z seed, w how far the noise has slid, in its own lengths.
    public float4 Look;

    // xyz render-space lee side by how much more it clouds, w kind.
    public float4 Lee;

    // x how streaky, y how much of the way round a shell is whole, or share of the time a wake bursts; w a shell's most extinction per metre.
    public float4 Torn;

    // Of a shell: metres x upstream to the point of the nose, y over which the pressure falls and z over which it comes back; w how far the first wave leans back per metre outward.
    public float4 Fall;

}

// A shock standing off a vessel, for the light it bends: a cone from its apex along the way the air goes.
public readonly record struct ShockFront(float3 Apex, float3 Axis, float Slope, float From, float Length, float Strength);

// What the air does round vessels that fly through it fast: the cloud that forms where its pressure falls, and shocks.
public sealed class AeroSystem {

    public const int MaxVolumes = 48;
    public const int MaxShocks = 12;

    // Most cones in GasMotions that one vessel takes.
    private const int MostFollowed = 3;

    // Optical depth below which a cloud is too faint to follow.
    private const double FollowedDepth = 0.2;

    private const double ThinnestAir = 0.015;

    // Radii the air turns over for behind a part, while its droplets grow.
    private const double WakeStay = 10;

    // Behind a hull it has mixed with the dry air beside it.
    private const double HollowShare = 0.3;

    // Most optical depth of a cloud on the way down, where low, warm air holds water enough to hide the fins and the hull.
    private const double FallingDepth = 1.6;

    // By how much air that has sped up round a hull outruns the vessel, in Mach numbers.
    private const double SpedUp = 0.28;

    private const double FaintestCloud = 0.004;

    // Metres a second at which lumps are drawn going by: at the air's own speed they would go too far between frames to be followed.
    private const double SeenSpeed = 50;

    // Lengths of the noise a second at which streaks round the hull change: they hang on what sheds them.
    private const double StreakChange = 0.3;

    // Metres of the noise's own length along the air; mirrors StreakLength in vapor_common.glsl.
    private const double StreakLength = 60;

    // Burnt methalox: its mass share of water, and joules a kilogram gives the air.
    private const double TrailWater = 0.49;
    private const double TrailHeat = 10.9e6;

    private readonly FlightSimulation _simulation;
    private readonly FloatingOrigin _origin;
    private readonly GasMotions _motions;

    private readonly GpuVapor[] _volumes = new GpuVapor[MaxVolumes];
    private readonly List<AirflowStation> _stations = [];

    // Metres down the hull with cloud worth following, and how far it stands out from the axis.
    private readonly record struct Stretch(AirflowSite Site, double From, double To, double Reach);

    private readonly List<Stretch> _stretches = [];

    public AeroSystem(FlightSimulation simulation, FloatingOrigin origin, GasMotions motions) {

        _simulation = simulation;
        _origin = origin;
        _motions = motions;

    }

    public AirColumn Air { get; set; }

    public List<ShockFront> Shocks { get; } = new(MaxShocks);

    public ReadOnlySpan<GpuVapor> Volumes => _volumes.AsSpan(0, VolumeCount);

    public int VolumeCount { get; private set; }

    public void Update(double time) {

        VolumeCount = 0;
        Shocks.Clear();

        foreach (var vessel in _simulation.Vessels) {

            var environment = vessel.Environment;

            if (environment.Air.Density < ThinnestAir || environment.Mach < 0.12 || vessel.IsDebris) {

                continue;

            }

            Airflow.Stations(vessel, _stations);

            var flow = Airflow.Of(vessel);
            var axis = new double3(0, flow.NoseFirst ? -1 : 1, 0);

            _stretches.Clear();
            Condense(vessel, flow, axis, time);
            Follow(vessel, axis);

            if (environment.Mach > 1.01) {

                Shock(vessel, flow);

            }

        }

    }

    // Share of the longest life the exhaust's trail has where a vessel is, longer in moist air; 0 where it does not freeze into one.
    public double TrailLife(Vessel vessel) {

        var environment = vessel.Environment;

        if (vessel.Thrust <= 0 || environment.Air.IsVacuum) {

            return 0;

        }

        var humidity = Air.HumidityAt(environment.Altitude);
        var warmest = AirPhysics.TrailTemperature(environment.Air.Pressure, humidity, TrailWater, TrailHeat);

        return environment.Air.Temperature - AirPhysics.Freezing < warmest ? Math.Clamp(0.45 + humidity, 0, 1) : 0;

    }

    // axis runs down the hull the way the air goes, in the vessel's own frame.
    private void Condense(Vessel vessel, in Airflow flow, double3 axis, double time) {

        var environment = vessel.Environment;
        var mach = environment.Mach;
        var celsius = Air.TemperatureAt(environment.Altitude, environment.Air.Temperature - AirPhysics.Freezing);
        var vacuum = Airflow.Vacuum(mach);
        var up = double3.Normalize(-environment.Gravity);

        foreach (var station in _stations) {

            if (VolumeCount == MaxVolumes || station.Suction <= 0.01) {

                continue;

            }

            // Each part of a long hull is in air of its own, and none of it is steady.
            var world = vessel.Position + vessel.Rotation * station.Position;
            var seed = station.Position.Y * 0.137 + station.Outward.X * 0.31 + station.Outward.Z * 0.17;
            var humidity = Air.HumidityAt(environment.Altitude + double3.Dot(vessel.Rotation * (station.Position - vessel.Mass.CenterOfMass), up));
            var needed = AirPhysics.CloudingSuction(mach, celsius, humidity);
            var suction = Math.Min(station.Suction * (1 + 0.10 * Flutter(time * 9 + seed * 50) + 0.07 * Flutter(time * 23 + seed * 90)), 0.92 * vacuum);
            var excess = suction / Math.Max(needed, 0.01);

            // Gusts of moister air cloud over a little before the rest does.
            if (excess < 0.85) {

                continue;

            }

            // A core is too thin a thread for a gust to show in.
            var moist = station.Site == AirflowSite.Tip ? humidity : Math.Min(humidity * 1.12, 1);
            var water = AirPhysics.CloudWater(mach, celsius, moist, environment.Air.Pressure, suction);
            var droplets = AirPhysics.CloudDroplets(mach, celsius, moist, suction);
            var densest = AirPhysics.CloudExtinction(water, droplets);

            if (densest < FaintestCloud) {

                continue;

            }

            // The shock ahead of a flat end slows the air: it goes round the edge at about the speed of sound.
            var speed = station.Site == AirflowSite.Engines ? Math.Min(environment.AirSpeed, environment.Air.SpeedOfSound) : environment.AirSpeed;
            var growth = AirPhysics.CloudGrowth(water, droplets, celsius, environment.Air.Pressure, speed);

            // What sheds a wake is a part, or an end, that the air cannot follow.
            var volume = station.Site switch {

                AirflowSite.Tip => Rope(station, flow, excess),
                AirflowSite.Wake => Wake(station, flow, excess, mach),
                AirflowSite.Fin or AirflowSite.Flap when !flow.NoseFirst => Wake(station, flow, excess, mach),
                AirflowSite.Fin or AirflowSite.Flap => Shell(station, flow.Downstream, Aside(station, flow), excess, mach, 0.6),
                AirflowSite.Shoulder => Shell(station, axis, new float3(1, 0, 0), excess, mach, 0.75),
                _ => Shell(station, axis, new float3(1, 0, 0), excess, mach, 0.6),

            };

            var shell = (int)volume.Lee.W == (int)VaporKind.Shell;
            var gone = station.Site == AirflowSite.Tip ? 0.5 * volume.AxisLength.W : shell ? station.Fall + station.Shock : WakeStay * station.Radius;
            var clearest = flow.NoseFirst ? densest : Math.Min(densest, FallingDepth / (station.Radius * (shell ? 1 : 2)));
            var extinction = Math.Min(Math.Min(densest, growth * gone) * (station.Site == AirflowSite.Wake ? HollowShare : 1), clearest);

            if (extinction * station.Radius * Math.Clamp(excess - 1, 0, 1) > FollowedDepth) {

                var place = double3.Dot(station.Position, axis);
                var aside = (station.Position - axis * place).Length();

                // A wake thins out well before its end, and a shell towards its rim.
                _stretches.Add(new Stretch(station.Site, place - 0.5 * (shell ? station.Fall : station.Radius), place + (shell ? 1 : 0.7) * volume.AxisLength.W, aside + (shell ? 0.6 : 0.8) * volume.RightReach.W));

            }

            var lean = Math.Clamp(Math.Sin(flow.AngleOfAttack) * 2.2, 0, 0.7);

            volume.OriginRadius = new float4(_origin.ToLocal(world), (float)station.Radius);
            volume.AxisLength = new float4(Turned(vessel, volume.AxisLength), volume.AxisLength.W);
            volume.RightReach = new float4(Turned(vessel, volume.RightReach), volume.RightReach.W);
            volume.Look = new float4((float)(shell ? growth / Math.Max(excess - 1, 0.25) : extinction), volume.Look.Y, (float)(seed - Math.Floor(seed)), (float)(time * (shell ? StreakChange : SeenSpeed / StreakLength) % 1));
            volume.Torn.W = (float)clearest;
            volume.Lee = new float4(Turned(vessel, new float4(SpaceMath.ToFloat(flow.Windward * -lean), 0)), volume.Lee.W);

            _volumes[VolumeCount++] = volume;

        }

    }

    private static GpuVapor Shell(in AirflowStation station, double3 axis, float3 right, double excess, double mach, double whole) {

        // Sideways, a disturbance dies away most slowly at the speed of sound, where it cannot run ahead.
        var sonic = Math.Exp(-Math.Pow((mach - 1) / 0.09, 2));
        var fade = double.Lerp(mach > 1 ? 2.8 : 2.4, 0.95, sonic);
        var radius = station.Radius;

        // Waves lie back to the Mach angle: further in the air that has sped up than where the shock stands.
        var last = Math.Sqrt(Math.Max(mach * mach - 1, 0));
        var first = Math.Sqrt(Math.Max((mach + SpedUp) * (mach + SpedUp) - 1, 0.1));

        // No shock ends a cloud cleanly once the air is well past the speed of sound.
        var soft = double.Lerp(0.15, 1.2 * radius, AirPhysics.SmoothStep(1.12, 1.5, mach));
        var widest = (station.Shock + soft + station.Fall) / (first - last);
        var away = Math.Min(radius * Math.Clamp(Math.Pow(excess * 1.5, 1 / fade) - 1, 0.1, 2.6), widest);
        var length = station.Shock + away * (last + 0.13) + soft + 0.4 * radius;

        return new GpuVapor {

            AxisLength = new float4(SpaceMath.ToFloat(axis), (float)Math.Min(length, 11 * radius)),
            RightReach = new float4(right, (float)(radius + away)),
            Suction = new float4((float)excess, (float)fade, (float)station.Shock, (float)soft),
            Look = new float4(0, (float)last, 0, 0),
            Lee = new float4(0, 0, 0, (float)VaporKind.Shell),
            Torn = new float4(0.8f, (float)whole, 0, 0),
            Fall = new float4((float)station.Nose, (float)station.Fall, (float)station.Recovery, (float)first),

        };

    }

    private static GpuVapor Wake(in AirflowStation station, in Airflow flow, double excess, double mach) {

        var hollow = station.Site == AirflowSite.Wake;
        var fast = hollow ? 1 : AirPhysics.SmoothStep(1.12, 1.5, mach);
        var full = station.Radius * (hollow ? 5.5 : Math.Clamp(3 + 3 * Math.Log(excess + 1), 4, 13));
        var length = double.Lerp(station.Shock + 1.5, full, Math.Max(fast, station.Site == AirflowSite.Fin ? 0.6 : 0));

        return new GpuVapor {

            AxisLength = new float4(SpaceMath.ToFloat(flow.Downstream), (float)length),
            RightReach = new float4(Aside(station, flow), (float)(station.Radius * (1.5 + 0.35 * Math.Log(excess + 1)) + 0.12 * length)),
            Suction = new float4((float)excess, 0, 0, 0),
            Lee = new float4(0, 0, 0, (float)VaporKind.Wake),
            Torn = new float4(1, (float)Math.Clamp(0.35 + 0.05 * excess, 0, 0.75), 0, 0),

        };

    }

    private static GpuVapor Rope(in AirflowStation station, in Airflow flow, double excess) {

        // A core fills slowly, so the cloud in it ends where it no longer pulls hard enough.
        var length = Math.Clamp(9 * Math.Log(excess + 0.3), 2, 24);

        return new GpuVapor {

            AxisLength = new float4(SpaceMath.ToFloat(flow.Downstream), (float)length),
            RightReach = new float4(Aside(station, flow), (float)(station.Radius * 4 + 0.05 * length)),
            Lee = new float4(0, 0, 0, (float)VaporKind.Rope),

        };

    }

    // Cones held close round what clouds over, for weather seen through one would be taken to move with the hull.
    private void Follow(Vessel vessel, double3 axis) {

        _stretches.Sort((a, b) => a.From.CompareTo(b.From));

        var followed = 0;

        for (var i = 0; i < _stretches.Count && followed < MostFollowed; followed++) {

            var stretch = _stretches[i++];

            while (i < _stretches.Count && _stretches[i].From < stretch.To) {

                stretch = stretch with { To = Math.Max(stretch.To, _stretches[i].To), Reach = Math.Max(stretch.Reach, _stretches[i].Reach) };
                i++;

            }

            var start = vessel.Position + vessel.Rotation * (axis * stretch.From);

            _motions.Track(vessel.Id, GasMotions.AeroSource + (int)stretch.Site, _origin.ToLocal(start), SpaceMath.ToFloat(vessel.Rotation * axis), (float)stretch.Reach, 0, (float)(stretch.To - stretch.From));

        }

    }

    private void Shock(Vessel vessel, in Airflow flow) {

        var environment = vessel.Environment;
        var mach = environment.Mach;
        var stages = vessel.Vehicle.Stages;
        var bottom = vessel.LowestStage;
        var top = vessel.HighestStage;
        var downstream = vessel.Rotation * flow.Downstream;
        var strength = Math.Sqrt(environment.Air.Density / EngineDefinition.SeaLevelDensity) * AirPhysics.SmoothStep(1.01, 1.15, mach) * Math.Pow(mach, -0.35);

        // Tangent of the Mach angle: what runs out from the hull at the speed of sound while the air goes by faster.
        var slope = 1 / Math.Sqrt(mach * mach - 1);
        var radius = stages[bottom].Radius;
        var axis = stages[bottom].Axis;

        if (flow.NoseFirst) {

            Stand(vessel.Crown?.Top ?? stages[top].Top, 0.3, 1);

            for (var s = 0; s < stages.Length; s++) {

                if (vessel.Aside(s)) {

                    axis = stages[s].Axis;
                    Stand(stages[s].Top, 0.3, 0.8);
                    axis = stages[bottom].Axis;

                }

            }

        } else {

            // A flat end pushes its shock ahead of it, wider than the hull.
            Stand(stages[bottom].Base - 0.35 * radius, radius * 1.25, 1.4);
            Stand(stages[top].Top, radius, 0.7);

        }

        var last = double.NaN;

        foreach (var station in _stations) {

            // Parts side by side share a cone.
            if (station.Site is AirflowSite.Shoulder or AirflowSite.Engines or AirflowSite.Wake or AirflowSite.Tip || Math.Abs(station.Position.Y - last) < 1) {

                continue;

            }

            last = station.Position.Y;

            Stand(last, station.Site == AirflowSite.Ring ? radius : radius + station.Radius, station.Site == AirflowSite.Fin ? 0.8 : 0.5);

        }

        void Stand(double y, double from, double share) {

            if (Shocks.Count == MaxShocks) {

                return;

            }

            var place = vessel.Position + vessel.Rotation * (axis + new double3(0, y, 0)) - downstream * (from / slope);

            Shocks.Add(new ShockFront(_origin.ToLocal(place), SpaceMath.ToFloat(downstream), (float)slope, (float)from, (float)(radius * 11), (float)(strength * share)));

        }

    }

    // Across the air, away from the hull where the part stands off it.
    private static float3 Aside(in AirflowStation station, in Airflow flow) {

        var across = station.Outward - flow.Downstream * double3.Dot(station.Outward, flow.Downstream);

        across = across.Length() > 0.05 ? across : double3.Cross(flow.Downstream, Math.Abs(flow.Downstream.Y) < 0.9 ? double3.UnitY : double3.UnitX);

        return SpaceMath.ToFloat(double3.Normalize(across));

    }

    private static double Flutter(double t) => 0.5 * (Math.Sin(t) + Math.Sin(t * 1.618 + 1.3));

    private static float3 Turned(Vessel vessel, float4 local) => SpaceMath.ToFloat(vessel.Rotation * new double3(local.X, local.Y, local.Z));

}
