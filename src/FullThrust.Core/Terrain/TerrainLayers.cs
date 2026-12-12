using System.Collections.Concurrent;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// The built-in generator stages, by the names terrain data uses.
public static class TerrainLayers {

    public static readonly Dictionary<string, TerrainLayerFactory> Factories = new(StringComparer.OrdinalIgnoreCase) {

        ["landmass"] = (_, c) => new LandmassLayer(c.Landmass, c.Radius),
        ["coast"] = (d, c) => new CoastLayer(d, c.Seed),
        ["mountains"] = (d, c) => new MountainLayer(d, c.Seed),
        ["hills"] = (d, c) => new HillLayer(d, c.Seed),
        ["valleys"] = (d, c) => new ValleyLayer(d, c.Seed),
        ["climate"] = (_, c) => new ClimateLayer(c.Climate ?? throw new InvalidDataException("The climate layer needs a body with an ocean.")),
        ["lakes"] = (d, c) => new LakeLayer(d, c),
        ["maria"] = (d, c) => new MareLayer(d, c.Seed),
        ["craters"] = (d, c) => new CraterLayer(d, c),

    };

}

public sealed class LandmassLayer(Landmass landmass, double radius) : ITerrainLayer {

    // Metres between the taps that measure the coarse slope.
    private const double Reach = 4_000;

    public double Lowest => 0;

    public double Highest => 0;

    public void Apply(ref TerrainPoint point) {

        point.Base = landmass.Sample(LandmassChannel.Height, point.Direction);
        point.Relief = Math.Max(landmass.Sample(LandmassChannel.Relief, point.Direction), 0);
        point.Height = point.Base;

        if (Math.Abs(point.Base) > 600) {

            return;

        }

        var d = point.Direction;
        var east = double3.Normalize(double3.Cross(Math.Abs(d.Y) < 0.9 ? double3.UnitY : double3.UnitX, d));
        var north = double3.Cross(d, east);
        var step = Reach / radius;
        var de = landmass.Sample(LandmassChannel.Height, double3.Normalize(d + east * step)) - point.Base;
        var dn = landmass.Sample(LandmassChannel.Height, double3.Normalize(d + north * step)) - point.Base;

        point.BaseSlope = Math.Sqrt(de * de + dn * dn) / Reach;

    }

}

// Breaks the smooth coarse coastline into bays, headlands and islands; the noise is scaled by the coarse slope, so a flat shelf and a steep shore move by the same distance.
public sealed class CoastLayer(TerrainLayerData data, uint seed) : ITerrainLayer {

    private readonly double _shift = data.Get("shift", 3_500);
    private readonly double _amplitude = data.Get("amplitude", 60);
    private readonly double _band = data.Get("band", 350);
    private readonly double _wavelength = data.Get("wavelength", 24_000);

    public double Lowest => -_amplitude;

    public double Highest => _amplitude;

    public void Apply(ref TerrainPoint point) {

        var share = 1 - Noise.SmoothStep(0, _band, Math.Abs(point.Base));

        if (share <= 0) {

            return;

        }

        var amplitude = Math.Clamp(point.BaseSlope * _shift, 0.4, _amplitude);

        point.Height += share * amplitude * Noise.Fbm(point.Position / _wavelength, seed + 101, 12, 0.58, point.Resolution / _wavelength);

    }

}

// Ridged, domain-warped mountain belts where the real ground was rugged; fine octaves fade on steep ground, as erosion smooths slopes and keeps detail in valleys.
public sealed class MountainLayer(TerrainLayerData data, uint seed) : ITerrainLayer {

    private readonly double _scale = data.Get("scale", 4.0);
    private readonly double _start = data.Get("reliefStart", 110);
    private readonly double _full = data.Get("reliefFull", 650);
    private readonly double _wavelength = data.Get("wavelength", 16_000);
    private readonly double _warp = data.Get("warp", 14_000);
    private readonly double _erosion = data.Get("erosion", 1.4);
    private readonly double _limit = data.Get("maxAmplitude", 4_600);

    public double Lowest => -0.4 * _limit;

    public double Highest => _limit;

    public void Apply(ref TerrainPoint point) {

        var belt = Noise.SmoothStep(_start, _full, point.Relief) * Noise.SmoothStep(-150, 150, point.Base);
        var amplitude = Math.Min(_scale * point.Relief, _limit) * belt;

        point.Mountain = belt;

        if (amplitude < 0.5) {

            return;

        }

        var warp = Noise.Swirl(point.Position / 61_000, seed + 7, 3);

        // A second, finer warp bends ridges that would otherwise close into rings.
        var bend = Noise.Swirl(point.Position / 13_000, seed + 10, 2);

        var q = (point.Position + warp * _warp + bend * 0.2 * _wavelength) / _wavelength;
        var up = point.Direction;
        var slope = double3.Zero;
        var weight = 1.0;
        var sum = 0.0;
        var a = amplitude;
        var wavelength = _wavelength;
        var turns = 0;

        for (var i = 0; i < 20; i++) {

            var band = Noise.Band(wavelength, point.Resolution);

            if (band <= 0 || a < 0.02) {

                break;

            }

            var n = Noise.Gradient(q, seed + 211 + (uint)i * 0x9E3779B9u, out var g);
            double value;
            double3 gradient;

            if (i < 6) {

                // A soft crease, rounded more as the octave nears the sample spacing: a sharp one would alias into sawtooth crests on the mesh.
                var soft = Math.Clamp(point.Resolution * 2 / wavelength, 0.02, 0.3);
                var round = Math.Sqrt(n * n + soft * soft);
                var ridge = 1 + soft - round;

                value = ridge * ridge * weight - 0.42 * weight;
                gradient = -2 * ridge * (n / round) * weight * g;
                weight = Math.Clamp(ridge * ridge * 1.7, 0.15, 1);

            } else {

                value = 0.6 * n;
                gradient = 0.6 * g;

            }

            gradient = Noise.RotateBack(gradient, turns) / wavelength;
            gradient -= up * double3.Dot(gradient, up);

            var damp = 1 / (1 + _erosion * slope.LengthSquared());

            sum += a * band * damp * value;
            slope += a * band * damp * gradient;

            a *= i < 6 ? 0.47 : 0.42;
            wavelength *= 0.5;
            q = Noise.Rotate(q) * 2;
            turns++;

        }

        point.Height += sum;

    }

}

// Rolling ground everywhere on land, from tens of metres on rugged plateaus down to almost nothing on coastal plains.
public sealed class HillLayer(TerrainLayerData data, uint seed) : ITerrainLayer {

    private readonly double _flat = data.Get("flat", 3);
    private readonly double _scale = data.Get("scale", 0.35);
    private readonly double _wavelength = data.Get("wavelength", 5_000);
    private readonly double _seaFloor = data.Get("seaFloor", 25);
    private readonly double _ground = data.Get("ground", 0.25);

    public double Lowest => -(_flat + _scale * 3000 + _seaFloor);

    public double Highest => _flat + _scale * 3000;

    public void Apply(ref TerrainPoint point) {

        var land = Noise.SmoothStep(-20, 40, point.Base);
        var amplitude = land * (_flat + _scale * Math.Min(point.Relief, 3000)) + (1 - land) * Math.Min(_seaFloor, 0.04 * Math.Max(-point.Base, 0));
        var n = Noise.Fbm(point.Position / _wavelength, seed + 401, 13, 0.5, point.Resolution / _wavelength);

        point.Height += amplitude * n;

        // Ground roughness below the hills' range: hummocks and hollows of a metre or less.
        if (point.Resolution < 8) {

            point.Height += _ground * land * Noise.Fbm(point.Position / 9, seed + 433, 4, 0.5, point.Resolution / 9);

        }

    }

}

// Winding valleys along the zero lines of warped noise, cut where the ground is rugged: deep troughs in mountains, shallow vales in hill country, none on plains.
public sealed class ValleyLayer(TerrainLayerData data, uint seed) : ITerrainLayer {

    private readonly double _depth = data.Get("depth", 40);
    private readonly double _reliefDepth = data.Get("reliefDepth", 1.6);
    private readonly double _wavelength = data.Get("wavelength", 42_000);
    private readonly double _width = data.Get("width", 0.2);

    public double Lowest => -(_depth + _reliefDepth * 3000) * 1.45;

    public double Highest => 0;

    public void Apply(ref TerrainPoint point) {

        var rugged = Math.Max(point.Mountain, Noise.SmoothStep(30, 260, point.Relief)) * Noise.SmoothStep(-20, 80, point.Base);

        if (rugged < 0.01) {

            return;

        }

        var p = point.Position / _wavelength;
        var warp = Noise.Swirl(p * 0.6, seed + 501, 1);
        var main = Math.Abs(Noise.Fbm(p + warp * 0.7, seed + 511, 3, 0.3));
        var side = Math.Abs(Noise.Fbm(p * 4.3 + warp * 2.1, seed + 521, 3, 0.3));

        var carve = Math.Max(Profile(main, _width), 0.45 * Profile(side, _width * 0.8));
        var depth = rugged * (_depth + _reliefDepth * Math.Min(point.Relief, 3000)) * carve;

        // A valley floor stays above the sea, so hill country does not flood into inlets; only coastal mountains are cut into fjords.
        var fjord = point.Mountain * (1 - Noise.SmoothStep(100, 400, point.Base));
        var allowed = double.Lerp(Math.Max(point.Height - 2, 0), depth, fjord);

        point.Height -= Math.Clamp(Math.Min(depth, allowed), 0, depth);

    }

    // Broad, round-floored troughs: 1 on the line, easing to 0 at width.
    private static double Profile(double distance, double width) {

        var t = 1 - Math.Clamp(distance / width, 0, 1);

        return t * t * (2 - t);

    }

}

public sealed class ClimateLayer(Climate climate) : ITerrainLayer {

    public double Lowest => 0;

    public double Highest => 0;

    public void Apply(ref TerrainPoint point) {

        var n = Noise.Fbm(point.Position / 90_000, 0x5151u, 4, 0.55);

        point.Moisture = Math.Clamp(climate.Moisture(point.Direction) + 0.18 * n, 0, 1);

    }

}

// Lakes on a jittered lattice of cells: each sits in a basin graded to a level just below the lowest ground around it, so its shore is never a wall.
public sealed class LakeLayer : ITerrainLayer {

    private const int RingPoints = 12;

    // How far a lake reshapes the ground, in radii: its bank to twice its radius, swollen by the ragged shore.
    private const double Reach = 2.7;

    private readonly TerrainLayerContext _context;
    private readonly uint _seed;
    private readonly double _cell;
    private readonly double _chance;
    private readonly double _smallest;
    private readonly double _largest;
    private readonly double _depth;

    private readonly ConcurrentDictionary<(long, long, long), Basin> _basins = new();

    private readonly struct Basin {

        public readonly bool Exists;
        public readonly double3 Centre;
        public readonly double Radius;
        public readonly double Level;
        public readonly double Depth;
        public readonly uint Shape;

        public Basin(double3 centre, double radius, double level, double depth, uint shape) {

            Exists = true;
            Centre = centre;
            Radius = radius;
            Level = level;
            Depth = depth;
            Shape = shape;

        }

    }

    public LakeLayer(TerrainLayerData data, TerrainLayerContext context) {

        _context = context;
        _seed = context.Seed + 701 + 7919 * (uint)data.Get("seed", 0);
        _cell = data.Get("cell", 7_000);
        _chance = data.Get("chance", 0.35);
        _smallest = data.Get("smallest", 250);
        _largest = Math.Min(data.Get("largest", 1_700), _cell * 0.24);
        _depth = data.Get("depth", 0.05);

    }

    public double Lowest => -_largest * _depth * 1.2;

    public double Highest => 0;

    public void Apply(ref TerrainPoint point) {

        if (point.Base < 0) {

            return;

        }

        var q = point.Position / _cell;
        var cx = (long)Math.Floor(q.X);
        var cy = (long)Math.Floor(q.Y);
        var cz = (long)Math.Floor(q.Z);

        // Centres sit in the middle of their cells and banks reach Reach largest radii, so a neighbour matters only near its side.
        var reach = Reach * _largest / _cell;
        var fx = q.X - cx;
        var fy = q.Y - cy;
        var fz = q.Z - cz;

        for (var dz = fz < reach - 0.3 ? -1 : 0; dz <= (fz > 1.3 - reach ? 1 : 0); dz++) {

            for (var dy = fy < reach - 0.3 ? -1 : 0; dy <= (fy > 1.3 - reach ? 1 : 0); dy++) {

                for (var dx = fx < reach - 0.3 ? -1 : 0; dx <= (fx > 1.3 - reach ? 1 : 0); dx++) {

                    var key = (cx + dx, cy + dy, cz + dz);

                    if (Noise.Hash(key.Item1, key.Item2, key.Item3, _seed) > _chance || RadiusOf(key) < point.Resolution * 1.5) {

                        continue;

                    }

                    var basin = _basins.GetOrAdd(key, Describe);

                    if (basin.Exists) {

                        Carve(basin, ref point);

                    }

                }

            }

        }

    }

    private void Carve(in Basin basin, ref TerrainPoint point) {

        var offset = point.Position - basin.Centre;
        var distance = offset.Length();

        if (distance > basin.Radius * 2.6) {

            return;

        }

        // Ragged shores: the radius swells and shrinks around the lake.
        var ragged = 1 + 0.32 * Noise.Fbm(point.Position / (basin.Radius * 0.9), basin.Shape, 3, 0.5);
        var s = distance / (basin.Radius * ragged);

        if (s >= 2) {

            return;

        }

        var level = basin.Level;
        var shore = Math.Max(point.Resolution, 1) / basin.Radius;

        if (s < 1) {

            var floor = double.Lerp(level - basin.Depth, level + 0.4, s * s);

            point.Height = Math.Min(point.Height, floor);

        } else {

            var t = (s - 1) / 1;
            var grade = t * t * t * (t * (t * 6 - 15) + 10);
            var bank = level + 0.4;

            point.Height = point.Height > bank ? bank + (point.Height - bank) * grade : double.Lerp(bank, point.Height, grade);

        }

        var wet = 1 - Noise.SmoothStep(1 - shore, 1 + shore, s);

        if (wet > point.Lake) {

            point.Lake = wet;
            point.LakeLevel = level;

        }

    }

    // Lakes too small for the sample spacing are left out; the mesh morph eases them in as the spacing shrinks.
    private double RadiusOf((long X, long Y, long Z) cell) {

        var size = Noise.Hash(cell.X, cell.Y, cell.Z, _seed + 4);

        return _smallest * Math.Pow(_largest / _smallest, size * size);

    }

    private Basin Describe((long X, long Y, long Z) cell) {

        var radius = _context.Radius;
        var jitter = new double3(Noise.Hash(cell.X, cell.Y, cell.Z, _seed + 1), Noise.Hash(cell.X, cell.Y, cell.Z, _seed + 2), Noise.Hash(cell.X, cell.Y, cell.Z, _seed + 3));
        var centre = (new double3(cell.X, cell.Y, cell.Z) + new double3(0.3) + jitter * 0.4) * _cell;

        if (Math.Abs(centre.Length() - radius) > 0.3 * _cell) {

            return default;

        }

        var direction = double3.Normalize(centre);
        var lakeRadius = RadiusOf(cell);

        // Wet ground holds far more lakes than deserts, above all where it is cool or too flat to drain.
        var wetness = _context.Climate is { } climate ? climate.Moisture(direction) : 0.5;
        var cold = Noise.SmoothStep(30, 55, Math.Abs(Math.Asin(Math.Clamp(direction.Y, -1, 1)) * 180 / Math.PI));
        var flat = 1 - Noise.SmoothStep(25, 90, _context.Landmass.Sample(LandmassChannel.Relief, direction));

        if (Noise.Hash(cell.X, cell.Y, cell.Z, _seed + 5) > Noise.SmoothStep(0.2, 0.55, wetness) * (0.35 + 0.65 * Math.Max(cold, flat))) {

            return default;

        }

        var surface = direction * radius;
        var east = double3.Normalize(double3.Cross(Math.Abs(direction.Y) < 0.9 ? double3.UnitY : double3.UnitX, direction));
        var north = double3.Cross(direction, east);
        var resolution = lakeRadius / 6;
        var lowest = double.MaxValue;
        var highest = double.MinValue;

        for (var k = 0; k < RingPoints; k++) {

            var angle = k * Math.Tau / RingPoints;
            var along = east * Math.Cos(angle) + north * Math.Sin(angle);

            lowest = Math.Min(lowest, _context.Earlier(double3.Normalize(surface + along * lakeRadius * 2.1), resolution));
            highest = Math.Max(highest, _context.Earlier(double3.Normalize(surface + along * lakeRadius), resolution));

        }

        var level = lowest - 0.5;

        // Coastal hollows would only be a second sea, and steep hillsides would need a dam.
        if (level < 3 || highest - level > lakeRadius * 0.12 + 25) {

            return default;

        }

        return new Basin(surface, lakeRadius, level, Math.Max(lakeRadius * _depth, 2), (uint)Noise.Mix(cell.X, cell.Y, cell.Z, _seed + 6));

    }

}

// Lunar maria: the smooth low plains of the landmass, with ragged noisy borders.
public sealed class MareLayer(TerrainLayerData data, uint seed) : ITerrainLayer {

    private readonly double _smooth = data.Get("smoothRelief", 260);
    private readonly double _low = data.Get("lowHeight", -1200);

    public double Lowest => 0;

    public double Highest => 0;

    public void Apply(ref TerrainPoint point) {

        var plain = (1 - 0.6 * Noise.SmoothStep(_smooth, _smooth * 3, point.Relief)) * (1 - Noise.SmoothStep(_low - 1500, _low + 900, point.Base));
        var edge = 0.22 * Noise.Fbm(point.Position / 45_000, seed + 901, 5, 0.55);

        point.Mare = Noise.SmoothStep(0.35, 0.65, plain + edge);

    }

}

// Impact craters below the landmass's resolution, plus the rolling regolith between them.
public sealed class CraterLayer : ITerrainLayer {

    private readonly CraterField _field;
    private readonly uint _seed;
    private readonly double _roughness;

    public CraterLayer(TerrainLayerData data, TerrainLayerContext context) {

        _field = new CraterField(context.Radius, data.Get("largest", 9_000), data.Get("smallest", 3), data.Get("density", 0.55), (int)context.Seed);
        _seed = context.Seed + 1001;
        _roughness = data.Get("roughness", 0.18);

    }

    public double Lowest => -_field.MaxDepth - 300;

    public double Highest => _field.MaxRim + 300;

    public void Apply(ref TerrainPoint point) {

        var amplitude = (20 + _roughness * point.Relief) * (1 - 0.6 * point.Mare);

        point.Height += amplitude * Noise.Fbm(point.Position / 7_000, _seed, 14, 0.5, point.Resolution / 7_000);

        var height = point.Height;
        var feature = 0.0;

        _field.Apply(point.Direction, point.Resolution, point.Mare, ref height, ref feature);

        point.Height = height;
        point.Ejecta = feature;

    }

}
