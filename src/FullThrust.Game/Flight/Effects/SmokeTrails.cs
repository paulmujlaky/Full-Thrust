using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Flight.Exhaust;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Flight.Effects;

// Mirrors SmokeNode in Shaders/smoke_common.glsl (std430, 96 bytes).
[StructLayout(LayoutKind.Sequential)]
public struct GpuSmokeNode {

    // xyz render-local middle, w radius of each jet.
    public float4 PositionRadius;

    // xyz from the middle to one of two jets side by side, w extinction per metre.
    public float4 ApartExtinction;

    // xyz across the way, w how hot: 1 at the bell, 0 where the flame ends, below that smoke.
    public float4 RightHeat;

    // xyz square to the plane where two stretches meet, w 1 for ice.
    public float4 JointIce;

    // Billows along the way as they race out of the bell and as they come to rest, how far they have come to rest, and age in seconds.
    public float4 Look;

    // x length of the flame; yzw a point on the axis of the liquid engines it burns beside, zero without any.
    public float4 Flame;

}

// The unbroken column that burning solid propellant leaves, from the fire at the bell to smoke that hangs in the wind, and the ice that other exhaust freezes to in cold air.
public sealed class SmokeTrails(FlightSimulation simulation, CelestialSystem bodies, FloatingOrigin origin, ExhaustSystem exhaust, AeroSystem aero) {

    public const int Capacity = 1280;

    // Marks a stretch in the order of drawing of which only one half is: mirrored in Shaders/smoke_common.glsl.
    private const int FarHalf = 1 << 16;
    private const int NearHalf = 2 << 16;

    // Share of the air at sea level under which nothing holds smoke together.
    private const double ThinnestAir = 0.0004;

    // A pair of SLS boosters at sea level: newtons, and metres their flame reaches.
    private const double FullThrust = 2.92e7;
    private const double FullFlame = 185;
    private const double LongestFlame = 2.4;

    // Seconds the flame takes to get there, and flame lengths after which the jet has come to rest.
    private const double Burning = 0.24;
    private const double Rest = 1.75;

    // Metres a jet widens each metre.
    private const double Spread = 0.145;

    // Metres that smoke runs out along the ground under a full flame, the seconds that takes, and the height within which it does.
    private const double SkirtReach = 150;
    private const double SkirtSeconds = 11;
    private const double SkirtHeight = 190;

    private const double SmokeLife = 420;
    private const double IceLife = 420;

    // Seconds after which exhaust begins to freeze, and has.
    private const double Cooling = 0.10;
    private const double Frozen = 0.65;

    // Square metres that a kilogram of exhaust hides, by its share of alumina or ice.
    private const double SmokeCover = 120;
    private const double IceCover = 46;

    private const double ExhaustSpeed = 2700;

    // Metres of billow each unit along the way stands for with a full flame, at the bell and at rest.
    private const double NearBillow = 24;
    private const double FarBillow = 46;

    // How hot a column is as far down as the jets out of the bells reach.
    private const float Jets = 0.72f;

    // How far down the exhaust of liquid engines shows beside it, in lengths of its flame.
    private const double CoreReach = 2.2;

    // How close together the way is noted down, in seconds and metres.
    private const double LeastTime = 0.04;
    private const double LeastWay = 9;
    private const double Tidying = 0.5;

    // Ages at which the young end is drawn, so that it holds still behind the bell whenever the way is noted down.
    private static readonly double[] Ages = [0, 0.002, 0.006, 0.013, 0.023, 0.036, 0.052, 0.072, 0.096, 0.125, 0.16, 0.20, 0.25, 0.31, 0.38, 0.46, 0.56, 0.68, 0.82, 1.0, 1.25, 1.55, 1.9];

    private struct Breath {

        // Where it left the bell and which way, over the turning body, and metres from its middle where the ground lies.
        public double3 Place;
        public double3 Heading;
        public double3 Apart;
        public double3 Right;
        public double Floor;

        public double Time;
        public double Width;
        public double Flame;
        public double Cover;

        // Share of the longest life that ice lasts.
        public double Life;
        public double Thin;

        public double Near;
        public double Far;

    }

    private sealed class Trail {

        public int Vessel;
        public int Group;
        public int Body;
        public bool Ice;

        // Where the liquid engines beside it burn and which way, in the world.
        public (double3 Exit, double3 Axis)? Core;
        public bool Live;
        public bool Fed;
        public double Tidied;

        // Oldest first; while it is live the last is what leaves the bell now.
        public readonly List<Breath> Breaths = [];

    }

    private readonly List<Trail> _trails = [];
    private readonly List<(double3 Exit, double3 Axis, double Width, double Thrust)> _jets = [];
    private readonly List<(Breath Breath, double Age)> _drawn = [];

    private readonly GpuSmokeNode[] _nodes = new GpuSmokeNode[Capacity];
    private readonly int[] _behind = new int[Capacity];
    private readonly int[] _front = new int[Capacity];
    private readonly float[] _behindKeys = new float[Capacity];
    private readonly float[] _frontKeys = new float[Capacity];

    private double _last = double.NaN;

    public WeatherSystem? Weather { get; set; }

    public ReadOnlySpan<GpuSmokeNode> Nodes => _nodes.AsSpan(0, NodeCount);

    // The first node of each stretch and which half of it, farthest stretch first: those beyond the exhaust, and those before it.
    public ReadOnlySpan<int> Behind => _behind.AsSpan(0, BehindCount);

    public ReadOnlySpan<int> Front => _front.AsSpan(0, FrontCount);

    public int NodeCount { get; private set; }

    public int BehindCount { get; private set; }

    public int FrontCount { get; private set; }

    public void Clear() => _trails.Clear();

    public void Update(double time, double3 camera) {

        var seconds = double.IsNaN(_last) ? 0 : time - _last;

        if (seconds < 0) {

            _trails.Clear();

        }

        _last = time;

        if (seconds > 0) {

            Drift(seconds, time);

            foreach (var trail in _trails) {

                trail.Fed = false;

            }

            foreach (var vessel in simulation.Vessels) {

                Breathe(vessel, seconds, time);

            }

            foreach (var trail in _trails) {

                trail.Live &= trail.Fed;
                Tidy(trail, time);

            }

            _trails.RemoveAll(t => !t.Live && t.Breaths.Count < 2);

        }

        Gather(time, camera);

    }

    private void Breathe(Vessel vessel, double seconds, double time) {

        var environment = vessel.Environment;
        var thickness = environment.Air.Density / EngineDefinition.SeaLevelDensity;

        if (thickness < ThinnestAir || vessel.Situation != VesselSituation.Flying) {

            return;

        }

        _jets.Clear();

        for (var e = 0; e < vessel.Engines.Length; e++) {

            var engine = vessel.Vehicle.Engines[e].Engine.Data;
            var thrust = vessel.Engines[e].Thrust * exhaust.SmokeTrail(engine);

            if (thrust > 0) {

                var (exit, axis) = ExhaustSystem.BellOf(vessel, e);

                _jets.Add((exit, axis, engine.ExitDiameter * 0.5, thrust));

            }

        }

        // Two motors across from each other run together into one column.
        var pairs = _jets.Count / 2;

        for (var i = 0; i < Math.Max(_jets.Count - pairs, 0); i++) {

            var one = _jets[i];

            if (i + pairs < _jets.Count && i < pairs) {

                var two = _jets[i + pairs];

                Feed(vessel, i, (one.Exit + two.Exit) * 0.5, double3.Normalize(one.Axis + two.Axis), (one.Exit - two.Exit) * 0.5, one.Width, one.Thrust + two.Thrust, SmokeCover, 0, seconds, time);

            } else {

                Feed(vessel, i, one.Exit, one.Axis, double3.Zero, one.Width, one.Thrust, SmokeCover, 0, seconds, time);

            }

        }

        var core = Core(vessel);

        foreach (var trail in _trails) {

            if (trail.Fed && !trail.Ice && trail.Vessel == vessel.Id) {

                trail.Core = core;

            }

        }

        if (_jets.Count == 0 && aero.TrailLife(vessel) is > 0 and var life) {

            Freeze(vessel, life, seconds, time);

        }

    }

    // The middle of what burns besides solid motors.
    private (double3, double3)? Core(Vessel vessel) {

        var exit = double3.Zero;
        var axis = double3.Zero;
        var thrust = 0.0;

        for (var e = 0; e < vessel.Engines.Length; e++) {

            if (vessel.Engines[e].Thrust > 0 && exhaust.SmokeTrail(vessel.Vehicle.Engines[e].Engine.Data) <= 0) {

                var bell = ExhaustSystem.BellOf(vessel, e);

                exit += bell.Exit * vessel.Engines[e].Thrust;
                axis += bell.Axis * vessel.Engines[e].Thrust;
                thrust += vessel.Engines[e].Thrust;

            }

        }

        return thrust > 0 ? (exit / thrust, double3.Normalize(axis)) : null;

    }

    private void Freeze(Vessel vessel, double life, double seconds, double time) {

        var exit = double3.Zero;
        var axis = double3.Zero;
        var width = 0.0;
        var thrust = 0.0;

        for (var e = 0; e < vessel.Engines.Length; e++) {

            if (vessel.Engines[e].Thrust > 0) {

                var bell = ExhaustSystem.BellOf(vessel, e);

                exit += bell.Exit * vessel.Engines[e].Thrust;
                axis += bell.Axis * vessel.Engines[e].Thrust;
                width += Math.Pow(vessel.Vehicle.Engines[e].Engine.Data.ExitDiameter * 0.5, 2);
                thrust += vessel.Engines[e].Thrust;

            }

        }

        if (thrust > 0) {

            Feed(vessel, 0, exit / thrust, double3.Normalize(axis), double3.Zero, Math.Sqrt(width) * 1.3, thrust, IceCover, life, seconds, time);

        }

    }

    // Adds what leaves the bells now to the end of its trail; a life above 0 makes it ice.
    private void Feed(Vessel vessel, int group, double3 exit, double3 axis, double3 apart, double width, double thrust, double cover, double life, double seconds, double time) {

        var body = bodies[vessel.Environment.Body];
        var middle = bodies.StateAt(body.Index, time).Position;
        var toFixed = doubleQuat.Conjugate(body.RotationAt(time));
        var ice = life > 0;
        var trail = _trails.Find(t => t.Live && t.Vessel == vessel.Id && t.Group == group && t.Ice == ice && t.Body == body.Index);

        if (trail is null) {

            _trails.Add(trail = new Trail { Vessel = vessel.Id, Group = group, Body = body.Index, Ice = ice, Live = true });

        }

        trail.Fed = true;

        var place = toFixed * (exit - middle);
        var heading = toFixed * axis;
        var thickness = Math.Min(vessel.Environment.Air.Density / EngineDefinition.SeaLevelDensity, 1);
        var speed = Math.Max(vessel.Environment.AirSpeed, 30);
        var size = Math.Sqrt(thrust / FullThrust);
        var flame = FullFlame * size * Math.Min(1 / Math.Sqrt(Math.Max(thickness, 1e-3)), LongestFlame);
        var last = trail.Breaths.Count > 0 ? trail.Breaths[^1] : default;
        var first = trail.Breaths.Count == 0;

        var right = first ? double3.Cross(heading, Math.Abs(heading.Y) < 0.9 ? double3.UnitY : double3.UnitX) : last.Right;

        var breath = new Breath {

            Place = place,
            Heading = heading,
            Apart = toFixed * apart,
            Right = double3.Normalize(right - heading * double3.Dot(right, heading)),
            Floor = place.Length() - vessel.Environment.GroundAltitude,

            Time = time,
            Width = width,
            Flame = flame,
            Cover = thrust / ExhaustSpeed * cover / speed,
            Life = life,
            Thin = 1 - Math.Sqrt(thickness),

            Near = last.Near + seconds * flame / Burning / (NearBillow * Math.Max(size, 0.05)),
            Far = last.Far + seconds * vessel.Environment.AirSpeed / (FarBillow * Math.Max(size, 0.05)),

        };

        if (first) {

            trail.Breaths.Add(breath);
            trail.Breaths.Add(breath);

            return;

        }

        trail.Breaths[^1] = breath;

        var before = trail.Breaths[^2];

        if (time - before.Time >= LeastTime && (place - before.Place).Length() >= LeastWay) {

            trail.Breaths.Add(breath);

        }

    }

    // Metres down its jet that exhaust has got by an age.
    private static double Way(in Breath breath, double age) {

        var rest = breath.Flame * Rest;

        // A jet slows as it takes in air, so that it gets ahead by the square root of time.
        return rest * (1 - Math.Exp(-breath.Flame * Math.Sqrt(age / Burning) / rest));

    }

    private static double3 PlaceOf(in Breath breath, double age) => breath.Place + breath.Heading * Way(breath, age);

    private static double RadiusOf(in Breath breath, double age, bool ice) {

        var size = breath.Flame / FullFlame;
        var way = Way(breath, age);

        return ice
            ? breath.Width + way * 0.055 + 9 * Math.Cbrt(age) * Math.Min(size, 1.4)
            : breath.Width + way * Spread * (1 + 0.7 * breath.Thin) + 4.2 * Math.Pow(age, 0.55) * Math.Min(size, 1.6);

    }

    // How much farther out smoke gets that the ground has turned aside: it runs along it, fast at first, and piles up ever lower towards its rim.
    private static double Skirt(in Breath breath, double age, double height) {

        var size = Math.Min(breath.Flame / FullFlame, 1.2);
        var run = SkirtReach * size * (1 - Math.Exp(-age / SkirtSeconds));

        return run * Math.Exp(-Math.Max(height, 0) / (SkirtHeight * size));

    }

    private void Drift(double seconds, double time) {

        foreach (var trail in _trails) {

            var life = trail.Ice ? IceLife : SmokeLife;
            var breaths = CollectionsMarshal.AsSpan(trail.Breaths);
            var radius = bodies[trail.Body].Radius;

            for (var i = 0; i < breaths.Length; i++) {

                ref var breath = ref breaths[i];
                var age = time - breath.Time;
                var slowed = 1 - Math.Exp(-age / 1.5);
                var altitude = breath.Place.Length() - radius;

                breath.Place += ((Weather?.WindAt(breath.Place, altitude) ?? double3.Zero) + Eddy(breath.Place, altitude, time) * Math.Min(age / 12, 1)) * (slowed * seconds);

            }

            trail.Breaths.RemoveAll(b => time - b.Time > life * (trail.Ice ? b.Life : 1));

        }

    }

    // Slow swirls hundreds of metres across that kink a column as it hangs.
    private static double3 Eddy(double3 place, double altitude, double time) {

        var a = altitude / 210;
        var b = altitude / 95;

        return new double3(Math.Sin(a + time * 0.021) + 0.5 * Math.Sin(b * 1.3 + 2), Math.Sin(a * 0.8 + 1.7 - time * 0.017) + 0.5 * Math.Sin(b + 4), Math.Sin(a * 1.2 + 4.1 + time * 0.013) + 0.5 * Math.Sin(b * 0.9 + 1)) * 1.7;

    }

    // Drops what an old stretch no longer needs to keep its shape.
    private static void Tidy(Trail trail, double time) {

        if (time - trail.Tidied < Tidying) {

            return;

        }

        trail.Tidied = time;

        for (var i = trail.Breaths.Count - 3; i > 0; i--) {

            var breath = trail.Breaths[i];
            var age = time - breath.Time;

            if (age < Ages[^1] + 0.5) {

                continue;

            }

            var (from, to) = (trail.Breaths[i - 1].Place, trail.Breaths[i + 1].Place);
            var chord = to - from;
            var length = chord.Length();
            var radius = RadiusOf(breath, age, trail.Ice);
            var aside = length > 1e-3 ? double3.Cross(breath.Place - from, chord / length).Length() : 0;

            if (length < radius * 1.6 && aside < radius * 0.08) {

                trail.Breaths.RemoveAt(i);
                i--;

            }

        }

    }

    private static Breath Between(in Breath one, in Breath two, double share) => new() {

        Place = double3.Lerp(one.Place, two.Place, share),
        Heading = double3.Normalize(double3.Lerp(one.Heading, two.Heading, share)),
        Apart = double3.Lerp(one.Apart, two.Apart, share),
        Right = double3.Lerp(one.Right, two.Right, share),
        Floor = double.Lerp(one.Floor, two.Floor, share),
        Time = double.Lerp(one.Time, two.Time, share),
        Width = double.Lerp(one.Width, two.Width, share),
        Flame = double.Lerp(one.Flame, two.Flame, share),
        Cover = double.Lerp(one.Cover, two.Cover, share),
        Life = double.Lerp(one.Life, two.Life, share),
        Thin = double.Lerp(one.Thin, two.Thin, share),
        Near = double.Lerp(one.Near, two.Near, share),
        Far = double.Lerp(one.Far, two.Far, share),

    };

    private void Gather(double time, double3 camera) {

        NodeCount = 0;
        BehindCount = 0;
        FrontCount = 0;

        var eye = origin.ToLocal(camera);

        foreach (var trail in _trails) {

            Choose(trail, time);

            if (_drawn.Count >= 2 && NodeCount + _drawn.Count <= Capacity) {

                Put(trail, time, eye);

            }

        }

        Array.Sort(_behindKeys, _behind, 0, BehindCount);
        Array.Sort(_frontKeys, _front, 0, FrontCount);

    }

    // What of a trail to draw, youngest first.
    private void Choose(Trail trail, double time) {

        _drawn.Clear();

        var breaths = trail.Breaths;
        var next = breaths.Count - 1;

        if (next < 1) {

            return;

        }

        var youngest = time - breaths[next].Time;

        _drawn.Add((breaths[next], youngest));

        foreach (var age in Ages) {

            if (age <= youngest + 1e-6) {

                continue;

            }

            while (next > 0 && time - breaths[next - 1].Time < age) {

                next--;

            }

            if (next == 0) {

                break;

            }

            var (one, two) = (breaths[next - 1], breaths[next]);
            var span = two.Time - one.Time;

            _drawn.Add((Between(one, two, span > 1e-9 ? (time - age - one.Time) / span : 0), age));

        }

        for (var i = next - 1; i >= 0; i--) {

            var age = time - breaths[i].Time;

            if (age > _drawn[^1].Age + 1e-6) {

                _drawn.Add((breaths[i], age));

            }

        }

    }

    // The point of the liquid engines' axis level with a stretch that still burns beside it.
    private float3 CoreBeside(Trail trail, double3 place, double way) {

        if (!trail.Live || trail.Core is not var (exit, axis) || way > CoreReach) {

            return float3.Zero;

        }

        return origin.ToLocal(exit + axis * double3.Dot(place - exit, axis));

    }

    private void Put(Trail trail, double time, float3 eye) {

        var middle = bodies.StateAt(trail.Body, time).Position;
        var turn = bodies[trail.Body].RotationAt(time);
        var first = NodeCount;

        foreach (var (breath, age) in _drawn) {

            var way = Way(breath, age);
            var place = PlaceOf(breath, age);
            var height = place.Length() - breath.Floor;
            var radius = RadiusOf(breath, age, trail.Ice) + (trail.Ice ? 0 : Skirt(breath, age, height));
            var spent = trail.Ice ? age / (IceLife * Math.Max(breath.Life, 0.01)) : age / SmokeLife;

            // What reaches the ground is the pad's or the dust's to show.
            var clear = Math.Clamp(height / (RadiusOf(breath, age, trail.Ice) * 0.9), 0, 1);
            var share = clear * (trail.Ice ? AirPhysics.SmoothStep(Cooling, Frozen, age) * Math.Sqrt(Math.Max(1 - spent, 0)) : 1 - AirPhysics.SmoothStep(0.45, 1, spent));
            var broad = radius + breath.Apart.Length() * 0.4;
            var extinction = Math.Min(breath.Cover * share / (Math.PI * broad * broad), 6 * share / radius);

            var core = CoreBeside(trail, middle + turn * place, way / breath.Flame);

            _nodes[NodeCount++] = new GpuSmokeNode {

                PositionRadius = new float4(origin.ToLocal(middle + turn * place), (float)radius),
                ApartExtinction = new float4(SpaceMath.ToFloat(turn * breath.Apart), (float)extinction),
                RightHeat = new float4(SpaceMath.ToFloat(turn * breath.Right), trail.Ice ? -1 : (float)Math.Max(1 - way / breath.Flame, -1)),
                JointIce = new float4(0, 0, 0, trail.Ice ? 1 : 0),
                Look = new float4((float)breath.Near, (float)breath.Far, (float)AirPhysics.SmoothStep(0.35, 1.6, way / breath.Flame), (float)age),
                Flame = new float4((float)breath.Flame, core.X, core.Y, core.Z),

            };

        }

        for (var i = first; i < NodeCount; i++) {

            var ahead = _nodes[Math.Min(i + 1, NodeCount - 1)].PositionRadius.XYZ - _nodes[i].PositionRadius.XYZ;
            var behind = _nodes[i].PositionRadius.XYZ - _nodes[Math.Max(i - 1, first)].PositionRadius.XYZ;

            _nodes[i].JointIce = new float4(float3.NormalizeOrZero(float3.NormalizeOrZero(ahead) + float3.NormalizeOrZero(behind)), _nodes[i].JointIce.W);

            if (i + 1 < NodeCount && _nodes[i].ApartExtinction.W + _nodes[i + 1].ApartExtinction.W > 1e-6f && ahead.Length() > 1e-3f) {

                var place = (_nodes[i].PositionRadius.XYZ + _nodes[i + 1].PositionRadius.XYZ) * 0.5f;
                var distance = (place - eye).Length();

                // Liquid engines burn in the midst of the motors round them: what is nearer than their axis hides them, and the rest lies beyond.
                if (_nodes[i].Flame.YZW != float3.Zero && _nodes[i + 1].Flame.YZW != float3.Zero) {

                    AddBehind(i | FarHalf, distance);
                    AddFront(i | NearHalf, distance);

                } else if (!trail.Ice && _nodes[i].RightHeat.W > Jets || PuffSystem.IsBehind(exhaust.Motions.Columns, eye, place, distance)) {

                    // The bright jets by the bells always show through the start of their own column.
                    AddBehind(i, distance);

                } else {

                    AddFront(i, distance);

                }

            }

        }

    }

    private void AddBehind(int stretch, float distance) {

        _behindKeys[BehindCount] = -distance;
        _behind[BehindCount++] = stretch;

    }

    private void AddFront(int stretch, float distance) {

        _frontKeys[FrontCount] = -distance;
        _front[FrontCount++] = stretch;

    }

}
