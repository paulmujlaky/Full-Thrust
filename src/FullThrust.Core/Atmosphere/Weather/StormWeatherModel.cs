using Brutal.Numerics;

namespace FullThrust.Core.Atmosphere.Weather;

public readonly record struct SynopticCyclone {

    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public double Radius { get; init; }

    public double Strength { get; init; }
    public double Age { get; init; }
    public double Seed { get; init; }

    public bool Tropical { get; init; }

}

public readonly record struct ConvectiveCell {

    public double Latitude { get; init; }
    public double Longitude { get; init; }

    // Angular radii in radians on the planet sphere.
    public double CoreRadius { get; init; }
    public double AnvilRadius { get; init; }

    // Upper-tropospheric shear direction (unit east/north) along which the anvil stretches downwind.
    public double ShearEast { get; init; }
    public double ShearNorth { get; init; }

    public double Intensity { get; init; }
    public double Maturity { get; init; }
    public double ShelfStrength { get; init; }

    public StormArchetype Archetype { get; init; }
    public double Seed { get; init; }

}

public sealed class StormWeatherModel {

    public const int ExtratropicalCount = 16;
    public const int TropicalCount = 4;
    public const int CycloneCount = ExtratropicalCount + TropicalCount;

    public const int ConvectiveCount = 16;

    private const double Day = 86400;
    private const double EarthRadius = 6_371_000;

    private readonly SynopticCyclone[] _cyclones = new SynopticCyclone[CycloneCount];
    private readonly ConvectiveCell[] _cells = new ConvectiveCell[ConvectiveCount];

    public StormWeatherModel(int seed) => Seed = seed;

    public int Seed { get; }

    public double Time { get; private set; } = double.NaN;

    public ReadOnlySpan<SynopticCyclone> Cyclones => _cyclones;

    public ReadOnlySpan<ConvectiveCell> ConvectiveCells => _cells;

    public void Update(double time) {

        if (time == Time) {

            return;

        }

        Time = time;

        for (var i = 0; i < CycloneCount; i++) {

            _cyclones[i] = CycloneAt(i, time);

        }

        for (var i = 0; i < ConvectiveCount; i++) {

            _cells[i] = CellAt(i, time);

        }

    }

    public SynopticCyclone CycloneAt(int slot, double time) {

        return slot < ExtratropicalCount ? MidlatitudeCyclone(slot, time) : TropicalCyclone(slot, time);

    }

    public ConvectiveCell CellAt(int slot, double time) {

        var life = (2.2 + 3.6 * Hash(slot, 401)) * 3600;
        var offset = Hash(slot, 402) * life;
        var cycle = Math.Floor((time + offset) / life);
        var age = (time + offset - cycle * life) / life;
        var token = slot * 4099L + (long)cycle * 1009L;

        // Concentrate convective cells in the tropics and warm mid-latitudes where instability peaks.
        var bandRoll = Hash(token, 1);
        var hemisphere = Hash(token, 2) < 0.5 ? 1.0 : -1.0;
        var latDeg = bandRoll < 0.42
            ? (Hash(token, 3) * 2.0 - 1.0) * 16.0
            : hemisphere * (20.0 + Hash(token, 3) * 34.0);

        var startLon = (Hash(token, 4) * 2.0 - 1.0) * Math.PI;
        var startLat = latDeg * Math.PI / 180;
        var steer = PrevailingWind(startLat);
        var elapsed = age * life;
        var lat = Math.Clamp(startLat + steer.Y * 0.85 * elapsed / EarthRadius, -1.2, 1.2);
        var lon = WrapLongitude(startLon + steer.X * 1.15 * elapsed / (EarthRadius * Math.Max(Math.Cos(lat), 0.25)));

        var shear = UpperShear(lat);
        var shearAngle = Math.Atan2(shear.Y, shear.X) + (Hash(token, 5) - 0.5) * 0.5;
        var maturity = SmoothLife(age, 0.16, 0.72);
        var intensity = maturity * (0.62 + 0.38 * Hash(token, 6));

        var archetypeRoll = Hash(token, 7);
        var archetype = archetypeRoll < 0.32
            ? StormArchetype.Supercell
            : archetypeRoll < 0.62
                ? StormArchetype.SquallLine
                : StormArchetype.Multicell;

        var coreRadius = archetype == StormArchetype.SquallLine
            ? 0.0055 + 0.0035 * Hash(token, 8)
            : 0.0038 + 0.0032 * Hash(token, 8);

        var anvilRadius = coreRadius * (2.6 + 1.8 * Hash(token, 9));
        var shelf = archetype switch {

            StormArchetype.SquallLine => 0.95,
            StormArchetype.Supercell => 0.82,
            _ => 0.45,

        };

        return new ConvectiveCell {

            Latitude = lat,
            Longitude = lon,

            CoreRadius = coreRadius,
            AnvilRadius = anvilRadius * (0.45 + 0.55 * SmoothStep(0.12, 0.55, age)),

            ShearEast = Math.Cos(shearAngle),
            ShearNorth = Math.Sin(shearAngle),

            Intensity = intensity,
            Maturity = Math.Clamp(age * 1.15, 0.0, 1.0),
            ShelfStrength = shelf * intensity,

            Archetype = archetype,
            Seed = Hash(token, 10) * 1000,

        };

    }

    public static double2 PrevailingWind(double latitude) {

        var degrees = Math.Abs(latitude) * 180 / Math.PI;
        var east = -7.0 * Bell(degrees, 15, 13) + 12.0 * Bell(degrees, 47, 14) - 4.5 * Bell(degrees, 75, 9);
        var poleward = -2.6 * Bell(degrees, 15, 12) + 1.8 * Bell(degrees, 47, 12);

        return new double2(east, poleward * Math.Sign(latitude == 0 ? 1 : latitude));

    }

    // Subtropical and polar jet streams shear storm anvils strongly eastward in mid-latitudes, weaker westward in tropics.
    public static double2 UpperShear(double latitude) {

        var degrees = Math.Abs(latitude) * 180 / Math.PI;
        var east = -6.0 * Bell(degrees, 8, 12) + 28.0 * Bell(degrees, 38, 15) + 12.0 * Bell(degrees, 60, 12);
        var poleward = 4.5 * Bell(degrees, 35, 18) * Math.Sign(latitude == 0 ? 1 : latitude);
        var v = new double2(east, poleward);
        var len = v.Length();

        return len > 1e-4 ? v / len : new double2(1, 0);

    }

    public double2 WindAt(double latitude, double longitude) {

        var flow = PrevailingWind(latitude);
        var here = Direction(latitude, longitude);
        var east = new double3(-Math.Sin(longitude), 0, -Math.Cos(longitude));
        var north = double3.Cross(here, east);

        for (var i = 0; i < CycloneCount; i++) {

            var c = _cyclones[i];

            if (c.Strength <= 0) {

                continue;

            }

            var centre = Direction(c.Latitude, c.Longitude);
            var angle = Math.Acos(Math.Clamp(double3.Dot(here, centre), -1, 1));

            if (angle > c.Radius * 2.4 || angle < 1e-6) {

                continue;

            }

            var tangent = double3.Normalize(here - centre * double3.Dot(here, centre));
            var hemi = c.Latitude >= 0 ? 1.0 : -1.0;
            var swirl = double3.Cross(centre, tangent) * hemi - tangent * 0.28;
            var normalized = angle / c.Radius;
            var peak = c.Tropical ? 36.0 : 18.0;
            var profile = normalized * Math.Exp(1 - normalized);
            var speed = peak * c.Strength * profile;

            flow += new double2(double3.Dot(swirl, east), double3.Dot(swirl, north)) * speed;

        }

        for (var i = 0; i < ConvectiveCount; i++) {

            var cell = _cells[i];

            if (cell.Intensity <= 0) {

                continue;

            }

            var centre = Direction(cell.Latitude, cell.Longitude);
            var angle = Math.Acos(Math.Clamp(double3.Dot(here, centre), -1, 1));

            if (angle > cell.AnvilRadius * 1.4 || angle < 1e-6) {

                continue;

            }

            var radial = double3.Normalize(here - centre * double3.Dot(here, centre));
            var t = angle / Math.Max(cell.CoreRadius, 1e-4);
            var outflow = Math.Exp(-Math.Pow(t - 1.15, 2.0) / 0.85) * 11.0 * cell.Intensity;

            flow += new double2(double3.Dot(radial, east), double3.Dot(radial, north)) * outflow;

        }

        return flow;

    }

    public static double3 Direction(double latitude, double longitude) {

        var c = Math.Cos(latitude);

        return new double3(c * Math.Cos(longitude), Math.Sin(latitude), -c * Math.Sin(longitude));

    }

    private SynopticCyclone MidlatitudeCyclone(int slot, double time) {

        var life = (4.5 + 4.0 * Hash(slot, 101)) * Day;
        var offset = Hash(slot, 102) * life;
        var cycle = Math.Floor((time + offset) / life);
        var age = (time + offset - cycle * life) / life;
        var token = slot * 1009L + (long)cycle * 3571L;

        var hemisphere = (slot & 1) == 0 ? 1.0 : -1.0;
        var startLat = hemisphere * (32.0 + 20.0 * Hash(token, 1)) * Math.PI / 180;
        var startLon = (Hash(token, 2) * 2.0 - 1.0) * Math.PI;
        var elapsed = age * life;
        var speedEast = 9.0 + 7.5 * Hash(token, 3);
        var driftPole = (1.2 + 1.8 * Hash(token, 4)) * hemisphere;

        var lat = Math.Clamp(startLat + driftPole * elapsed / EarthRadius, -1.25, 1.25);
        var lon = WrapLongitude(startLon + speedEast * elapsed / (EarthRadius * Math.Max(Math.Cos(lat), 0.25)));
        var strength = SmoothLife(age, 0.22, 0.72) * (0.55 + 0.45 * Hash(token, 5));

        return new SynopticCyclone {

            Latitude = lat,
            Longitude = lon,
            Radius = 0.08 + 0.055 * Hash(token, 6),

            Strength = strength,
            Age = age,
            Seed = Hash(token, 7) * 1000,

            Tropical = false,

        };

    }

    private SynopticCyclone TropicalCyclone(int slot, double time) {

        var life = (7.0 + 5.0 * Hash(slot, 201)) * Day;
        var offset = Hash(slot, 202) * life;
        var cycle = Math.Floor((time + offset) / life);
        var age = (time + offset - cycle * life) / life;
        var token = slot * 2029L + (long)cycle * 6131L;

        var hemisphere = (slot & 1) == 0 ? 1.0 : -1.0;
        var startLat = hemisphere * (10.0 + 9.0 * Hash(token, 1)) * Math.PI / 180;
        var startLon = (Hash(token, 2) * 2.0 - 1.0) * Math.PI;
        var elapsed = age * life;

        // Tropical systems drift west in the trades, then recurve poleward and eastward.
        var recurve = SmoothStep(0.45, 0.85, age);
        var eastSpeed = double.Lerp(-5.5, 4.5, recurve);
        var poleSpeed = double.Lerp(1.0, 3.2, recurve) * hemisphere;

        var lat = Math.Clamp(startLat + poleSpeed * elapsed / EarthRadius, -0.78, 0.78);
        var lon = WrapLongitude(startLon + eastSpeed * elapsed / (EarthRadius * Math.Max(Math.Cos(lat), 0.35)));
        var strength = SmoothLife(age, 0.2, 0.78) * (0.65 + 0.35 * Hash(token, 3));

        return new SynopticCyclone {

            Latitude = lat,
            Longitude = lon,
            Radius = 0.042 + 0.025 * Hash(token, 4),

            Strength = strength,
            Age = age,
            Seed = Hash(token, 5) * 1000,

            Tropical = true,

        };

    }

    private double Hash(long key, int salt) {

        var h = (ulong)key * 0x9E3779B97F4A7C15ul ^ (ulong)Seed * 0xC2B2AE3D27D4EB4Ful ^ (ulong)salt * 0x165667B19E3779F9ul;

        h ^= h >> 31;
        h *= 0xBF58476D1CE4E5B9ul;
        h ^= h >> 27;

        return (h >> 11) / (double)(1ul << 53);

    }

    private static double SmoothLife(double age, double rise, double fall) {

        if (age <= 0 || age >= 1) {

            return 0;

        }

        if (age < rise) {

            return SmoothStep(0, rise, age);

        }

        if (age > fall) {

            return 1.0 - SmoothStep(fall, 1.0, age);

        }

        return 1.0;

    }

    private static double Bell(double x, double center, double width) {

        var d = (x - center) / width;

        return Math.Exp(-0.5 * d * d);

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);

        return t * t * (3.0 - 2.0 * t);

    }

    private static double WrapLongitude(double lon) {

        var wrapped = (lon + Math.PI) % (2.0 * Math.PI);

        return wrapped < 0 ? wrapped + Math.PI : wrapped - Math.PI;

    }

}
