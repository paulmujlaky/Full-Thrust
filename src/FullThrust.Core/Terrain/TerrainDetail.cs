using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// What the baked data says about the ground around a sample, for synthesising relief finer than the data.
public readonly struct TerrainDetailContext {

    // Spacing of the data in metres: detail only adds wavelengths shorter than this.
    public readonly double Texel;

    // Uphill direction in the body-fixed frame, scaled by the slope (metres per metre).
    public readonly double3 Gradient;

    // 0 on graded sites, where the apron must stay smooth, up to 1.
    public readonly double Strength;

    // The detail's roughness floor blended over the nearest cover texels, so relief never steps where the class changes.
    public readonly double Floor;

    public TerrainDetailContext(double texel, double3 gradient, double strength, double floor) {

        Texel = texel;
        Gradient = gradient;
        Strength = strength;
        Floor = floor;

    }

    public double Slope => Gradient.Length();

}

// Relief and surface features below a data provider's resolution.
public interface ITerrainDetail {

    // Largest height change Apply can make, for bounds.
    double MaxAmplitude { get; }

    // Least slope the relief keeps on flat ground of a cover class.
    double Floor(TerrainCover cover);

    void Apply(double3 direction, double resolution, in TerrainDetailContext context, ref TerrainSample sample);

}

// Continues the data's own roughness below its texel: the slope at the data scale sets the fractal amplitude.
public sealed class ContinentalDetail : ITerrainDetail {

    private const double Hurst = 0.78;
    private const int MaxOctaves = 14;

    private readonly GradientNoise _noise;
    private readonly double _radius;
    private readonly double _gain;
    private readonly int _seed;

    public ContinentalDetail(double radius, int seed, double gain) {

        _radius = radius;
        _seed = seed;
        _gain = gain;
        _noise = new GradientNoise(seed ^ 0x5EED);

    }

    public double MaxAmplitude => 600;

    // Flat country still has dunes, levees and fields; water surfaces have none.
    public double Floor(TerrainCover cover) => cover switch {

        TerrainCover.Water => 0.0,
        TerrainCover.Ocean => 0.004,
        TerrainCover.Urban or TerrainCover.Crop => 0.002,
        TerrainCover.Wetland or TerrainCover.Mangrove => 0.0015,
        TerrainCover.Bare or TerrainCover.Sparse => 0.012,
        _ => 0.006,

    };

    public void Apply(double3 direction, double resolution, in TerrainDetailContext context, ref TerrainSample sample) {

        if (context.Strength <= 0 || context.Texel <= resolution) {

            return;

        }

        var slope = context.Slope;

        // Coasts are flatter still: beaches, flats and marsh.
        var coast = SmoothStep(0, 0.1, Math.Min(sample.Water, 1 - sample.Water));
        var floor = double.Lerp(context.Floor, Math.Min(context.Floor, 0.002), coast);

        var roughness = Math.Min(Math.Max(slope, floor), 1.2) * _gain;
        var steep = SmoothStep(0.08, 0.45, slope);
        var downhill = slope > 1e-6 ? -context.Gradient / slope : double3.Zero;
        var across = double3.Cross(direction, downhill);
        var point = direction * _radius;
        var top = context.Texel * 0.5;
        var sum = 0.0;
        var wavelength = top;

        for (var octave = 0; octave < MaxOctaves && wavelength >= resolution; octave++) {

            var amplitude = roughness * top * Math.Pow(wavelength / top, Hurst) * 0.5;
            var weight = SmoothStep(resolution, 2 * resolution, wavelength);
            var q = point / wavelength;
            var offset = octave * 19.31 + _seed;
            var n = _noise.Noise(q.X + offset, q.Y - offset, q.Z + offset * 0.7);

            if (steep > 0 && wavelength > 8) {

                // The data's slope is one direction across a whole face, so the gullies swing off it with noise or they would run in parallel ruled lines.
                var swing = 0.6 * _noise.Noise(q.X * 0.5 - offset, q.Y * 0.5 + offset, q.Z * 0.5 + 3.1);
                var bent = across * Math.Cos(swing) + downhill * Math.Sin(swing);
                var gully = Gullies(point, wavelength, bent, octave);

                // V-shaped valleys between ridged divides, as erosion leaves them.
                var ridge = 1 - 2 * Math.Abs(n);

                n = double.Lerp(n, 0.45 - Math.Abs(gully) * 0.9 + 0.35 * ridge, steep * 0.65);

            }

            sum += amplitude * weight * n;
            wavelength *= 0.5;

        }

        sample.Height += sum * context.Strength;

    }

    // Phase-randomised stripes across the slope, blended over a jittered lattice so they never show a cell; values in [-1, 1].
    private double Gullies(double3 point, double wavelength, double3 across, int octave) {

        var cell = wavelength * 3;
        var q = point / cell;
        var bx = Math.Floor(q.X);
        var by = Math.Floor(q.Y);
        var bz = Math.Floor(q.Z);
        var fx = q.X - bx;
        var fy = q.Y - by;
        var fz = q.Z - bz;
        var sum = 0.0;

        for (var corner = 0; corner < 8; corner++) {

            var cx = corner & 1;
            var cy = (corner >> 1) & 1;
            var cz = (corner >> 2) & 1;
            var w = Weight(fx, cx) * Weight(fy, cy) * Weight(fz, cz);
            var phase = Hash(bx + cx, by + cy, bz + cz, octave) * Math.Tau;
            var centre = new double3(bx + cx, by + cy, bz + cz) * cell;

            sum += w * Math.Cos(double3.Dot(point - centre, across) * (Math.Tau / wavelength) + phase);

        }

        return sum;

    }

    private static double Weight(double f, int corner) {

        var t = corner == 0 ? 1 - f : f;

        return t * t * (3 - 2 * t);

    }

    private double Hash(double x, double y, double z, int octave) {

        unchecked {

            var h = (ulong)(long)x * 0x9E3779B97F4A7C15UL ^ (ulong)(long)y * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(long)z * 0x165667B19E3779F9UL ^ (ulong)(octave * 0x27D4EB2F + _seed);

            h ^= h >> 33;
            h *= 0xFF51AFD7ED558CCDUL;
            h ^= h >> 33;

            return (h >> 11) * (1.0 / (1UL << 53));

        }

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}

// Craters too small for the data, down to metres, plus regolith roughness that continues the data's slope.
public sealed class CrateredDetail : ITerrainDetail {

    private const double Hurst = 0.85;

    private readonly GradientNoise _noise;
    private readonly CraterField _craters;
    private readonly double _radius;
    private readonly int _seed;

    public CrateredDetail(double radius, int seed, double largestCrater, double smallestCrater, double density) {

        _radius = radius;
        _seed = seed;
        _noise = new GradientNoise(seed ^ 0x3A7E);
        _craters = new CraterField(radius, largestCrater, smallestCrater, density, seed);

    }

    public double MaxAmplitude => _craters.MaxDepth + 200;

    public double Floor(TerrainCover cover) => 0;

    public void Apply(double3 direction, double resolution, in TerrainDetailContext context, ref TerrainSample sample) {

        if (context.Strength <= 0) {

            return;

        }

        var height = 0.0;
        var feature = (double)sample.Feature;

        _craters.Apply(direction, resolution, sample.Moisture, ref height, ref feature);

        var roughness = Math.Clamp(context.Slope, 0.01, 0.6);
        var top = context.Texel * 0.5;
        var point = direction * _radius;
        var wavelength = top;

        for (var octave = 0; octave < 12 && wavelength >= resolution; octave++) {

            var amplitude = roughness * top * Math.Pow(wavelength / top, Hurst) * 0.35;
            var weight = SmoothStep(resolution, 2 * resolution, wavelength);
            var q = point / wavelength;
            var offset = octave * 23.7 + _seed;

            height += amplitude * weight * _noise.Noise(q.X + offset, q.Y + offset * 0.3, q.Z - offset);
            wavelength *= 0.5;

        }

        sample.Height += height * context.Strength;
        sample.Feature = (float)Math.Clamp(feature * context.Strength, 0, 1);

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
