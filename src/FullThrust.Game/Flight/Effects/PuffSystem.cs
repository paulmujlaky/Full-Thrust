using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight.Exhaust;

namespace FullThrust.Game.Flight.Effects;

// Mirrors Puff in Shaders/puff_common.glsl (std430, 96 bytes).
[StructLayout(LayoutKind.Sequential)]
public struct GpuPuff {

    // xyz render-local centre, w radius in metres.
    public float4 PositionRadius;

    // rgb albedo, w opacity.
    public float4 AlbedoOpacity;

    // x noise seed, y age from 0 to 1, z 1 for a solid flake, w 1 for smoke off the ground.
    public float4 Look;

    // xyz the way it was thrown, in render space; w how much longer than wide it is drawn.
    public float4 Drift;

    // rgb light of its own, w 1 for thrown water.
    public float4 Glow;

    // Share of the sun's and the sky's light that the other puffs let through.
    public float4 Light;

}

// Everything loose around a vessel: dust and steam off the ground, cold vapor along the tanks, ice shaken off them, and propellant vented overboard.
public sealed partial class PuffSystem {

    public const int Capacity = 6656;

    private const int DustCapacity = 700;
    private const int FlakeCapacity = Capacity - 450;

    // Largest step the motion stays sensible over; warp beyond it clears the air.
    private const double LongestStep = 0.25;

    private const double SeaLevelDensity = 1.225;
    private const double SeaLevelPressure = 101_325;

    private const double WhitenTime = 12;

    private const double DustRate = 72;
    // Each puff leaves this far round from the last (the golden angle), so a ring of them never bunches up or gaps.
    private const double GoldenAngle = 2.399963;

    private const double VaporRate = 30;
    private const double VentRate = 45;

    // Flakes a whole tank's ice breaks into.
    private const double FlakesPerTank = 18_000;

    // Distance from a launch site's middle within which its deluge system turns the exhaust to steam.
    private const double DelugeRadius = 300;

    private static readonly float3 Steam = new(0.88f, 0.89f, 0.91f);
    private static readonly float3 Dust = new(0.50f, 0.42f, 0.33f);
    private static readonly float3 Regolith = new(0.22f, 0.21f, 0.20f);
    private static readonly float3 Ice = new(0.88f, 0.91f, 0.95f);

    private struct Puff {

        // Moves with a vessel, offset from its centre of mass in world axes; or, without one, fixed to a body.
        public Vessel? Vessel;
        public int Body;
        public double3 Position;
        public double3 Velocity;

        // Body-fixed distance from the centre it cannot sink below, and the way it was thrown.
        public double Floor;
        public double3 Heading;

        public float Radius;
        public float Growth;
        public float Drag;

        // Share of gravity it feels in air; hot gas has a negative one.
        public float Weight;

        public float Age;
        public float Life;
        public float Opacity;
        public float Seed;
        public float3 Albedo;
        public bool Solid;

        // The launch pad whose walls and floors it runs along.
        public LaunchPad? Pad;
        public bool Water;

        // How brightly it burns when thrown, 0 to 1.
        public float Heat;

        // Rate at which a lingering cloud loses its lift, per second; it goes on spreading as it hangs.
        public float Cooling;

        // Share of the sun's and the sky's light that reaches it through the others; 0 until first worked out.
        public float Sun;
        public float Sky;

        // Out of an engine's bell, which counts against a share of its own.
        public bool Engine;

    }

    // How a vessel moved since last frame.
    private struct Motion {

        public double3 Velocity;
        public double3 Felt;
        public double[] Frost;
        public bool Seen;

    }

    private readonly FlightSimulation _simulation;
    private readonly CelestialSystem _bodies;
    private readonly FloatingOrigin _origin;
    private readonly ExhaustSystem _exhaust;
    private readonly Random _random = new(1);

    private readonly Puff[] _puffs = new Puff[Capacity];
    private readonly Dictionary<Vessel, Motion> _motions = [];
    private readonly List<Vessel> _gone = [];

    private readonly GpuPuff[] _behind = new GpuPuff[Capacity];
    private readonly GpuPuff[] _front = new GpuPuff[Capacity];
    private readonly float[] _behindKeys = new float[Capacity];
    private readonly float[] _frontKeys = new float[Capacity];

    private int _count;
    private int _dustCount;
    private double _bearing;

    public PuffSystem(FlightSimulation simulation, CelestialSystem bodies, FloatingOrigin origin, ExhaustSystem exhaust) {

        _simulation = simulation;
        _bodies = bodies;
        _origin = origin;
        _exhaust = exhaust;

    }

    // Surface wind in world axes, m/s.
    public float3 Wind { get; set; }

    // Farthest first; those beyond the exhaust and those before it are drawn on either side of it.
    public ReadOnlySpan<GpuPuff> Behind => _behind.AsSpan(0, BehindCount);

    public ReadOnlySpan<GpuPuff> Front => _front.AsSpan(0, FrontCount);

    public int BehindCount { get; private set; }

    public int FrontCount { get; private set; }

    // Clears the air for a flight that starts over.
    public void Clear() {

        _count = 0;
        _dustCount = 0;
        _motions.Clear();
        _simulation.Bursts.Clear();

    }

    public void Update(double deltaTime, double time, double3 camera) {

        if (deltaTime > LongestStep) {

            _count = 0;
            _motions.Clear();

        } else if (deltaTime > 0) {

            TrackVessels(deltaTime);
            Move(deltaTime, time);
            KickUpGround(deltaTime, time);
            Burst(time);
            WorkPads(deltaTime, time, camera);
            ShedSparks(deltaTime);

            foreach (var vessel in _simulation.Vessels) {

                ShedFromTanks(vessel, deltaTime);

            }

            BreatheEngines(deltaTime);

        }

        Gather(deltaTime, time, camera);

    }

    private void TrackVessels(double deltaTime) {

        foreach (var vessel in _motions.Keys) {

            CollectionsMarshal.GetValueRefOrNullRef(_motions, vessel).Seen = false;

        }

        foreach (var vessel in _simulation.Vessels) {

            ref var motion = ref CollectionsMarshal.GetValueRefOrAddDefault(_motions, vessel, out var known);

            if (!known) {

                motion.Frost = [.. vessel.Frost.Select(f => f.Amount)];
                motion.Velocity = vessel.Velocity;
                motion.Felt = -vessel.Environment.Gravity;

            }

            // Fixed steps and frames do not line up, so the acceleration a passenger would feel is smoothed.
            var felt = (vessel.Velocity - motion.Velocity) / deltaTime - vessel.Environment.Gravity;
            var size = felt.Length();

            felt *= size > 80 ? 80 / size : 1;
            motion.Felt += (felt - motion.Felt) * (1 - Math.Exp(-deltaTime / 0.15));
            motion.Velocity = vessel.Velocity;
            motion.Seen = true;

        }

        _gone.Clear();

        foreach (var (vessel, motion) in _motions) {

            if (!motion.Seen) {

                _gone.Add(vessel);

            }

        }

        foreach (var vessel in _gone) {

            _motions.Remove(vessel);

        }

    }

    private void Move(double deltaTime, double time) {

        var kept = 0;
        var crowding = Math.Clamp((_padCount - TrenchCapacity * 0.75) / (TrenchCapacity * 0.25), 0, 1);

        _dustCount = 0;
        _padCount = 0;
        _waterCount = 0;

        for (var i = 0; i < _count; i++) {

            ref var puff = ref _puffs[i];

            puff.Age += (float)deltaTime;

            if (puff.Age >= puff.Life || (puff.Vessel is not null && !_motions.ContainsKey(puff.Vessel))) {

                continue;

            }

            if (puff.Vessel is { } vessel) {

                var environment = vessel.Environment;
                var thickness = environment.Air.Density / SeaLevelDensity;
                var air = -environment.AirVelocity + ToDouble(Wind) * Math.Min(thickness, 1);
                var weight = double.Lerp(1, puff.Weight, Math.Clamp(thickness * 20, 0, 1));

                puff.Velocity -= _motions[vessel].Felt * (weight * deltaTime);
                puff.Velocity += (air - puff.Velocity) * (1 - Math.Exp(-puff.Drag * thickness * deltaTime));

            } else {

                var body = _bodies[puff.Body];
                var up = double3.Normalize(puff.Position);
                var wind = body.HasAtmosphere ? doubleQuat.Conjugate(body.RotationAt(time)) * ToDouble(Wind) + Eddy(puff.Position, time) : double3.Zero;

                puff.Velocity -= up * (body.SurfaceGravity * puff.Weight * deltaTime);
                puff.Velocity += (wind - puff.Velocity) * (1 - Math.Exp(-puff.Drag * deltaTime));

            }

            puff.Position += puff.Velocity * deltaTime;
            puff.Radius += (float)(puff.Growth * deltaTime);
            puff.Growth *= (float)Math.Exp(-deltaTime * 0.7);

            if (puff.Cooling > 0) {

                puff.Weight *= (float)Math.Exp(-puff.Cooling * deltaTime);
                puff.Radius += (float)(Spread * deltaTime);

                // Steam condenses into it as it cools, and whitens it.
                puff.Albedo += (Steam - puff.Albedo) * (float)(1 - Math.Exp(-deltaTime / WhitenTime));

                // Room for fresh smoke comes from the oldest.
                puff.Age += (float)(puff.Age > 8 ? 5 * crowding * deltaTime : 0);

            }

            if (puff.Pad is not null) {

                if (!RunAlongPad(ref puff, deltaTime)) {

                    continue;

                }

                _padCount += puff.Water ? 0 : 1;
                _waterCount += puff.Water ? 1 : 0;

            } else if (puff.Vessel is null) {

                var height = puff.Position.Length();
                var floor = puff.Floor + puff.Radius * 0.35;

                if (height < floor) {

                    puff.Position *= floor / height;

                }

                _dustCount++;

            }

            _puffs[kept++] = puff;

        }

        _count = kept;

    }

    // Slow swirls tens of metres across, so neighbouring puffs roll together rather than each drifting alone.
    private static double3 Eddy(double3 p, double time) {

        return new double3(Math.Sin(p.Y / 23 + time * 0.55), Math.Sin(p.Z / 19 + time * 0.45), Math.Sin(p.X / 21 + time * 0.50)) * 3.2;

    }

    // How far the exhaust throws smoke each way, about 1: it leaves in tongues that wander round.
    private static double Tongue(double angle, double time) {

        return 1 + 0.24 * Math.Sin(3 * angle + time * 0.7) + 0.17 * Math.Sin(5 * angle - time * 1.1) + 0.12 * Math.Sin(9 * angle + time * 1.9);

    }

    // Exhaust striking the ground drives a ring of dust or steam outwards that slows, swells and, if hot, climbs.
    private void KickUpGround(double deltaTime, double time) {

        foreach (var strike in _exhaust.Strikes) {

            if (strike.Trench is { } pad) {

                FillTrench(pad, strike, deltaTime, time);

                continue;

            }

            var body = _bodies[strike.Body];
            var toFixed = doubleQuat.Conjugate(body.RotationAt(time));
            var center = toFixed * (strike.Point - _bodies.StateAt(body.Index, time).Position);
            var up = double3.Normalize(center);
            var share = body.HasAtmosphere ? SteamShare(body, up, center.Length()) : 0;
            var power = strike.Strength * Math.Clamp(Math.Sqrt(strike.Thrust / 5e7), 0.25, 1.2);
            var east = double3.Normalize(double3.Cross(Math.Abs(up.Y) < 0.9 ? double3.UnitY : double3.UnitX, up));
            var north = double3.Cross(up, east);

            // Eased off as the room runs out: stopping dead until old puffs died let them out in bursts.
            var room = Math.Clamp((DustCapacity - _dustCount) / (DustCapacity * 0.3), 0, 1);

            for (var n = Births(DustRate * power * room * deltaTime); n > 0 && _dustCount < DustCapacity; n--) {

                _bearing = (_bearing + GoldenAngle) % Math.Tau;

                var angle = _bearing + Range(-0.25, 0.25);
                var outward = east * Math.Cos(angle) + north * Math.Sin(angle);
                var steam = _random.NextDouble() < share;
                var size = strike.Radius * Range(0.30, 0.55);

                var puff = new Puff {

                    Body = body.Index,
                    Position = center + outward * (strike.Radius * Range(0.8, 1.5)) + up * size * 0.4,
                    Floor = center.Length(),
                    Heading = outward,
                    Seed = (float)_random.NextDouble(),

                };

                if (body.HasAtmosphere) {

                    // Some races out as a low sheet; the rest is slower and piles up into billows behind it.
                    var surge = _random.NextDouble() < 0.45;
                    var tongue = Tongue(angle, time);
                    var speed = surge ? Range(62, 100) : Range(24, 56);
                    var climb = surge ? Range(0, 3) : Range(3, 10);
                    var swell = surge ? Range(6, 10) : Range(9, 15);

                    puff.Velocity = (outward * (speed * tongue) + up * climb) * (0.4 + 0.6 * power);
                    puff.Radius = (float)(size * (surge ? 1 : 1.4));
                    puff.Growth = (float)(swell * tongue * (0.5 + 0.5 * power));
                    puff.Drag = (float)Range(0.75, 1.1);
                    puff.Weight = (steam ? -0.32f : -0.08f) * (surge ? 0.3f : 1);
                    puff.Life = (float)(surge ? Range(5, 8) : Range(8, 12));
                    puff.Opacity = steam ? 0.78f : 0.62f;
                    puff.Albedo = (steam ? Steam : Dust) * (float)Range(0.88, 1.06);

                } else {

                    // With no air to billow in, dust streaks out low and flat and falls straight back.
                    puff.Velocity = (outward * Range(70, 150) + up * Range(1, 8)) * (0.4 + 0.6 * power);
                    puff.Radius = (float)(size * 0.5);
                    puff.Growth = 5;
                    puff.Weight = 1;
                    puff.Life = (float)Range(1.5, 3.5);
                    puff.Opacity = 0.16f;
                    puff.Albedo = Regolith;

                }

                // Those of one frame left at different moments in it, or a slow frame would show them as a ring.
                puff.Age = (float)(_random.NextDouble() * deltaTime);
                puff.Position += puff.Velocity * puff.Age;

                Add(puff);

            }

        }

    }

    private static double SteamShare(CelestialBody body, double3 up, double radius) {

        if (body.Terrain is not { } terrain) {

            return 0;

        }

        if (terrain.Sample(up, 4).Water >= 0.5f) {

            return 1;

        }

        foreach (var site in terrain.Sites) {

            if (double3.Dot(site.Direction, up) > 0 && (site.Direction - up).Length() * radius < DelugeRadius) {

                return 0.8;

            }

        }

        return 0.1;

    }

    private void ShedFromTanks(Vessel vessel, double deltaTime) {

        ref var motion = ref CollectionsMarshal.GetValueRefOrNullRef(_motions, vessel);

        var environment = vessel.Environment;
        var vehicle = vessel.Vehicle;
        var humidity = Math.Clamp(environment.Air.Pressure / SeaLevelPressure * 1.4 - 0.2, 0, 1);
        var calm = Math.Exp(-environment.AirSpeed / 90);

        for (var t = 0; t < vehicle.Tanks.Length; t++) {

            var tank = vehicle.Tanks[t];
            var stage = vehicle.Stages[tank.Stage];
            var frost = vessel.Frost[t];
            var lost = motion.Frost[t] - frost.Amount;

            motion.Frost[t] = frost.Amount;

            if (!vessel.Stages[tank.Stage] || tank.Reserve) {

                continue;

            }

            if (vessel.Venting && tank.Stage == vessel.ActiveStage && vessel.Tanks[t] > 0) {

                VentFrom(vessel, tank, stage, deltaTime);

            }

            var height = Math.Min(frost.Line, vessel.FrostEdge(t) - Vessel.FrostFade * 0.5) - tank.Bottom;

            if (height <= 0.5) {

                continue;

            }

            // Moist air chilled by the ice turns to a thin mist that slides down the wall.
            for (var n = Births(VaporRate * frost.Amount * humidity * calm * Math.Min(height / 12, 1.6) * deltaTime); n > 0; n--) {

                Add(OnWall(vessel, tank, stage, height, 0.35) with {

                    Radius = (float)Range(0.6, 1.3),
                    Growth = (float)Range(0.7, 1.5),
                    Drag = 0.55f,
                    Weight = 0.13f,
                    Life = (float)Range(2.2, 4.6),
                    Opacity = (float)Range(0.10, 0.20),
                    Albedo = Steam,

                });

            }

            if (lost <= 0 || humidity <= 0) {

                continue;

            }

            for (var n = Births(lost * FlakesPerTank * calm); n > 0 && _count < FlakeCapacity; n--) {

                Add(OnWall(vessel, tank, stage, height, 0.1) with {

                    Radius = (float)(0.04 + 0.16 * Math.Pow(_random.NextDouble(), 3)),
                    Drag = 0.22f,
                    Weight = 1,
                    Life = (float)Range(2.5, 5),
                    Opacity = 1,
                    Albedo = Ice,
                    Solid = true,

                });

            }

        }

    }

    private Puff OnWall(Vessel vessel, TankDefinition tank, StageDefinition stage, double height, double gap) {

        // A stage that glides on its belly is tiled there, facing +X, and those tiles stay dry.
        var tiled = stage.Data.GlideGroup is not null;
        var azimuth = tiled ? Math.PI + (_random.NextDouble() - 0.5) * Math.PI : _random.NextDouble() * Math.Tau;
        var place = VehicleDefinition.OnRing(stage.Radius + gap, azimuth, tank.Bottom + height * _random.NextDouble());
        var outward = vessel.Rotation * VehicleDefinition.OnRing(1, azimuth, 0);

        return new Puff {

            Vessel = vessel,
            Position = vessel.Rotation * (place - vessel.Mass.CenterOfMass),
            Velocity = outward * Range(0.1, 0.8),
            Seed = (float)_random.NextDouble(),

        };

    }

    // Two opposed jets by the top of the tank, so they cancel out.
    private void VentFrom(Vessel vessel, TankDefinition tank, StageDefinition stage, double deltaTime) {

        var thin = 1 - Math.Clamp(vessel.Environment.Air.Density / SeaLevelDensity * 4, 0, 1);

        for (var side = -1; side <= 1; side += 2) {

            for (var n = Births(VentRate * deltaTime); n > 0; n--) {

                var spray = new double3(Range(-1, 1), Range(-1, 1), 0) * (0.12 + 0.16 * thin);
                var place = new double3(0, tank.Top - 1.5, side * (stage.Radius + 0.3));
                var direction = double3.Normalize(new double3(spray.X, spray.Y, side));

                Add(new Puff {

                    Vessel = vessel,
                    Position = vessel.Rotation * (place - vessel.Mass.CenterOfMass),
                    Velocity = vessel.Rotation * direction * Range(28, 46),
                    Radius = 0.35f,
                    Growth = (float)(Range(5, 9) * (1 + thin)),
                    Drag = 1.2f,
                    Weight = 0.1f,
                    Life = (float)Range(0.8, 1.6),
                    Opacity = 0.34f,
                    Seed = (float)_random.NextDouble(),
                    Albedo = Steam,

                });

            }

        }

    }

    private void Gather(double deltaTime, double time, double3 camera) {

        BehindCount = 0;
        FrontCount = 0;

        var columns = _exhaust.Motions.Columns;
        var eye = _origin.ToLocal(camera);

        var up = float3.UnitY;
        var body = -1;
        var middle = double3.Zero;
        var turn = doubleQuat.Identity;

        for (var i = 0; i < _count; i++) {

            ref readonly var puff = ref _puffs[i];

            if (puff.Vessel is { } vessel) {

                _places[i] = _origin.ToLocal(vessel.CenterOfMass + puff.Position);

                continue;

            }

            if (puff.Body != body) {

                body = puff.Body;
                middle = _bodies.StateAt(body, time).Position;
                turn = _bodies[body].RotationAt(time);
                up = SpaceMath.ToFloat(turn * double3.Normalize(puff.Position));

            }

            _places[i] = _origin.ToLocal(middle + turn * puff.Position);

        }

        if (deltaTime > 0) {

            LightPuffs(deltaTime, up);

        }

        for (var i = 0; i < _count; i++) {

            ref readonly var puff = ref _puffs[i];

            var ground = puff.Vessel is null;
            var local = _places[i];
            var distance = (local - eye).Length();
            var age = puff.Age / puff.Life;
            var fade = Fade(puff);

            var gpu = new GpuPuff {

                PositionRadius = new float4(local, puff.Radius),
                AlbedoOpacity = new float4(puff.Albedo, puff.Opacity * fade),
                Look = new float4(puff.Seed, age, puff.Solid ? 1 : 0, ground && !puff.Water ? 1 : 0),
                Drift = ground ? new float4(SpaceMath.ToFloat(turn * puff.Heading), (float)Math.Min(puff.Velocity.Length() / 70, 1)) : default,
                Glow = new float4(Fire * (puff.Heat * MathF.Exp(-puff.Age * FireFade)), puff.Water ? 1 : 0),
                Light = ground ? new float4(puff.Sun, puff.Sky, 0, 0) : float4.One,

            };

            // Water is drawn out along the way it falls now, not the way it was thrown.
            if (puff.Water) {

                gpu.Drift = new float4(SpaceMath.ToFloat(turn * double3.NormalizeOrZero(puff.Velocity)), (float)Math.Min(puff.Velocity.Length() / 6, 3));

            }

            if (IsSpark(puff)) {

                gpu.Drift = Streak(puff);

            }

            if (IsBehind(columns, eye, local, distance)) {

                _behindKeys[BehindCount] = -distance;
                _behind[BehindCount++] = gpu;

            } else {

                _frontKeys[FrontCount] = -distance;
                _front[FrontCount++] = gpu;

            }

        }

        Array.Sort(_behindKeys, _behind, 0, BehindCount);
        Array.Sort(_frontKeys, _front, 0, FrontCount);

    }

    private static float Fade(in Puff puff) {

        var age = puff.Age / puff.Life;

        return puff.Solid || puff.Water ? Math.Min((1 - age) * 5, 1) : Math.Min(puff.Age / 0.25f, 1) * (1 - age) * (puff.Vessel is null ? 1 + age : 1 - age * 0.5f);

    }

    // Whether the exhaust passes between the eye and the puff, going by the nearest column's own distance beside it.
    private static bool IsBehind(ReadOnlySpan<float4> columns, float3 eye, float3 point, float distance) {

        for (var c = 0; c + 3 < columns.Length; c += 4) {

            var origin = columns[c].XYZ;
            var axis = columns[c + 1].XYZ;
            var along = Math.Clamp(float3.Dot(point - origin, axis), 0, columns[c + 1].W);

            if ((origin + axis * along - eye).Length() < distance) {

                return true;

            }

        }

        return false;

    }

    private void Add(in Puff puff) {

        if (_count == Capacity) {

            return;

        }

        _puffs[_count++] = puff;
        _dustCount += puff.Vessel is null && puff.Pad is null ? 1 : 0;
        _padCount += puff.Pad is not null && !puff.Water ? 1 : 0;
        _waterCount += puff.Water ? 1 : 0;

    }

    // Whole number of births whose average is the expected one.
    private int Births(double expected) => (int)Math.Floor(expected + _random.NextDouble());

    private double Range(double low, double high) => low + (high - low) * _random.NextDouble();

    private static double3 ToDouble(float3 value) => new(value.X, value.Y, value.Z);

}
