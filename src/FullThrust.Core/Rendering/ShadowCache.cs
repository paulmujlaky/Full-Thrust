// After Overclock.js (MIT), shadow-cache.js, shadow-ledger.js and sun-grid.js.
using Brutal.Numerics;

namespace FullThrust.Core.Rendering;

public enum ShadowAction {

    // The map still holds.
    Keep,

    // What stands still holds; what moves is drawn anew over it.
    Movers,

    // All of it is drawn, first what stands still, then what moves.
    Whole,

    // Nothing is kept: the ground passes too fast, or the view rides along with something.
    Live,

}

// Texels of a map.
public readonly record struct ShadowRect(int X, int Y, int Width, int Height) {

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public ShadowRect Union(ShadowRect other) {

        if (IsEmpty) {

            return other;

        }

        if (other.IsEmpty) {

            return this;

        }

        var x = Math.Min(X, other.X);
        var y = Math.Min(Y, other.Y);

        return new ShadowRect(x, y, Math.Max(X + Width, other.X + other.Width) - x, Math.Max(Y + Height, other.Y + other.Height) - y);

    }

}

// The stretch of the view a map shades, between two depths, by the camera's axes in the ground's frame.
public readonly record struct ShadowSlice(double3 Right, double3 Up, double3 Back, double TanX, double TanY, double First, double End) {

    // How far its corners reach along an axis, from the eye.
    public (double Low, double High) Along(double3 axis) {

        var middle = -double3.Dot(Back, axis);
        var spread = TanX * Math.Abs(double3.Dot(Right, axis)) + TanY * Math.Abs(double3.Dot(Up, axis));

        return (Math.Min(First * (middle - spread), End * (middle - spread)), Math.Max(First * (middle + spread), End * (middle + spread)));

    }

    public bool Holds(double depth, double radius) => depth + radius > First && depth - radius < End;

}

// Decides which sun maps are drawn in a frame. A map stays where it is on the ground, and what has become untrue of it is counted in texels.
public sealed class ShadowCache {

    public const int MaxMaps = 4;

    // Texels a map may be wrong by before it is drawn in its turn, and before it is drawn as often as an uncached one.
    private const double Noticed = 0.25;
    private const double Late = 1;

    // The way the eye goes, as a share of a map's half-width, that counts as a texel: levels of detail follow the eye.
    private const double Walk = 0.08;

    // Texels a change in the ground or its plants counts for at once, and more with every frame it waits.
    private const double Changed = 0.3;
    private const double Waiting = 0.05;

    // Texels kept free at a map's edge for the filter.
    private const double Rim = 12;

    // Radians beyond which the light is another one rather than the same one further on.
    private const double Leap = 0.01;

    // A map whose spare rim lasts under two frames is not worth keeping, nor for this many frames after.
    private const double Fast = 0.5;
    private const int Calm = 15;

    private struct Map {

        public bool Valid;
        public bool Broken;
        public bool Stirred;

        // Texels lie along right and up; light points to the sun.
        public double3 Center;
        public double3 Right;
        public double3 Up;
        public double3 Light;
        public double Radius;

        public double3 Eye;
        public long Drawn;

        public bool Known;
        public ulong Stamp;
        public double Swayed;
        public double Sway;
        public long StaleSince;

        public ShadowSlice Slice;
        public double Wanted;
        public int Period;
        public double Debt;
        public long LiveUntil;

        public ShadowAction Action;

    }

    private readonly Map[] _maps = new Map[MaxMaps];
    private readonly int _resolution;

    private GroundFrame _ground;
    private double3 _light;
    private double3 _worldLight;
    private long _frame;
    private bool _placed;

    public ShadowCache(int resolution) {

        _resolution = resolution;

    }

    public int Count { get; private set; }

    // How far the eye went over the ground since the last frame.
    public double3 EyeStep { get; private set; }

    public ref readonly GroundFrame Ground => ref _ground;

    public ShadowAction Action(int map) => _maps[map].Action;

    public bool Kept(int map) => _maps[map].Valid;

    public double3 Center(int map) => _maps[map].Center;

    public double Radius(int map) => _maps[map].Radius;

    public double Texel(int map) => 2 * _maps[map].Radius / _resolution;

    public (double3 Right, double3 Up, double3 Light) Axes(int map) => (_maps[map].Right, _maps[map].Up, _maps[map].Light);

    // Forgets every map, for when none of them was drawn as decided or all show something else.
    public void Reset() {

        for (var i = 0; i < MaxMaps; i++) {

            _maps[i].Valid = false;

        }

    }

    // A frame begins; light points to the sun in the world.
    public void Begin(in GroundFrame ground, double3 light, int count) {

        _frame++;

        Count = Math.Clamp(count, 0, MaxMaps);

        light = double3.Normalize(light);

        if (!_placed || ground.Body != _ground.Body || (light - _worldLight).Length() > Leap) {

            Reset();

        }

        EyeStep = _placed && ground.Body == _ground.Body ? ground.Eye - _ground.Eye : double3.Zero;

        _ground = ground;
        _light = ground.Direction(light);
        _worldLight = light;
        _placed = true;

        for (var i = Count; i < MaxMaps; i++) {

            _maps[i].Valid = false;

        }

    }

    // The state of what a kept map shows, as the last frame drew it: a stamp of the ground and its plants, and metres they have swayed so far.
    public void Observe(int index, ulong stamp, double swayed) {

        ref var map = ref _maps[index];

        if (!map.Valid) {

            return;

        }

        if (!map.Known) {

            map.Known = true;
            map.Stamp = stamp;
            map.Swayed = swayed;

        }

        if (stamp != map.Stamp) {

            map.Stamp = stamp;
            map.StaleSince = map.StaleSince > 0 ? map.StaleSince : _frame;

        }

        map.Sway = Math.Abs(swayed - map.Swayed);

    }

    // What a map has to show in this frame, and what it owes. Radius bounds the slice, margin is what the map is drawn wider by, and period the frames between draws of an uncached map.
    public void Plan(int index, in ShadowSlice slice, double radius, double margin, int period) {

        ref var map = ref _maps[index];

        map.Slice = slice;
        map.Wanted = radius * (1 + margin);
        map.Period = Math.Max(period, 1);

        if (EyeStep.Length() > Fast * margin * radius) {

            map.LiveUntil = _frame + Calm + index;

        }

        if (!map.Valid) {

            return;

        }

        if (Math.Abs(map.Radius - map.Wanted) > map.Wanted * 1e-3 || !Covers(map)) {

            map.Broken = true;

        }

        map.Debt = double3.Cross(map.Light, _light).Length() * _resolution / 2
            + (_ground.Eye - map.Eye).Length() / (Walk * map.Radius)
            + map.Sway / Texel(index)
            + (map.StaleSince > 0 ? Changed + Waiting * (_frame - map.StaleSince) : 0);

    }

    // The view goes along with something in this map, whose shadows on itself hold still only on texels of its own.
    public void Ride(int index) => _maps[index].LiveUntil = _frame + Calm + index;

    // Metres across a texel of the map asked for in this frame.
    public double WantedTexel(int index) => 2 * _maps[index].Wanted / _resolution;

    public bool Shows(int index, double3 center, double radius) => _maps[index].Slice.Holds(double3.Dot(_ground.Eye - center, _maps[index].Slice.Back), radius);

    // Something drawn as standing still has moved.
    public void Break(int index) => _maps[index].Broken = true;

    // Something drawn over it has moved.
    public void Stir(int index) => _maps[index].Stirred = true;

    // Draws what has to be drawn, or else the one map that owes the most.
    public void Settle() {

        var worst = -1;
        var busy = false;

        for (var i = 0; i < Count; i++) {

            ref var map = ref _maps[i];

            if (_frame < map.LiveUntil) {

                map.Valid = false;
                map.Action = ShadowAction.Live;

                continue;

            }

            if (!map.Valid || map.Broken || map.Debt >= Late && (_frame + i) % map.Period == 0) {

                Place(ref map);
                busy = true;

                continue;

            }

            map.Action = map.Stirred ? ShadowAction.Movers : ShadowAction.Keep;
            map.Stirred = false;

            if (map.Debt >= Noticed && _frame - map.Drawn >= map.Period && (worst < 0 || map.Debt > _maps[worst].Debt)) {

                worst = i;

            }

        }

        if (!busy && worst >= 0) {

            Place(ref _maps[worst]);

        }

    }

    // Whether what lies in a ball could cast into a map; what is nearer the sun than the map always can.
    public bool Touches(int index, double3 center, double radius) {

        ref readonly var map = ref _maps[index];

        var offset = center - map.Center;
        var reach = map.Radius + radius;

        return Math.Abs(double3.Dot(offset, map.Right)) < reach && Math.Abs(double3.Dot(offset, map.Up)) < reach && double3.Dot(offset, map.Light) > -reach;

    }

    // The texels a ball can shade.
    public ShadowRect Footprint(int index, double3 center, double radius) {

        ref readonly var map = ref _maps[index];

        var offset = center - map.Center;
        var (x, width) = Span(double3.Dot(offset, map.Right), radius, map.Radius);
        var (y, height) = Span(double3.Dot(offset, map.Up), radius, map.Radius);

        return new ShadowRect(x, y, width, height);

    }

    private (int Start, int Length) Span(double middle, double radius, double half) {

        // Two texels more, for depth bias and rounding.
        var low = (int)Math.Clamp(Math.Floor(((middle - radius) / half + 1) * 0.5 * _resolution) - 2, 0, _resolution);
        var high = (int)Math.Clamp(Math.Ceiling(((middle + radius) / half + 1) * 0.5 * _resolution) + 2, 0, _resolution);

        return (low, high - low);

    }

    private bool Covers(in Map map) => Within(map, map.Right) && Within(map, map.Up) && Within(map, map.Light);

    private bool Within(in Map map, double3 axis) {

        var (low, high) = map.Slice.Along(axis);
        var eye = double3.Dot(_ground.Eye - map.Center, axis);
        var reach = map.Radius * (1 - 2 * Rim / _resolution);

        return eye + low >= -reach && eye + high <= reach;

    }

    // Lays the map's middle over the slice's, on whole texels counted from where it last lay, so that its edges neither crawl as it follows the eye nor jump as the sun turns.
    private void Place(ref Map map) {

        var near = map.Radius > 0 && (map.Center - _ground.Eye).Length() < 1e5 && (map.Light - _light).Length() < Leap;
        var side = near ? double3.Cross(map.Up, _light) : double3.Cross(Math.Abs(_light.Y) < 0.99 ? double3.UnitY : double3.UnitX, _light);
        var from = near ? map.Center : _ground.Eye;

        map.Light = _light;
        map.Right = double3.Normalize(side);
        map.Up = double3.Cross(_light, map.Right);
        map.Radius = map.Wanted;

        var texel = 2 * map.Radius / _resolution;
        var offset = _ground.Eye - from;

        map.Center = from
            + map.Right * (Math.Round((double3.Dot(offset, map.Right) + Middle(map.Slice, map.Right)) / texel) * texel)
            + map.Up * (Math.Round((double3.Dot(offset, map.Up) + Middle(map.Slice, map.Up)) / texel) * texel)
            + map.Light * (double3.Dot(offset, map.Light) + Middle(map.Slice, map.Light));

        map.Eye = _ground.Eye;
        map.Drawn = _frame;
        map.Action = ShadowAction.Whole;
        map.Valid = true;
        map.Broken = false;
        map.Stirred = false;
        map.Known = false;
        map.Sway = 0;
        map.StaleSince = 0;

    }

    private static double Middle(in ShadowSlice slice, double3 axis) {

        var (low, high) = slice.Along(axis);

        return (low + high) / 2;

    }

}
