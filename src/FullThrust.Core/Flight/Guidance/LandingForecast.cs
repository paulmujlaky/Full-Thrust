using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// How fast a landing should be at each height, and how hard it brakes and on how many engines to be so.
public sealed class LandingProfile {

    // How much over the speed for fewer engines they may take over.
    private const double Early = 1.1;

    // Metres it keeps over the arms until they can bear it.
    public const double Clear = 2;

    // Speed towards a height it waits at, per metre left.
    private const double Approach = 0.8;

    private readonly double _crawl;
    private readonly double _crawlHeight;
    private readonly double _stiffness;
    private readonly double _handover;
    private readonly double[] _brakes;

    // Entry i is the speed below which the engine count i from the end takes over, the last one without a bound.
    private readonly double[] _speeds;

    public LandingProfile(PhaseData phase) {

        var count = Math.Max(phase.Engines.Count, 1);

        _crawl = phase.Get("crawl", 2.5);
        _crawlHeight = phase.Get("crawlHeight", 12);
        _stiffness = phase.Get("stiffness", 0.9);
        _handover = phase.Get("handover", 0.85);
        _brakes = new double[count];
        _speeds = new double[count];

        for (var i = 0; i < count; i++) {

            _brakes[i] = Math.Max(phase.Get("brake", i, 5), 0.1);
            _speeds[i] = i < count - 1 ? phase.Get("speeds", i, 1e9) : double.PositiveInfinity;

        }

    }

    // Share of its thrust each engine is held to, so that the first set of them together never pushes harder than mostPush, metres per second squared.
    public static double Most(GuideContext context, int count) {

        var push = context.Phase.Get("mostPush", 0);

        return push > 0 && count >= context.Phase.Engines[0] ? Math.Min(push * context.Mass / EngineSelector.Thrust(context.Vessel.Vehicle, context.Stage, context.Phase.Engines[0], context.Pressure), 1) : 1;

    }

    // Speed below which the first set of engines makes way for the next.
    public double FirstChange => _speeds.Length > 1 ? _speeds[^2] : 0;

    // Speed allowed at a height above the resting point: a steady crawl at the end, harder braking further up.
    public double Speed(double height) {

        var speed = _crawl;
        var bottom = _crawlHeight;

        for (var i = 0; ; i++) {

            var next = _speeds[i];
            var top = bottom + (next * next - speed * speed) / (2 * _brakes[i]);

            if (height <= top) {

                return Math.Sqrt(speed * speed + 2 * _brakes[i] * Math.Max(0, height - bottom));

            }

            speed = next;
            bottom = top;

        }

    }

    public double Brake(double height, double speed) {

        var i = 0;

        while (speed > _speeds[i]) {

            i++;

        }

        return height > _crawlHeight ? _brakes[i] : 0;

    }

    // Slows down to stop at a height to wait at. Only ever cuts in close to the arms, below the last change of engines.
    public (double Speed, double Brake) Wait(double height, double gate, double speed, double brake) {

        var above = Math.Max(height - gate, 0);
        var firm = _brakes[0] * 1.5;
        var ease = firm / (Approach * Approach);
        var slow = above < ease ? Approach * above : Math.Sqrt(firm * (2 * above - ease));

        return gate > 0 && slow < speed && speed < _speeds[0] ? (slow, Math.Min(Approach * slow, firm)) : (speed, brake);

    }

    // Upward acceleration that keeps to a wanted speed. How fast that falls depends on how fast the height does.
    public double Push(double gravity, double brake, double speed, double wanted) {

        return Math.Clamp(gravity + brake * Math.Clamp(speed / Math.Max(wanted, 0.1), 0, 1.5) + (speed - wanted) * _stiffness, 1, 200);

    }

    // Whether the next, smaller set of engines could do all the braking meant for the one at an index.
    public bool Covers(int index, double weight, double mass, double available) => index < _brakes.Length - 1 && weight + mass * _brakes[^(index + 1)] < available * _handover;

    // Whether the next, smaller set of engines can take over from the one at an index.
    public bool HandsOver(int index, double speed, double needed, double available) => index < _speeds.Length - 1 && speed < _speeds[_speeds.Length - 2 - index] * Early && needed < available * _handover;

}

// Flies the rest of a landing ahead of time as if told to stand straight up from now on; what that misses by is what steering has to make up.
public sealed class LandingForecast {

    // Below this much of the way upright the engines only turn the hull.
    public const double Tipping = 0.7;

    private const double Step = 0.1;
    private const int Longest = 600;

    // Slope off the flow at which the air's push on a leaning hull is measured.
    private const double Probe = 0.2;

    private struct Course {

        // Entry in the phase's engine counts.
        public int Count;

        // Seconds the arms still take to close.
        public double Open;

        // Of the pivot, along the pad's axes, from where the vehicle comes to rest.
        public double3 Place;
        public double3 Velocity;

        // The way the engines push, and how that turns.
        public double3 Line;
        public double3 Turn;

        // Sideways acceleration by a unit of lean, and lost a second by a unit of drift, along each axis.
        public double3 Gain;
        public double3 Damping;

    }

    private readonly Course[] _path = new Course[Longest + 1];
    private int _last;

    private LandingProfile _profile = null!;
    private double _gravity;
    private double _grip;

    // Height at which the arms start to close.
    private double _closeBelow;

    // Engines that swing to turn the hull also throw its middle aside, and only a point this far ahead of that stays on course: the pivot, which is what gets followed.
    private double _pivot;

    // From there to what has to come to rest, along the hull, and how far the hull stands off the line of its engines.
    private double _reach;
    private double3 _trim;

    // Seconds until all engines push and what those already up give, the share of full thrust at their floor, and the turn they make at full swing by a unit of push.
    private double _late;
    private double _burning;
    private double _floor;
    private double _swing;
    private double[] _full = [];

    // Acceleration by the air per square of speed: across a hull in line with it, across it broadside, and along it.
    private double3 _lift;
    private double _cross;
    private double _drag;

    // Seconds until it is down.
    public double Arrival { get; private set; }

    // How fast it still falls then, and the speed the engines take off on the way.
    public double Impact { get; private set; }

    public double Effort { get; private set; }

    // Share of the engines' push that a lean turns into sideways motion right now: the air on the hull works against it, all of it at some speed and more above.
    public double Authority { get; private set; }

    // Acceleration to ask of the engines, never below the floor of the first set while it tips.
    public double Thrust(double up, double speed, double upright) {

        var least = _full[0] * _floor;

        return upright < Tipping ? least : Math.Max(up / upright, speed > _profile.FirstChange ? least : 0);

    }

    // With no more than so many sound engines, all of them if `whole` whatever burns now.
    public void Run(GuideContext context, LandingProfile profile, in GuideState state, double3 offset, double atLeast, int sound, bool whole) {

        var vessel = context.Vessel;
        var toPad = doubleQuat.Conjugate(context.PadToWorld);
        var stage = context.StageDefinition;
        var engine = vessel.Vehicle.Engines[stage.Engines[0]];
        var center = vessel.Mass.CenterOfMass.Y;
        var nose = toPad * context.Nose;
        var line = toPad * (vessel.Rotation * context.ThrustLine());
        var counts = context.Phase.Engines;

        _profile = profile;
        _gravity = context.Gravity;
        _grip = context.Phase.Get("grip", 1);
        _closeBelow = context.Catch?.CloseBelow ?? 0;
        _pivot = vessel.Mass.Inertia.Diagonal.X / (context.Mass * (center - engine.Position.Y));
        _reach = stage.Base + (state.Away ? stage.Foot : context.Catch?.Height ?? stage.Foot) - center - _pivot;
        _trim = nose - line;
        (_late, _burning) = Starting(context);
        _floor = engine.Engine.Data.MinThrottle;
        _swing = Math.Sin(engine.Engine.Data.GimbalDeg * Math.PI / 180) / _pivot;

        if (_full.Length != counts.Count) {

            _full = new double[counts.Count];

        }

        for (var i = 0; i < counts.Count; i++) {

            _full[i] = EngineSelector.Thrust(vessel.Vehicle, context.Stage, Math.Min(counts[i], sound), context.Pressure) * LandingProfile.Most(context, counts[i]) / context.Mass;

        }

        var density = vessel.Environment.Air.Density;
        var mach = vessel.Environment.Mach;

        // The engines and the fins hold the lean between them, by what each can do.
        var lever = center - engine.Position.Y;
        var swing = Math.Max(vessel.Thrust, _full[0] * _floor * context.Mass) * Math.Sin(engine.Engine.Data.GimbalDeg * Math.PI / 180) * lever;

        _cross = -FlightDynamics.AirForce(vessel, double3.UnitX, density, mach).X / context.Mass;
        _drag = FlightDynamics.AirForce(vessel, -double3.UnitY, density, mach).Y / context.Mass;

        // Strakes and the like push harder on one side of a hull than on another.
        var liftX = Lift(context, toPad, double3.UnitX, swing, lever);

        _lift = new double3(liftX, liftX, Lift(context, toPad, double3.UnitZ, swing, lever));

        var turn = toPad * vessel.AngularVelocity;

        _path[0] = new Course {

            Count = whole ? 0 : Math.Max(counts.IndexOf(state.Engines), 0),
            Open = !state.Away && context.Pad is LaunchPad tower ? tower.SecondsToClose(stage.Radius) : 0,

            Place = offset - nose * _reach,
            Velocity = context.GroundVelocity + double3.Cross(turn, nose) * _pivot,

            Line = line,
            Turn = turn,

        };

        Effort = 0;

        for (_last = 0; _last < Longest && (_last * Step < atLeast || Height(_path[_last]) > 0); _last++) {

            _path[_last + 1] = Advance(ref _path[_last], _last * Step);

        }

        _path[_last].Gain = _path[Math.Max(_last - 1, 0)].Gain;
        _path[_last].Damping = _path[Math.Max(_last - 1, 0)].Damping;
        Arrival = Time(0);
        Impact = Math.Max(-_path[Math.Min((int)(Arrival / Step), _last)].Velocity.Y, 0);

    }

    // Of a hull leaning along one of the pad's axes, its fins and engines holding the lean.
    private double Lift(GuideContext context, doubleQuat toPad, double3 axis, double swing, double lever) {

        var vessel = context.Vessel;
        var way = doubleQuat.Conjugate(toPad * vessel.Rotation) * axis;
        var fins = 0.0;

        way.Y = 0;
        way = double3.Normalize(way);

        for (var p = 0; p < vessel.Parts.Length; p++) {

            fins += Math.Abs(vessel.SteerEffect[p].Z * way.X - vessel.SteerEffect[p].X * way.Z) * vessel.Vehicle.Parts[p].SteerRange;

        }

        var flow = way * Math.Sin(Probe) - double3.UnitY * Math.Cos(Probe);
        var leaning = FlightDynamics.TrimmedForce(vessel, flow, vessel.Environment.Air.Density, vessel.Environment.Mach, fins / Math.Max(fins + swing, 1), lever) / context.Mass;

        return (-double3.Dot(leaning, way) / Math.Sin(Probe) - _cross * Math.Sin(Probe)) / Math.Cos(Probe);

    }

    // Seconds until it is down to a height.
    public double Time(double height) {

        var i = 0;

        while (i < _last && Height(_path[i]) > height) {

            i++;

        }

        if (i == 0) {

            return 0;

        }

        var above = Height(_path[i - 1]);
        var below = Height(_path[i]);

        return (i - 1 + Math.Clamp((above - height) / Math.Max(above - below, 1e-6), 0, 1)) * Step;

    }

    // Lean of the engines' line to ask for now, as a slope: the start of the least leaning that has what must arrive in place, at rest and upright by a time for each axis.
    public double3 Steer(double timeX, double timeZ, bool anywhere) {

        var x = Sample(timeX);
        var z = Sample(timeZ);

        return new double3(Steer(double3.UnitX, timeX, x, anywhere), 0, Steer(double3.UnitZ, timeZ, z, anywhere));

    }

    // Goes back from the end to find how much each moment's lean still changes there, and shares the miss out over them all.
    private double Steer(double3 axis, double time, (double3 Place, double3 Drift, double3 Lean) end, bool anywhere) {

        var stiff = _grip * _grip;
        var ease = 2 * FlightDynamics.SasDamping * _grip;

        // What place, drift and lean at the end gain by a unit of each now, and the sums of their products over the way.
        var byPlace = anywhere ? double3.Zero : double3.UnitX;
        var byDrift = double3.UnitY;
        var byLean = double3.UnitZ + byPlace * _reach;
        var bySwing = double3.Zero;
        var x = double3.UnitX * 1e-9;
        var y = double3.UnitY * 1e-9;
        var z = double3.UnitZ * 1e-9;
        var i = Math.Min((int)(time / Step), _last);

        for (var step = time - i * Step; i >= 0; i--, step = Step) {

            var asked = bySwing * stiff;

            x += asked * (asked.X * step);
            y += asked * (asked.Y * step);
            z += asked * (asked.Z * step);

            var turned = byLean;

            byLean += (byDrift * double3.Dot(axis, _path[i].Gain) - asked) * step;
            byDrift += (byPlace - byDrift * double3.Dot(axis, _path[i].Damping)) * step;
            bySwing += (turned - bySwing * ease) * step;

        }

        var miss = new double3(anywhere ? 0 : double3.Dot(axis, end.Place), double3.Dot(axis, end.Drift), double3.Dot(axis, end.Lean));
        var volume = double3.Dot(x, double3.Cross(y, z));
        var share = new double3(double3.Dot(miss, double3.Cross(y, z)), double3.Dot(x, double3.Cross(miss, z)), double3.Dot(x, double3.Cross(y, miss))) / volume;

        return -double3.Dot(bySwing * stiff, share);

    }

    private (double3 Place, double3 Drift, double3 Lean) Sample(double time) {

        var i = Math.Min((int)(time / Step), _last - 1);
        var share = time / Step - i;
        var from = _path[i];
        var to = _path[i + 1];

        return (double3.Lerp(from.Place + (from.Line + _trim) * _reach, to.Place + (to.Line + _trim) * _reach, share), double3.Lerp(from.Velocity, to.Velocity, share), double3.Lerp(from.Line, to.Line, share));

    }

    private double Height(in Course course) => course.Place.Y + course.Line.Y * _reach;

    private Course Advance(ref Course course, double time) {

        var next = course;
        var along = double3.Dot(course.Velocity, course.Line);
        var across = course.Velocity - course.Line * along;
        var air = -(across * _lift * Math.Abs(along) + across * (_cross * across.Length())) - course.Line * (_drag * along * Math.Abs(along));
        var speed = -course.Velocity.Y;
        var height = Height(course);
        var (wanted, brake) = _profile.Wait(height, course.Open > 0 ? LandingProfile.Clear : 0, _profile.Speed(height), _profile.Brake(height, speed));
        var up = Math.Max(_profile.Push(_gravity, brake, speed, wanted) - Math.Max(air.Y, 0), 1);

        next.Open -= height < _closeBelow ? Step : 0;

        if (time > 1 && _profile.HandsOver(course.Count, speed, up, _full[Math.Min(course.Count + 1, _full.Length - 1)])) {

            next.Count++;

        }

        var full = time < _late ? Math.Min(_burning, _full[next.Count]) : _full[next.Count];
        var thrust = Math.Clamp(Thrust(up, speed, course.Line.Y), full * _floor, full);

        course.Damping = _lift * Math.Abs(along) + new double3(2 * _cross * across.Length());
        course.Gain = new double3(thrust * Math.Max(course.Line.Y, 0)) - course.Damping * Math.Abs(along);

        if (time <= 0) {

            Authority = Math.Min(Math.Abs(course.Gain.X), Math.Abs(course.Gain.Z)) / Math.Max(thrust, 1);

        }

        // Only as hard as the engines' swing turns it.
        var spin = double3.NormalizeOrZero(double3.Cross(course.Line, double3.UnitY)) * (GuideMath.Angle(course.Line, double3.UnitY) * _grip * _grip) - course.Turn * (2 * FlightDynamics.SasDamping * _grip);

        Effort += height > 0 ? thrust * Step : 0;
        next.Turn += GuideMath.Clamp(spin, thrust * _swing) * Step;
        next.Line = double3.Normalize(course.Line + double3.Cross(next.Turn, course.Line) * Step);
        next.Velocity += (next.Line * (thrust - next.Turn.LengthSquared() * _pivot) + air - double3.UnitY * _gravity) * Step;
        next.Place += (course.Velocity + next.Velocity) * (Step / 2);

        return next;

    }

    // Seconds until all the engines asked for push, and the full acceleration by those that do.
    private static (double Late, double Burning) Starting(GuideContext context) {

        var late = 0.0;
        var burning = 0.0;

        foreach (var e in context.StageDefinition.Engines) {

            var state = context.Vessel.Engines[e];

            if (!context.Vessel.EngineOn[e] || state.Failed) {

                continue;

            }

            var engine = context.Vessel.Vehicle.Engines[e].Engine;

            if (state.Phase == EnginePhase.Running) {

                burning += engine.ThrustAt(context.Pressure) / context.Mass;

            } else {

                late = Math.Max(late, engine.Data.Cycle.MainAt + engine.Data.Cycle.Rise * 0.5 - (state.Phase == EnginePhase.Starting ? state.Clock : 0));

            }

        }

        return (late, burning);

    }

}
