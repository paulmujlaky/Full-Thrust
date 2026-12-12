using Brutal.Numerics;

namespace FullThrust.Core.Atmosphere.Weather;

// A low-pressure system at one moment: where it is, how large and how deep.
public readonly record struct Cyclone {

    // Geographic, in radians; longitude east.
    public double Latitude { get; init; }

    public double Longitude { get; init; }

    // Angular radius of its cloud shield, in radians.
    public double Radius { get; init; }

    // 0 forming or gone to 1 mature.
    public double Strength { get; init; }

    // 0 at genesis to 1 when it fills.
    public double Age { get; init; }

    public double Seed { get; init; }

    public bool Tropical { get; init; }

}

// Large-scale weather as a pure function of seed and time, so warp and replays agree; each slot holds a storm born, steered, deepened, then filled.
public sealed class WeatherModel {

    public const int Extratropical = 18;
    public const int Tropical = 4;
    public const int Count = Extratropical + Tropical;

    private const double Day = 86400;

    private readonly Cyclone[] _cyclones = new Cyclone[Count];

    public WeatherModel(int seed) => Seed = seed;

    public int Seed { get; }

    // Seconds of weather since the model's epoch.
    public double Time { get; private set; } = double.NaN;

    public ReadOnlySpan<Cyclone> Cyclones => _cyclones;

    public void Update(double time) {

        if (time == Time) {

            return;

        }

        Time = time;

        for (var i = 0; i < Count; i++) {

            _cyclones[i] = At(i, time);

        }

    }

    // One low at any time, leaving the current state alone: the weather map builds ahead of the clock.
    public Cyclone At(int slot, double time) => slot < Extratropical ? Midlatitude(slot, time) : Hurricane(slot, time);

    // Prevailing surface flow by latitude, east and north in metres per second: trades, westerlies and polar easterlies.
    public static double2 Prevailing(double latitude) {

        var degrees = Math.Abs(latitude) * 180 / Math.PI;
        var east = -6.5 * Bell(degrees, 15, 13) + 11 * Bell(degrees, 47, 14) - 4 * Bell(degrees, 75, 9);

        // Trades blow towards the equator, westerlies poleward.
        var poleward = -2.5 * Bell(degrees, 15, 12) + 1.5 * Bell(degrees, 47, 12);

        return new double2(east, poleward * Math.Sign(latitude == 0 ? 1 : latitude));

    }

    // Surface wind at a point, east and north in metres per second: the prevailing flow and the circulation round each low.
    public double2 Wind(double latitude, double longitude) {

        var wind = Prevailing(latitude);
        var p = Direction(latitude, longitude);
        var east = new double3(-Math.Sin(longitude), 0, -Math.Cos(longitude));
        var north = double3.Cross(p, east);

        foreach (var cyclone in _cyclones) {

            if (cyclone.Strength <= 0) {

                continue;

            }

            var centre = Direction(cyclone.Latitude, cyclone.Longitude);
            var angle = Math.Acos(Math.Clamp(double3.Dot(p, centre), -1, 1));
            var reach = angle / cyclone.Radius;

            if (reach > 3 || angle < 1e-9) {

                continue;

            }

            // Rankine-like: solid rotation inside the eye wall, decaying beyond; anticlockwise in the north.
            var peak = (cyclone.Tropical ? 38 : 17) * cyclone.Strength;
            var speed = peak * (reach < 0.35 ? reach / 0.35 : Math.Pow(0.35 / reach, 0.6)) * (1 - SmoothStep(2, 3, reach));
            var outward = double3.Normalize(p - centre * double3.Dot(p, centre));
            var turn = double3.Cross(p, outward) * Math.Sign(cyclone.Latitude);

            // Surface friction turns the flow some 25 degrees in towards the centre.
            var flow = turn * 0.9 - outward * 0.42;

            wind += new double2(double3.Dot(flow, east), double3.Dot(flow, north)) * speed;

        }

        return wind;

    }

    // Unit vector of the body-fixed frame for a geographic position: same convention as CelestialSystem.BodyFixedPoint.
    public static double3 Direction(double latitude, double longitude) {

        var c = Math.Cos(latitude);

        return new double3(c * Math.Cos(longitude), Math.Sin(latitude), -c * Math.Sin(longitude));

    }

    private Cyclone Midlatitude(int slot, double time) {

        // Slots are staggered so storms are always at every stage of life somewhere.
        var lifetime = (4.5 + 3.0 * Hash(slot, 0, 1)) * Day;
        var cycle = time / lifetime + Hash(slot, 0, 2);
        var generation = Math.Floor(cycle);
        var age = cycle - generation;
        var g = (int)generation;

        var hemisphere = (slot & 1) == 0 ? 1.0 : -1.0;
        var latitude = hemisphere * (34 + 20 * Hash(slot, g, 3)) * Math.PI / 180;
        var longitude = Hash(slot, g, 4) * 2 * Math.PI;

        // Steered east by the westerlies and drawn poleward as it deepens.
        var elapsed = age * lifetime;
        var eastward = (9 + 6 * Hash(slot, g, 5)) * elapsed;
        var poleward = (1.8 + 1.5 * Hash(slot, g, 6)) * elapsed;
        var radius = 6.371e6;

        latitude += hemisphere * poleward / radius;
        latitude = Math.Clamp(latitude, -1.35, 1.35);
        longitude += eastward / (radius * Math.Cos(latitude));

        return new Cyclone {

            Latitude = latitude,
            Longitude = Wrap(longitude),

            Radius = (0.1 + 0.11 * Hash(slot, g, 7)) * (0.6 + 0.4 * SmoothStep(0, 0.4, age)),
            Strength = Math.Pow(Math.Sin(Math.PI * age), 0.7) * (0.55 + 0.45 * Hash(slot, g, 8)),
            Age = age,
            Seed = slot * 7.31 + Hash(slot, g, 9) * 100,

        };

    }

    private Cyclone Hurricane(int slot, double time) {

        var lifetime = (7 + 5 * Hash(slot, 0, 1)) * Day;
        var cycle = time / lifetime + Hash(slot, 0, 2);
        var generation = Math.Floor(cycle);
        var age = cycle - generation;
        var g = (int)generation;

        // Half the generations never form: tropical storms are rarer than mid-latitude lows.
        var forms = Hash(slot, g, 10) < 0.55;
        var hemisphere = Hash(slot, g, 11) < 0.6 ? 1.0 : -1.0;
        var latitude = hemisphere * (9 + 9 * Hash(slot, g, 3)) * Math.PI / 180;
        var longitude = Hash(slot, g, 4) * 2 * Math.PI;

        // West with the trades, then recurving poleward and east into the westerlies.
        var elapsed = age * lifetime;
        var westward = 5.5 * elapsed * (1 - 0.9 * SmoothStep(0.45, 0.85, age));
        var poleward = 2.5 * elapsed * (0.4 + 0.8 * SmoothStep(0.35, 0.8, age));
        var radius = 6.371e6;

        latitude += hemisphere * poleward / radius;
        latitude = Math.Clamp(latitude, -1.1, 1.1);
        longitude -= westward / (radius * Math.Cos(latitude));

        return new Cyclone {

            Latitude = latitude,
            Longitude = Wrap(longitude),

            Radius = 0.035 + 0.03 * Hash(slot, g, 7),
            Strength = forms ? Math.Pow(Math.Sin(Math.PI * age), 1.2) * (0.6 + 0.4 * Hash(slot, g, 8)) : 0,
            Age = age,
            Seed = slot * 5.17 + Hash(slot, g, 9) * 100,
            Tropical = true,

        };

    }

    // A repeatable number in [0, 1) for one slot, generation and purpose under this model's seed.
    private double Hash(int slot, int generation, int salt) {

        var h = (uint)Seed * 0x9E3779B1u ^ (uint)slot * 0x85EBCA77u ^ (uint)generation * 0xC2B2AE3Du ^ (uint)salt * 0x27D4EB2Fu;

        h ^= h >> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >> 12;
        h *= 0x297A2D39u;
        h ^= h >> 15;

        return (h & 0xFFFFFF) / 16777216.0;

    }

    private static double Wrap(double longitude) => longitude - 2 * Math.PI * Math.Floor((longitude + Math.PI) / (2 * Math.PI));

    private static double Bell(double x, double centre, double width) => Math.Exp(-(x - centre) * (x - centre) / (width * width));

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
