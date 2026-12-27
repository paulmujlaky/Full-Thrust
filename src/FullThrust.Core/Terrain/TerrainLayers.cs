using System.Collections.Concurrent;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// The built-in generator stages, by the names terrain data uses.
public static class TerrainLayers {

    public static readonly Dictionary<string, TerrainLayerFactory> Factories = new(StringComparer.OrdinalIgnoreCase) {

        ["landmass"] = (_, c) => new LandmassLayer(c.Landmass, c.Radius, c.Climate is not null),
        ["coast"] = (d, c) => new CoastLayer(d, c.Seed),
        ["mountains"] = (d, c) => new MountainLayer(d, c.Seed),
        ["hills"] = (d, c) => new HillLayer(d, c.Seed),
        ["valleys"] = (d, c) => new ValleyLayer(d, c.Seed),
        ["climate"] = (_, c) => new ClimateLayer(c.Climate ?? throw new InvalidDataException("The climate layer needs a body with an ocean.")),
        ["lakes"] = (d, c) => new LakeLayer(d, c),
        ["maria"] = (_, c) => new MareLayer(c.Landmass),
        ["craters"] = (_, c) => new CraterLayer(c),

    };

}

public sealed class LandmassLayer(Landmass landmass, double radius, bool ocean) : ITerrainLayer {

    // Metres between the taps that measure the coarse slope.
    private const double Reach = 4_000;

    public double Lowest => 0;

    public double Highest => 0;

    public void Apply(ref TerrainPoint point) {

        point.Base = landmass.Sample(LandmassChannel.Height, point.Direction);
        point.Height = point.Base;
        point.CoverHeight = point.Base;
        point.Shore = TerrainPoint.FarShore;

        if (!ocean) {

            return;

        }

        point.Relief = Math.Max(landmass.Sample(LandmassChannel.Relief, point.Direction), 0);

        if (Math.Abs(point.Base) > 600) {

            return;

        }

        var d = point.Direction;
        var east = double3.Normalize(double3.Cross(Math.Abs(d.Y) < 0.9 ? double3.UnitY : double3.UnitX, d));
        var north = double3.Cross(d, east);
        var step = Reach / radius;
        var de = landmass.Sample(LandmassChannel.Height, double3.Normalize(d + east * step)) - point.Base;
        var dn = landmass.Sample(LandmassChannel.Height, double3.Normalize(d + north * step)) - point.Base;

        point.BaseGradient = (east * de + north * dn) / Reach;
        point.Shore = TerrainPoint.ShoreDistance(point.Base, point.BaseGradient, d);

    }

}

// Breaks the smooth coarse coastline into bays, headlands and islands; the noise is scaled by the coarse slope, so a flat shelf and a steep shore move by the same distance.
public sealed class CoastLayer(TerrainLayerData data, uint seed) : ITerrainLayer {

    private readonly double _shift = data.Get("shift", 3_500);
    private readonly double _amplitude = data.Get("amplitude", 60);
    private readonly double _band = data.Get("band", 350);
    private readonly double _wavelength = data.Get("wavelength", 24_000);

    // Octaves at least this long give the coastline the slope shore distances follow; the finer ones only wrinkle it.
    private const double SlopeWavelength = 400;

    public double Lowest => -_amplitude;

    public double Highest => _amplitude;

    public void Apply(ref TerrainPoint point) {

        var share = 1 - Noise.SmoothStep(0, _band, Math.Abs(point.Base));

        if (share <= 0) {

            return;

        }

        var amplitude = Math.Clamp(point.BaseGradient.Length() * _shift, 0.4, _amplitude);
        var noise = Noise.Fbm(point.Position / _wavelength, seed + 101, 12, 0.58, point.Resolution / _wavelength, TerrainPoint.CoverResolution / _wavelength, SlopeWavelength / _wavelength, out var broad, out var slope);

        point.Height += share * amplitude * noise;
        point.CoverHeight += share * amplitude * broad;
        point.Shore = TerrainPoint.ShoreDistance(point.Height, point.BaseGradient + slope * (share * amplitude / _wavelength), point.Direction);

    }

}

// Mountain belts where the real ground was rugged: a ridged, warped massif, then gullies that run down its slopes and branch like drainage, then rock roughness that grows with the slope.
public sealed class MountainLayer(TerrainLayerData data, uint seed) : ITerrainLayer {

    private const int MassifOctaves = 5;
    private const int GullyOctaves = 7;

    // How far a gully turns the slope the finer ones follow: at full strength they chase each other into whorls.
    private const double Turning = 0.3;
    private const int RoughOctaves = 9;

    // Gullies per lattice cell of their octave.
    private const double Stripes = 1.6;

    private readonly double _scale = data.Get("scale", 4.0);
    private readonly double _start = data.Get("reliefStart", 110);
    private readonly double _full = data.Get("reliefFull", 650);
    private readonly double _wavelength = data.Get("wavelength", 16_000);
    private readonly double _warp = data.Get("warp", 14_000);
    private readonly double _gullies = data.Get("gullies", 0.13);
    private readonly double _gullyCell = data.Get("gullyCell", 7_000);

    // Depth each finer set of gullies keeps of the last: higher scores the slopes with more, sharper channels.
    private readonly double _gullyFalloff = data.Get("gullyFalloff", 0.45);

    private readonly double _rough = data.Get("roughness", 1.0);
    private readonly double _limit = data.Get("maxAmplitude", 4_600);

    public double Lowest => -0.8 * _limit;

    public double Highest => 1.5 * _limit;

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

        for (var i = 0; i < MassifOctaves; i++) {

            var band = Noise.Band(wavelength, point.Resolution);

            if (band <= 0) {

                break;

            }

            var n = Noise.Gradient(q, seed + 211 + (uint)i * 0x9E3779B9u, out var g);

            // A crest rounded to what the sample spacing can draw: a sharp one aliases into sawteeth along the mesh.
            var soft = Math.Clamp(point.Resolution * 1.85 / wavelength, 0.025, 0.28);
            var round = Math.Sqrt(n * n + soft * soft);
            var ridge = 1 + soft - round;
            // Keep ridged alpine geometry into secondary spurs while bounding fine-octave delta so LOD transitions stay smooth.
            var plain = Noise.SmoothStep(1.0, 3.0, i);
            var ridgeTerm = (ridge * ridge - 0.42) * weight * (i == 0 ? 1.0 : 0.82);
            var value = double.Lerp(ridgeTerm, 0.6 * n, plain);
            var gradient = Noise.RotateBack(double.Lerp(-2 * ridge * (n / round) * weight * (i == 0 ? 1.0 : 0.82), 0.6, plain) * g, i) / wavelength;

            sum += a * band * value;
            slope += a * band * (gradient - up * double3.Dot(gradient, up));

            weight = double.Lerp(Math.Clamp(ridge * ridge * 1.75, 0.16, 1), 1, plain);
            a *= 0.47;
            wavelength *= 0.5;
            q = Noise.Rotate(q) * 2;

        }

        var roughStart = a;
        var roughWavelength = wavelength;
        var cell = _gullyCell;
        var depth = amplitude * _gullies;

        for (var i = 0; i < GullyOctaves; i++) {

            var band = Noise.Band(cell / Stripes, point.Resolution);

            if (band <= 0 || depth < 0.05) {

                break;

            }

            var steepness = slope.Length();

            if (steepness > 1e-4) {

                // Water runs straight down the slope, so the waves cross it; each octave's gullies turn the slope the next one follows, which is what makes them branch.
                var across = double3.Cross(up, slope) / steepness;
                var strength = band * depth * Noise.SmoothStep(0.03, 0.3, steepness);
                var wave = Noise.Phasor(point.Position / cell + new double3(17.3 * i), across * Stripes, seed + 307 + (uint)i * 0x9E3779B9u, out var quadrature);

                sum += strength * wave;
                slope += across * (Turning * strength * quadrature * Math.Tau * Stripes / cell);

            }

            depth *= _gullyFalloff;
            cell *= 0.5;

        }

        // Bare rock is rough where it is steep; valley floors and gentle shoulders fill with scree and soil.
        var rugged = _rough * (0.4 + 1.15 * Noise.SmoothStep(0.12, 0.65, slope.Length()));

        for (var i = 0; i < RoughOctaves; i++) {

            var band = Noise.Band(roughWavelength, point.Resolution);

            if (band <= 0 || roughStart < 0.02) {

                break;

            }

            sum += roughStart * band * rugged * 0.6 * Noise.Gradient(q, seed + 401 + (uint)i * 0x9E3779B9u);

            roughStart *= 0.44;
            roughWavelength *= 0.5;
            q = Noise.Rotate(q) * 2;

        }

        point.Height += sum;
        point.CoverHeight += sum;

    }

}

// Rolling ground everywhere on land, from tens of metres on rugged plateaus down to almost nothing on coastal plains.
public sealed class HillLayer(TerrainLayerData data, uint seed) : ITerrainLayer {

    private readonly double _flat = data.Get("flat", 3);
    private readonly double _scale = data.Get("scale", 0.35);
    private readonly double _wavelength = data.Get("wavelength", 5_000);
    private readonly double _seaFloor = data.Get("seaFloor", 25);
    private readonly double _ground = data.Get("ground", 0.25);

    // Metres above or below the sea over which hills, and then hummocks, grow in from the coast.
    private readonly double _coastRise = data.Get("coastRise", 4);
    private readonly double _groundRise = data.Get("groundRise", 0.6);

    public double Lowest => -(_flat + _scale * 3000 + _seaFloor);

    public double Highest => _flat + _scale * 3000;

    public void Apply(ref TerrainPoint point) {

        var land = Noise.SmoothStep(-20, 40, point.Base);
        var amplitude = land * (_flat + _scale * Math.Min(point.Relief, 3000) * (1 - 0.65 * point.Mountain)) + (1 - land) * Math.Min(_seaFloor, 0.04 * Math.Max(-point.Base, 0));

        // Faded out towards the coast the layers before drew, so the shore leaves the water as their slope does: added in full, a hill stood as a cliff its own height along the waterline, stepping round the mesh's triangles.
        var coast = Math.Abs(point.Height);
        var hills = Noise.Fbm(point.Position / _wavelength, seed + 401, 13, 0.5, point.Resolution / _wavelength, TerrainPoint.CoverResolution / _wavelength, double.PositiveInfinity, out var broad, out _);
        var delta = amplitude * hills * Noise.SmoothStep(0, _coastRise, coast);
        var coverDelta = amplitude * broad * Noise.SmoothStep(0, _coastRise, Math.Abs(point.CoverHeight));

        // Ground roughness below the hills' range: hummocks and hollows of a metre or less.
        if (point.Resolution < 3) {

            delta += _ground * land * Noise.Fbm(point.Position / 9, seed + 433, 4, 0.5, point.Resolution / 9) * Noise.SmoothStep(0, _groundRise, coast);

        }

        point.Height += Held(point.Height, delta);
        point.CoverHeight += Held(point.CoverHeight, coverDelta);

    }

    // The change eased so it never crosses sea level: the coast stays where the layers before drew it at every sample spacing, rather than ponds and shoals coming and going with distance.
    private static double Held(double height, double delta) {

        if (height * delta >= 0) {

            return delta;

        }

        var room = 0.7 * Math.Abs(height);

        return room * Math.Tanh(delta / room);

    }

}

// Winding valleys along the zero lines of warped noise, cut where the ground is rugged: deep troughs in mountains, shallow vales in hill country, flat-floored canyons where it is dry, none on plains.
public sealed class ValleyLayer(TerrainLayerData data, uint seed) : ITerrainLayer {

    private readonly double _depth = data.Get("depth", 40);
    private readonly double _reliefDepth = data.Get("reliefDepth", 1.6);
    private readonly double _wavelength = data.Get("wavelength", 42_000);
    private readonly double _width = data.Get("width", 0.2);
    private readonly double _canyon = data.Get("canyon", 1.0);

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

        // Dry plateaus keep canyon rims; alpine ranges widen into glacial U-shaped valleys instead of narrow V-creases.
        var canyon = _canyon * (1 - Noise.SmoothStep(0.1, 0.26, point.Moisture)) * (1 - point.Mountain);
        var glacial = point.Mountain * 0.65;
        var a = Profile(main, _width * (1 + 0.35 * glacial), canyon, glacial);
        var b = 0.45 * Profile(side, _width * 0.85, canyon, glacial * 0.5);

        // The deeper of the two, rounded where they meet: a plain maximum leaves a crease along every junction.
        var meet = Math.Max(0.12 - Math.Abs(a - b), 0) / 0.12;
        var carve = (Math.Max(a, b) + meet * meet * 0.03 - 0.03) / 0.97;
        var depth = rugged * (_depth + _reliefDepth * Math.Min(point.Relief, 3000)) * carve;

        // A valley floor stays above the sea, so hill country does not flood into inlets; only coastal mountains are cut into fjords.
        var fjord = point.Mountain * (1 - Noise.SmoothStep(100, 400, point.Base));

        point.Height -= double.Lerp(Held(point.Height, depth), depth, fjord);
        point.CoverHeight -= double.Lerp(Held(point.CoverHeight, depth), depth, fjord);

    }

    // Eased onto the deepest cut the ground has room for: stopping dead at it left a kink round every floor.
    private static double Held(double height, double depth) {

        var room = Math.Max(height - 2, 0);

        return room > 1e-6 ? room * (1 - Math.Exp(-depth / room)) : 0;

    }

    // 1 on the line easing to 0 at width, level at both ends so neither the floor nor the rim creases.
    private static double Profile(double distance, double width, double canyon, double glacial) {

        var t = 1 - Math.Clamp(distance / width, 0, 1);
        var steep = Math.Clamp((t - 0.3) / 0.4, 0, 1);
        var vale = t * t * (3 - 2 * t);

        // Glacial troughs flatten across the floor and rise smoothly into broad U-shaped walls.
        var uFloor = Math.Clamp(t / 0.72, 0, 1);
        var trough = uFloor * uFloor * (3 - 2 * uFloor);

        return double.Lerp(double.Lerp(vale, trough, glacial), steep * steep * (3 - 2 * steep), canyon);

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

        // Ground already under an earlier lake stays that lake's bed.
        if (point.Lake > 0) {

            return;

        }

        var distance = (point.Position - basin.Centre).Length();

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
        var bank = level + BankRise;

        if (s < 1) {

            // The bed alone, level where it meets the bank: keeping lower ground that was there left a wall along the rim.
            var u = 1 - s * s;

            point.Height = bank - (basin.Depth + BankRise) * u * u;
            point.CoverHeight = point.Height;

        } else {

            var t = s - 1;
            var blend = t * t * t * (t * (t * 6 - 15) + 10);

            point.Height = bank + (point.Height - bank) * blend;
            point.CoverHeight = bank + (point.CoverHeight - bank) * blend;

        }

        // Water lies wherever the bed is under the level, whatever the sample spacing, so every distance draws the same shore.
        if (s < 1 && point.Height < level) {

            point.Lake = 1;
            point.LakeLevel = level;
            point.LakeZone = 2;
            point.LakeShore = 0;

            return;

        }

        if (2 - s > point.LakeZone) {

            // The bed meets the level where (1 - s^2)^2 has fallen to the bank's rise over the depth below it.
            var waterline = Math.Sqrt(1 - Math.Sqrt(BankRise / (basin.Depth + BankRise)));

            point.LakeLevel = level;
            point.LakeZone = 2 - s;
            point.LakeShore = Math.Max(s - waterline, 0) * basin.Radius * ragged;

        }

    }

    // Metres the bank stands above the lake's level where the bed meets it.
    private const double BankRise = 0.4;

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

// Lunar maria, where the real ground is dark.
public sealed class MareLayer(Landmass landmass) : ITerrainLayer {

    public double Lowest => 0;

    public double Highest => 0;

    public void Apply(ref TerrainPoint point) => point.Mare = Math.Clamp(landmass.Sample(LandmassChannel.Mare, point.Direction), 0, 1);

}

// Craters and rolling ground below the measured heights' resolution. Where finer patches were measured they stand in for the made craters they are fine enough to show.
public sealed class CraterLayer(TerrainLayerContext context) : ITerrainLayer {

    private readonly RegolithField _field = new(context.Radius, context.Seed);
    private readonly TerrainPatch[] _patches = [.. context.Patches];

    public double Lowest => Math.Min(_patches.Select(p => p.MinHeight).Append(0).Min() - context.Landmass.MinHeight, 0) - RegolithField.Deepest;

    public double Highest => Math.Max(_patches.Select(p => p.MaxHeight).Append(0).Max() - context.Landmass.MaxHeight, 0) + RegolithField.Tallest;

    public void Apply(ref TerrainPoint point) {

        var up = new float3((float)point.Direction.X, (float)point.Direction.Y, (float)point.Direction.Z);
        var relief = new RegolithRelief();
        var octave = 0;

        foreach (var patch in _patches) {

            var measured = patch.Sample(point.Position, out var weight);

            if (weight <= 0) {

                continue;

            }

            if (weight < 1) {

                octave = Add(point, up, octave, patch.Detail, ref relief);

            }

            while (octave < RegolithField.Octaves && RegolithField.Radius(octave) > patch.Detail) {

                octave++;

            }

            point.Height += relief.Height;
            point.Height += (measured - point.Height) * weight;
            relief.Height = 0;
            relief.Ejecta *= (float)(1 - weight);

        }

        Add(point, up, octave, 0, ref relief);

        point.Height += relief.Height;
        point.CoverHeight = point.Height;
        point.Ejecta = relief.Ejecta;

    }

    // Adds the octaves from one on whose craters are larger than smallest, and returns the next.
    private int Add(in TerrainPoint point, float3 up, int octave, double smallest, ref RegolithRelief relief) {

        for (; octave < RegolithField.Octaves && RegolithField.Radius(octave) > smallest; octave++) {

            var carried = RegolithField.Carried(octave, point.Resolution);

            if (carried <= 0) {

                break;

            }

            _field.Apply(point.Position, up, octave, (float)point.Mare, (float)carried, ref relief);

        }

        return octave;

    }

}
