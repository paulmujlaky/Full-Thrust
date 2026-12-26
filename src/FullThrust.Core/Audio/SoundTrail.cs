using Brutal.Numerics;

namespace FullThrust.Core.Audio;

// What a source was like at one moment. Places and velocities are fixed to the body, as its air is.
public struct Emission {

    public double Time;

    public double3 Position;
    public double3 Velocity;

    // The way the exhaust flows.
    public double3 Exhaust;

    // Levels of the engines and of the air round the hull, a metre away.
    public double Engines;
    public double Air;

    // Share of its full power that the average engine runs at, and how many run.
    public double Power;
    public double Lit;

    // The tone its engines are loudest at, in hertz.
    public double Tone;

    public double Mach;
    public double Density;
    public double Pressure;

}

// Where a source has been. Sound is slow: what is heard now left it a while ago, from somewhere else.
public sealed class SoundTrail {

    public const double Longest = 90;

    // Seconds between two moments kept; what lies between is drawn out of both.
    private const double Interval = 0.05;

    private const int Capacity = (int)(Longest / Interval) + 8;

    // Metres short of the ear that count as there.
    private const double Near = 0.25;

    // Seconds a trail may lag behind the present before it counts as ended.
    private const double Ending = 0.3;

    private const int MostSteps = 160;

    private readonly Emission[] _points = new Emission[Capacity];

    private int _first;
    private int _count;
    private double _fastest;

    public bool Empty => _count == 0;

    public Emission Latest => _points[(_first + _count - 1) % Capacity];

    public void Clear() => (_first, _count, _fastest) = (0, 0, 0);

    public void Add(in Emission now) {

        if (_count > 0 && now.Time <= Latest.Time) {

            return;

        }

        _fastest = Math.Max(_fastest, now.Velocity.Length());

        // The newest moment moves along until it is far enough from the one before it.
        if (_count > 1 && now.Time - _points[(_first + _count - 2) % Capacity].Time < Interval) {

            _points[(_first + _count - 1) % Capacity] = now;

            return;

        }

        if (_count == Capacity) {

            _first = (_first + 1) % Capacity;
            _count--;

        }

        _points[(_first + _count++) % Capacity] = now;

    }

    public Emission At(double time) {

        var low = 0;
        var high = _count - 1;

        if (time >= Latest.Time) {

            return Latest;

        }

        while (high - low > 1) {

            var middle = (low + high) / 2;

            (low, high) = _points[(_first + middle) % Capacity].Time <= time ? (middle, high) : (low, middle);

        }

        ref readonly var before = ref _points[(_first + low) % Capacity];
        ref readonly var after = ref _points[(_first + high) % Capacity];

        return Between(before, after, Math.Clamp((time - before.Time) / Math.Max(after.Time - before.Time, 1e-9), 0, 1));

    }

    // The last moment whose sound has reached the ear by now; false while none has, as ahead of a sonic boom.
    public bool Hear(double3 ear, double now, double soundSpeed, out Emission heard) {

        heard = default;

        if (_count == 0 || soundSpeed <= 0) {

            return false;

        }

        var oldest = _points[_first].Time;
        var time = Math.Min(now, Latest.Time);

        // It cannot have closed the gap quicker than at its fastest, so back by that much is always safe.
        for (var i = 0; i < MostSteps && time >= oldest; i++) {

            heard = At(time);

            var gap = (ear - heard.Position).Length() - soundSpeed * (now - time);

            if (gap <= Near) {

                // The end of a trail that goes on no longer has passed by, and nothing follows it.
                return i > 0 || gap > -soundSpeed * Ending;

            }

            time -= gap / (soundSpeed + _fastest);

        }

        return false;

    }

    private static Emission Between(in Emission a, in Emission b, double share) => new() {

        Time = Mix(a.Time, b.Time, share),
        Position = a.Position + (b.Position - a.Position) * share,
        Velocity = a.Velocity + (b.Velocity - a.Velocity) * share,
        Exhaust = a.Exhaust + (b.Exhaust - a.Exhaust) * share,
        Engines = Mix(a.Engines, b.Engines, share),
        Air = Mix(a.Air, b.Air, share),
        Power = Mix(a.Power, b.Power, share),
        Lit = Mix(a.Lit, b.Lit, share),
        Tone = Mix(a.Tone, b.Tone, share),
        Mach = Mix(a.Mach, b.Mach, share),
        Density = Mix(a.Density, b.Density, share),
        Pressure = Mix(a.Pressure, b.Pressure, share),

    };

    private static double Mix(double a, double b, double share) => a + (b - a) * share;

}
