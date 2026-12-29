using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Effects;

// Mirrored in Shaders/blaze_common.glsl.
public enum BlazeKind {

    Ball,
    Fire,
    Jet,

}

// Mirrors Blaze in Shaders/blaze_common.glsl.
[StructLayout(LayoutKind.Sequential)]
public struct GpuBlaze {

    public float4 Place;
    public float4 Axis;
    public float4 Look;
    public float4 More;

}

// Every fire that is not worked out as a fluid: small or distant bursts, what burns on a stage or on the ground, and wreckage on its way down.
public sealed class BlazeSystem(FlightSimulation simulation, CelestialSystem bodies, FloatingOrigin origin, PointLights lights, BlastCloud cloud) {

    public const int Capacity = 72;

    // Mirrored in Shaders/common.glsl.
    public const int MostScars = 8;

    private const double LongestStep = 0.25;
    private const double Sight = 90_000;

    // Candela for each square metre of fire seen.
    private const double Radiance = 3e4;

    // Metres to the side for each metre up that wind leans a fire over, at 10 m/s.
    private const double Lean = 0.9;

    private sealed class Ball {

        public required Blast Blast;
        public double3 Position;
        public double3 Velocity;
        public double Age;

    }

    private readonly List<Ball> _balls = [];
    private readonly float4[] _marks = new float4[MostScars * 2];
    private float4 _axisX;
    private float4 _axisZ;
    private readonly List<(GpuBlaze Blaze, float Distance)> _found = [];
    private readonly GpuBlaze[] _blazes = new GpuBlaze[Capacity];

    // Surface wind in world axes, m/s.
    public float3 Wind { get; set; }

    // Farthest first.
    public ReadOnlySpan<GpuBlaze> Blazes => _blazes.AsSpan(0, Count);

    public int Count { get; private set; }

    public void Clear() => _balls.Clear();

    // What the ground, the plants and the sea know of explosions: the greatest and nearest of them.
    public void Fill(ref FrameUniforms uniforms) {

        for (var i = 0; i < _marks.Length; i++) {

            uniforms.Scars[i] = _marks[i];

        }

        uniforms.ScarAxisX = _axisX;
        uniforms.ScarAxisZ = _axisZ;

    }

    private void PlaceScars(double time, double3 camera) {

        if (simulation.Scars.Count == 0) {

            _axisX = _axisZ = float4.Zero;

            return;

        }

        var scars = simulation.Scars.OrderBy(s => (bodies.BodyFixedToWorld(s.Body, s.Position, time).Position - camera).Length() / s.Radius).Take(MostScars).ToArray();

        for (var i = 0; i < scars.Length; i++) {

            var scar = scars[i];

            _marks[i * 2] = new float4(origin.ToLocal(bodies.BodyFixedToWorld(scar.Body, scar.Position, time).Position), (float)scar.Radius);
            _marks[i * 2 + 1] = new float4((float)scar.Strength, (float)(time - scar.Time), scar.Wet ? 1 : 0, (float)scar.Burns);

        }

        var turn = bodies[scars[0].Body].RotationAt(time);

        _axisX = new float4(SpaceMath.ToFloat(turn * double3.UnitX), scars.Length);
        _axisZ = new float4(SpaceMath.ToFloat(turn * double3.UnitZ), 0);

    }

    public void Update(double deltaTime, double time, double3 camera) {

        if (deltaTime > LongestStep) {

            _balls.Clear();

        }

        foreach (var blast in simulation.Blasts) {

            if (time - blast.Time < LongestStep && !cloud.Owns(blast)) {

                _balls.Add(new Ball { Blast = blast, Position = blast.Position, Velocity = blast.Velocity });

            }

        }

        PlaceScars(time, camera);
        _found.Clear();
        Burst(deltaTime, time, camera);
        BurnGround(time, camera);
        BurnWrecks(time, camera);
        BurnStages(time, camera);

        _found.Sort((a, b) => b.Distance.CompareTo(a.Distance));

        var skipped = Math.Max(_found.Count - Capacity, 0);

        Count = _found.Count - skipped;

        for (var i = 0; i < Count; i++) {

            _blazes[i] = _found[skipped + i].Blaze;

        }

    }

    private void Burst(double deltaTime, double time, double3 camera) {

        for (var i = _balls.Count - 1; i >= 0; i--) {

            var ball = _balls[i];
            var blast = ball.Blast;
            var seconds = blast.Kind switch {

                BlastKind.Charge => 0.35,
                BlastKind.Engine => 1.1,
                _ => blast.Seconds,

            };

            ball.Age += deltaTime;

            if (ball.Age > seconds * 4) {

                _balls.RemoveAt(i);

                continue;

            }

            var body = bodies[blast.Body];
            var density = Math.Clamp(body.SampleAtmosphere(ball.Position.Length() - body.Radius).Density / EngineDefinition.SeaLevelDensity, 0, 1);

            ball.Velocity *= Math.Exp(-deltaTime * Math.Sqrt(density) * 3 / Math.Sqrt(blast.Radius));
            ball.Position += (ball.Velocity + double3.Normalize(ball.Position) * (Math.Sqrt(blast.Radius) * density * Math.Min(ball.Age, 3))) * deltaTime;

            // With nothing to hold it the ball goes on swelling.
            var burst = Math.Max(seconds * 0.12, 0.05);
            var wide = blast.Radius * (0.25 + 0.75 * Math.Pow(Math.Min(ball.Age / burst, 1), 0.4)) * (1 + (0.25 + 1.5 * (1 - density)) * ball.Age / seconds);
            var hot = blast.Mass > 0 || blast.Kind is BlastKind.Engine or BlastKind.Charge ? 1.15 : 0;

            Add(BlazeKind.Ball, blast.Body, ball.Position, double3.Zero, wide, 0, hot, blast.Mass > 0 ? blast.Fuel.Soot : 0.3, blast.Mass > 0 ? blast.Fuel.Pale : 0.6, ball.Age, blast.Seed, 1, seconds, time, camera);

            if (hot > 0) {

                Shine(blast.Body, ball.Position, wide, Math.Exp(-1.8 * ball.Age / seconds), blast.Fuel.Pale, time);

            }

        }

    }

    // What was spilt burns on where it lies, less and less of it.
    private void BurnGround(double time, double3 camera) {

        foreach (var scar in simulation.Scars) {

            var fire = scar.Fire(time);
            var age = time - scar.Time;

            if (scar.Burns <= 0 || age > scar.Burns * 2.5) {

                continue;

            }

            // The first of it still belongs to the great ball.
            var shows = (cloud.Holds(scar.Body, scar.Position) ? 1 - cloud.Shows : Math.Clamp((age - 2) / 10, 0, 1)) * Math.Clamp((scar.Burns * 2.5 - age) / (scar.Burns * 0.5), 0, 1);

            if (shows <= 0) {

                continue;

            }

            var up = double3.Normalize(scar.Position);
            var random = new Random((int)(scar.Radius * 1000) ^ (int)scar.Position.X);
            var east = double3.Normalize(double3.Cross(double3.UnitY, up));
            var south = double3.Cross(east, up);

            for (var i = 0; i < 4; i++) {

                var turn = random.NextDouble() * Math.PI * 2;
                var off = scar.Radius * (i == 0 ? 0.1 : 0.2 + 0.4 * random.NextDouble());
                var left = Math.Clamp(fire * 1.6 - 0.25 * i, 0, 1);
                var wide = scar.Radius * (0.05 + 0.06 * random.NextDouble()) + 1.5;

                if (left <= 0 && i > 1) {

                    continue;

                }

                var place = scar.Position + (east * Math.Cos(turn) + south * Math.Sin(turn)) * off;

                Add(BlazeKind.Fire, scar.Body, place, Leaning(scar.Body, up, time), wide * (0.5 + 0.5 * left), wide * (6 + 8 * left), left, 0.85, 0, time % 1800, (uint)i * 77, shows, 0, time, camera);
                Shine(scar.Body, place + up * wide, wide * left, 0.5, 0, time);

            }

        }

    }

    private void BurnWrecks(double time, double3 camera) {

        foreach (var wreck in simulation.Wrecks) {

            var fire = wreck.Fire;

            if (fire <= 0.02 || wreck.Afloat || cloud.Holds(wreck.Body, wreck.Position)) {

                continue;

            }

            var up = double3.Normalize(wreck.Position);
            var speed = wreck.Velocity.Length();
            var way = wreck.Resting || speed < 4 ? Leaning(wreck.Body, up, time) : double3.Normalize(up * 6 - wreck.Velocity);
            var wide = Math.Clamp(wreck.Size * 0.4, 0.5, 4);

            // A piece on its way down draws its smoke out behind it.
            Add(BlazeKind.Fire, wreck.Body, wreck.Position, way, wide, wide * (9 + Math.Min(speed * 0.35, 24)), fire, 0.9, 0, time % 1800, (uint)wreck.Id * 31, Math.Min(fire * 2, 1), 0, time, camera);

            if (wreck.Id % 4 == 0) {

                Shine(wreck.Body, wreck.Position, wide * 0.7, fire * 0.5, 0, time);

            }

        }

    }

    // Fires over the engines, and the jet out of a solid motor's side.
    private void BurnStages(double time, double3 camera) {

        foreach (var vessel in simulation.Vessels) {

            var body = vessel.Environment.Body;

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (!vessel.Stages[s]) {

                    continue;

                }

                var radius = vessel.Vehicle.Stages[s].Radius;
                var stream = vessel.Environment.AirVelocity;

                if (vessel.Fires[s] is { Heat: > 0.01 } fire) {

                    var place = bodies.WorldToBodyFixed(body, vessel.Position + vessel.Rotation * fire.Place, time);
                    var up = double3.Normalize(place);
                    var way = doubleQuat.Conjugate(bodies[body].RotationAt(time)) * -stream;
                    var blown = way.Length() > 5 ? double3.Normalize(way + up * 3) : Leaning(body, up, time);
                    var wide = radius * (0.42 + 0.6 * fire.Heat);
                    var fuel = Fuel.Of(vessel.Vehicle.Stages[s].Engines is [var e, ..] ? vessel.Vehicle.Engines[e].Engine.Data.Fuel : "");

                    Add(BlazeKind.Fire, body, place, blown, wide, wide * (4 + 5 * fire.Heat + Math.Min(stream.Length() * 0.05, 18)), 0.55 + 0.6 * fire.Heat, fuel.Soot, fuel.Pale * 0.6, time % 300, (uint)(vessel.Id * 13 + s), 1, Math.Clamp(way.Length() / 150, 0, 1), time, camera);
                    Shine(body, place, wide, 0.6 * fire.Heat, fuel.Pale, time);

                }

                if (vessel.Troubles[s] is { Kind: Trouble.Joint, Clock: > 0 } trouble) {

                    var growing = Math.Min(trouble.Clock / 6, 1);
                    var place = bodies.WorldToBodyFixed(body, vessel.Position + vessel.Rotation * trouble.Place, time);
                    var way = doubleQuat.Conjugate(bodies[body].RotationAt(time)) * (vessel.Rotation * trouble.Way);

                    Add(BlazeKind.Jet, body, place, way, 0.5 + 0.9 * growing, 8 + 28 * growing, 1.2, 0.2, 0, time % 1800, 5, 1, 0, time, camera);
                    Shine(body, place + way * 3, 1 + growing, 1.5, 0, time);

                }

            }

        }

    }

    private double3 Leaning(int body, double3 up, double time) {

        var wind = doubleQuat.Conjugate(bodies[body].RotationAt(time)) * new double3(Wind.X, Wind.Y, Wind.Z);

        return double3.Normalize(up + wind * (Lean / 10));

    }

    private void Add(BlazeKind kind, int body, double3 position, double3 way, double wide, double length, double heat, double soot, double pale, double age, uint seed, double shows, double seconds, double time, double3 camera) {

        var world = bodies.BodyFixedToWorld(body, position, time).Position;
        var distance = (world - camera).Length();

        if (distance > Sight || wide / distance < 2e-4) {

            return;

        }

        _found.Add((new GpuBlaze {

            Place = new float4(origin.ToLocal(world), (float)wide),
            Axis = new float4(SpaceMath.ToFloat(bodies[body].RotationAt(time) * way), (float)length),
            Look = new float4((float)heat, (float)soot, (float)pale, (float)age),
            More = new float4((float)kind, (seed * 0.6180339f) % 1 * 9, (float)shows, (float)Math.Max(seconds, 0.05)),

        }, (float)distance));

    }

    private void Shine(int body, double3 position, double wide, double bright, double pale, double time) {

        var candela = Radiance * Math.PI * wide * wide * bright * (1 + 0.2 * Math.Sin(time * 13 + position.X) * Math.Sin(time * 5.7)) * double.Lerp(1, 0.4, pale);

        if (candela > 2e4) {

            lights.Add(origin.ToLocal(bodies.BodyFixedToWorld(body, position, time).Position), (float)Math.Max(wide, 1), new float3(1, 0.5f, 0.18f) * (float)candela, shadowless: true);

        }

    }

}
