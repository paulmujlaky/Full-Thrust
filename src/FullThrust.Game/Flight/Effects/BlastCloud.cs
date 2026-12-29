using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Effects;

[StructLayout(LayoutKind.Sequential)]
public struct BlastSource {

    public float4 Place;
    public float4 Push;
    public float4 Amounts;

}

[InlineArray(BlastCloud.MostSources)]
public struct BlastSourceList {

    private BlastSource _element;

}

// Mirrors BlastState in Shaders/blast_common.glsl (std430).
[StructLayout(LayoutKind.Sequential)]
public struct BlastHeader {

    public float4 Center;
    public float4 Turn;
    public float4 Step;
    public float4 Wind;
    public float4 Fuel;
    public float4 Shock;
    public float4 Folds;
    public float4 Drift;
    public float4 Ground;
    public BlastSourceList Sources;

}

// The one great explosion near enough to be worked out as a fluid: what burns in it, and where the cube of air it burns in stands. The air itself moves on the GPU: Rendering/Effects/BlastRenderer.cs.
public sealed class BlastCloud(FlightSimulation simulation, CelestialSystem bodies, FloatingOrigin origin, PointLights lights) {

    // Mirrored in Shaders/blast_common.glsl.
    public const int MostSources = 64;

    private const double Sight = 60_000;
    private const double LongestStep = 0.25;

    // Radii of the ball that fit across the cube, and the least worth working out.
    private const double Across = 11;

    // Up in the air no smoke piles up over it, so a tighter cube shows more.
    private const double AcrossAloft = 8;
    private const double Least = 5;

    // Seconds the smoke is followed for, at least, and in which it fades at the end.
    private const double Lasts = 110;
    private const double Fades = 18;

    // Lobes that race out ahead of the ball.
    private const int Lobes = 9;

    // Candela for each square metre of fire seen.
    private const double Radiance = 4.5e4;

    private const double SoundSpeed = 340;

    private sealed class Ball {

        public required Blast Blast;
        public required double3 Place;
        public required double3 Push;
        public double Age;

    }

    private readonly List<Ball> _balls = [];

    private int _body;
    private double3 _base;
    private double3 _speed;
    private doubleQuat _frame;
    private double _side;
    private double _floor;
    private double _reach;
    private double _age;
    private double _ends;
    private double _rise;
    private double _climb;
    private double _pending;
    private bool _clear = true;
    private BlastHeader _header;

    // Cells to a side of the cube.
    public int Cells { get; init; } = 88;

    // Surface wind in world axes, m/s.
    public float3 Wind { get; set; }

    public bool Active => _balls.Count > 0 && _age < _ends;

    // How much of it still shows, 0 to 1.
    public double Shows => Active ? Math.Clamp((_ends - _age) / Fades, 0, 1) : 0;

    public float3 Center => _header.Center.XYZ + SpaceMath.ToFloat(SpaceMath.ToDouble(Up) * (_side * 0.5));

    private float3 Up { get; set; } = float3.UnitY;

    public float Side => (float)_side;

    public void Clear() {

        _balls.Clear();
        _age = _ends = 0;
        _pending = 0;
        _clear = true;

    }

    public void Update(double deltaTime, double time, double3 camera) {

        if (deltaTime > LongestStep) {

            Clear();

            return;

        }

        if (Active && deltaTime > 0) {

            Advance(deltaTime, time);

        }

        foreach (var blast in simulation.Blasts) {

            if (time - blast.Time < LongestStep) {

                Take(blast, time, camera);

            }

        }

        if (!Active) {

            _balls.Clear();

            return;

        }

        Describe(time);
        Shine(time);

    }

    // Whether a blast is drawn here, rather than as one of the small fires.
    public bool Owns(in Blast blast) {

        foreach (var ball in _balls) {

            if (ball.Blast == blast) {

                return true;

            }

        }

        return false;

    }

    // Whether a point fixed to a body lies in the cube.
    public bool Holds(int body, double3 bodyFixed) {

        if (!Active || body != _body) {

            return false;

        }

        var place = Place(bodyFixed);

        return Math.Abs(place.X) < _side * 0.46 && Math.Abs(place.Z) < _side * 0.46 && place.Y > -1 && place.Y < _side * 0.8;

    }

    public BlastHeader Take(out bool moved) {

        var header = _header;

        moved = _pending > 0 || _clear;
        header.Step.X = (float)Math.Min(_pending, LongestStep);
        header.Step.Y = _clear ? 1 : 0;
        _pending = 0;
        _clear = false;

        return header;

    }

    private double3 Place(double3 bodyFixed) => doubleQuat.Conjugate(_frame) * (bodyFixed - _base);

    private void Take(in Blast blast, double time, double3 camera) {

        if (blast.Kind is BlastKind.Charge or BlastKind.Engine || blast.Radius < Least) {

            return;

        }

        var distance = (bodies.BodyFixedToWorld(blast.Body, blast.Position, time).Position - camera).Length();

        if (distance > Sight) {

            return;

        }

        if (Holds(blast.Body, blast.Position) && blast.Radius < _reach * 2.2) {

            Add(blast);
            _ends = Math.Max(_ends, _age + Lasts);

            return;

        }

        // A fresh one takes over from smoke that is only drifting away, or from a much smaller fire.
        if (Active && _age < _ends * 0.35 && blast.Radius < _reach * 1.6) {

            return;

        }

        Begin(blast);

    }

    private void Begin(in Blast blast) {

        var body = bodies[blast.Body];
        var up = double3.Normalize(blast.Position);

        Clear();

        _body = blast.Body;
        _reach = blast.Radius;
        _side = blast.Radius * (blast.Height < blast.Radius * Across * 0.3 ? Across : AcrossAloft);
        _frame = SpaceMath.FromTo(double3.UnitY, up);

        // On the ground it stands there; higher up it goes along with what burst.
        var grounded = blast.Height < _side * 0.3;

        _base = blast.Position - up * (grounded ? blast.Height + _side / Cells : _side * 0.42);
        _floor = grounded ? _side / Cells : -_side;
        _speed = grounded ? double3.Zero : blast.Velocity;
        _climb = 0;
        _rise = body.HasAtmosphere ? 0.45 * Math.Sqrt(9.8 * blast.Radius) : 0;
        _age = 0;
        _ends = Math.Max(Lasts, blast.Seconds * 6);

        Add(blast);

    }

    private void Add(in Blast blast) {

        if (_balls.Count >= 6) {

            _balls.RemoveAt(0);

        }

        _balls.Add(new Ball { Blast = blast, Place = Place(blast.Position), Push = doubleQuat.Conjugate(_frame) * (blast.Velocity - _speed) });

    }

    private double3 Blowing(double time) => doubleQuat.Conjugate(bodies[_body].RotationAt(time)) * new double3(Wind.X, Wind.Y, Wind.Z);

    private void Advance(double deltaTime, double time) {

        _age += deltaTime;
        _pending += deltaTime;
        _climb += _rise * Math.Exp(-_age / (4 * Math.Sqrt(_reach))) * deltaTime;

        if (_floor < 0) {

            var density = bodies[_body].SampleAtmosphere(_base.Length() - bodies[_body].Radius).Density / EngineDefinition.SeaLevelDensity;
            var wind = Blowing(time);

            // Gas is stopped by the air within a few of its own widths.
            _speed = wind + (_speed - wind) * Math.Exp(-deltaTime * Math.Max(density, 1e-4) / (0.25 * Math.Sqrt(_reach)));
            _speed -= double3.Normalize(_base) * (9.8 * (1 - Math.Min(density * 4, 1)) * deltaTime);
            _base += _speed * deltaTime;

        }

        foreach (var ball in _balls) {

            ball.Age += deltaTime;
            ball.Place += ball.Push * deltaTime;
            ball.Push *= Math.Exp(-deltaTime * 1.4);

        }

    }

    private void Describe(double time) {

        var body = bodies[_body];
        var turn = doubleQuat.Normalize(body.RotationAt(time) * _frame);
        var turned = SpaceMath.ToFloat(turn);
        var stream = SpaceMath.ToFloat(doubleQuat.Conjugate(_frame) * (Blowing(time) - _speed));
        var density = Math.Clamp(body.SampleAtmosphere(_base.Length() - body.Radius).Density / EngineDefinition.SeaLevelDensity, 0, 1);
        var soot = 0.0;
        var pale = 0.0;
        var weight = 0.0;
        var swell = 0.0;
        var slowest = 1.0;
        var count = 0;

        _header.Sources = default;

        foreach (var ball in _balls) {

            var share = Math.Max(ball.Blast.Mass, 1) * Math.Exp(-ball.Age / 40);
            var burst = Math.Max(ball.Blast.Seconds * 0.1, 0.12);

            soot += (ball.Blast.Mass > 0 ? ball.Blast.Fuel.Soot : 0) * share;
            pale += (ball.Blast.Mass > 0 ? ball.Blast.Fuel.Pale : 1) * share;
            weight += share;
            slowest = Math.Max(slowest, ball.Blast.Seconds);

            // It swells all at once and then only as long as it burns.
            swell = Math.Max(swell, 1.1 / burst * Math.Exp(-ball.Age / burst) + 0.8 / ball.Blast.Seconds * Math.Exp(-ball.Age / (ball.Blast.Seconds * 0.4)));

            Feed(ball, burst, density, ref count);

        }

        foreach (var wreck in simulation.Wrecks) {

            if (wreck.Fire <= 0 || wreck.Afloat || count >= MostSources || !Holds(wreck.Body, wreck.Position)) {

                continue;

            }

            var fire = (float)wreck.Fire;

            _header.Sources[count++] = new BlastSource {

                Place = new float4(SpaceMath.ToFloat(Place(wreck.Position)), (float)Math.Max(wreck.Size * 0.6, _side / Cells * 0.95)),
                Push = new float4(SpaceMath.ToFloat(doubleQuat.Conjugate(_frame) * (wreck.Velocity - _speed) * 0.25), 0.5f + 0.5f * fire),
                Amounts = new float4(1.0f, 0.7f * fire, 0, 0.45f * (float)density),

            };

        }

        Up = SpaceMath.ToFloat(turn * double3.UnitY);

        _header.Center = new float4(origin.ToLocal(bodies.BodyFixedToWorld(_body, _base, time).Position), (float)(time % 3600));
        _header.Turn = new float4(turned.X, turned.Y, turned.Z, turned.W);
        _header.Step = new float4(0, 0, (float)(_side / Cells), (float)_floor);
        _header.Wind = new float4(stream, (float)Shows);
        _header.Fuel = new float4((float)(soot / weight), (float)(pale / weight), (float)(3.4 / slowest), (float)swell);
        _header.Shock = new float4((float)(_age * SoundSpeed + _reach * 0.5), _floor >= 0 ? (float)(0.8 * Math.Exp(-_age * SoundSpeed / (_reach * 2))) : 0, (float)_side, count);

        var climbing = _floor >= 0 ? _rise * Math.Exp(-_age / (4 * Math.Sqrt(_reach))) : 0;

        _header.Folds = new float4(0, (float)(_floor >= 0 ? _climb : 0), 0, 0);
        _header.Drift = new float4(0, (float)climbing, 0, 0);
        _header.Ground = new float4(_balls.Exists(b => b.Blast.Wet) ? 1 : 0, 0, 0, 0);

    }

    // Where one ball pours fire into the air: its heart, lobes that outrun it, and what is left burning on the ground.
    private void Feed(Ball ball, double burst, double density, ref int count) {

        var blast = ball.Blast;
        var random = new Random((int)blast.Seed);
        var grown = Math.Pow(Math.Clamp(ball.Age / burst, 0, 1), 0.4);
        var fading = Math.Exp(-Math.Max(ball.Age - burst, 0) / (burst * 1.6));
        var lit = blast.Mass > 0;
        var amounts = lit ? new float4(1.7f, 1.2f, 0, (float)density) : new float4(1.1f, 0, 0.1f, -0.05f);

        if (fading > 0.02 && count < MostSources) {

            _header.Sources[count++] = new BlastSource {

                Place = new float4(SpaceMath.ToFloat(ball.Place), (float)(blast.Radius * (0.16 + 0.42 * grown))),
                Push = new float4(SpaceMath.ToFloat(ball.Push), (float)fading),
                Amounts = amounts,

            };

        }

        for (var i = 0; i < Lobes; i++) {

            var way = double3.Normalize(new double3(random.NextDouble() * 2 - 1, random.NextDouble() * 1.5 - 0.35, random.NextDouble() * 2 - 1));
            var far = 0.45 + 0.75 * random.NextDouble();
            var wide = 0.10 + 0.16 * random.NextDouble();

            if (fading < 0.05 || count >= MostSources) {

                continue;

            }

            var place = ball.Place + way * (blast.Radius * far * grown);

            place.Y = Math.Max(place.Y, Math.Max(_floor, 0) + blast.Radius * wide * 0.4);

            _header.Sources[count++] = new BlastSource {

                Place = new float4(SpaceMath.ToFloat(place), (float)(blast.Radius * wide * (0.6 + 0.4 * grown))),
                Push = new float4(SpaceMath.ToFloat(ball.Push + way * (blast.Radius * far / burst * 0.4 * (1 - grown))), (float)fading),
                Amounts = amounts,

            };

        }

        // The sea stands up round it in a ring of spray.
        if (blast.Wet && _floor >= 0 && ball.Age < burst * 5 + 1.2) {

            for (var i = 0; i < 10 && count < MostSources; i++) {

                var way = (i + 0.7 * random.NextDouble()) * Math.PI / 5;
                var off = blast.Radius * (0.30 + 0.18 * random.NextDouble());

                _header.Sources[count++] = new BlastSource {

                    Place = new float4((float)(ball.Place.X + Math.Cos(way) * off), (float)(_floor + blast.Radius * 0.08), (float)(ball.Place.Z + Math.Sin(way) * off), (float)(blast.Radius * 0.13)),
                    Push = new float4((float)(Math.Cos(way) * 9), (float)(Math.Sqrt(blast.Radius) * 4), (float)(Math.Sin(way) * 9), 0.8f),
                    Amounts = new float4(0.9f, 0, 1, -0.3f),

                };

            }

        }

        if (!lit || _floor < 0 || blast.Height > blast.Radius * 1.3 || count >= MostSources - 6) {

            return;

        }

        var pool = Math.Clamp(1 - (ball.Age - burst) / (blast.Wet ? 10 : 45 + 3 * Math.Cbrt(blast.Mass)), 0, 1);

        for (var i = 0; i < 4 && ball.Age > burst; i++) {

            var way = random.NextDouble() * Math.PI * 2;
            var off = blast.Radius * (0.08 + 0.42 * random.NextDouble());

            _header.Sources[count++] = new BlastSource {

                Place = new float4((float)(ball.Place.X + Math.Cos(way) * off), (float)(_floor + blast.Radius * 0.06), (float)(ball.Place.Z + Math.Sin(way) * off), (float)(blast.Radius * (0.12 + 0.10 * random.NextDouble()) * (0.4 + 0.6 * pool))),
                Push = new float4(0, (float)(Math.Sqrt(blast.Radius) * 0.7), 0, (float)(0.7 * pool)),
                Amounts = new float4(1.0f, (float)(0.80 * Math.Sqrt(pool)), 0, 0.75f),

            };

        }

    }

    private void Shine(double time) {

        var up = double3.Normalize(_base);

        foreach (var ball in _balls) {

            var blast = ball.Blast;

            if (blast.Mass <= 0) {

                continue;

            }

            var burst = Math.Max(blast.Seconds * 0.1, 0.12);
            var bright = Math.Min(ball.Age / burst + 0.25, 1) * Math.Exp(-Math.Max(ball.Age - burst, 0) / (blast.Seconds * 0.28)) + 0.03 * Math.Exp(-ball.Age / 40);
            var flicker = 1 + 0.12 * Math.Sin(time * 17 + blast.Seed % 7) * Math.Sin(time * 7.3);
            var place = _base + _frame * ball.Place + up * (blast.Radius * (0.35 + 0.8 * Math.Min(ball.Age / blast.Seconds, 1)));
            var size = blast.Radius * (0.35 + 0.65 * Math.Min(ball.Age / burst, 1));
            var candela = Radiance * Math.PI * size * size * bright * flicker * double.Lerp(1, 0.4, blast.Fuel.Pale);

            if (candela < 1e5) {

                continue;

            }

            lights.Add(origin.ToLocal(bodies.BodyFixedToWorld(_body, place, time).Position), (float)(blast.Radius * 0.6), new float3(1, 0.52f, 0.20f) * (float)candela, shadowless: true);

        }

    }

}
