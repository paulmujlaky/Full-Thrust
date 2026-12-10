using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// Deterministic double-precision continents or cratered maria; callers trade detail for speed via the resolution.
public sealed class ProceduralTerrain : ITerrain {

    private const int MaxDetailOctaves = 28;

    private static readonly doubleQuat MareLattice = doubleQuat.CreateFromAxisAngle(double3.Normalize(new double3(0.36, 0.8, 0.48)), 0.97);

    private readonly TerrainData _data;
    private readonly double _radius;
    private readonly GradientNoise _noise;
    private readonly bool _cratered;
    private readonly CraterField _craters;
    private readonly TerrainSites _sites;

    public ProceduralTerrain(TerrainData data, double radius) {

        _data = data;
        _radius = radius;
        _noise = new GradientNoise(data.Seed);
        _cratered = string.Equals(data.Type, "cratered", StringComparison.OrdinalIgnoreCase);
        _craters = new CraterField(radius, data.LargestCrater, data.SmallestCrater, data.CraterDensity, data.Seed);

        if (!_cratered && !string.Equals(data.Type, "continental", StringComparison.OrdinalIgnoreCase)) {

            throw new InvalidDataException($"Unknown terrain type '{data.Type}'.");

        }

        HasOcean = data.Ocean;

        if (_cratered) {

            MinHeight = -(data.MareDepth + _craters.MaxDepth + 3 * data.DetailAmplitude);
            MaxHeight = _craters.MaxRim + 3 * data.DetailAmplitude;

        } else {

            MinHeight = -(data.OceanDepth + 3 * data.DetailAmplitude);
            MaxHeight = data.MountainHeight + 800 + 3 * data.DetailAmplitude;

        }

        _sites = new TerrainSites(data.Sites, radius, HasOcean, direction => Raw(direction, 0.5).Height);

    }

    public bool HasOcean { get; }

    public double MinHeight { get; }

    public double MaxHeight { get; }

    public double Radius => _radius;

    public IReadOnlyList<TerrainSite> Sites => _sites.Sites;

    public static double3 Direction(double latitude, double longitude) => TerrainSites.Direction(latitude, longitude);

    public double Height(double3 direction, double resolution = 1.0) => Sample(direction, resolution).Height;

    public TerrainSample Sample(double3 direction, double resolution) {

        var sample = Raw(direction, resolution);

        sample.Ocean = HasOcean && sample.Height < 0 ? 1 : 0;
        sample.Water = sample.Ocean;
        _sites.Apply(direction, ref sample);

        return sample;

    }

    private TerrainSample Raw(double3 direction, double resolution) => _cratered ? Cratered(direction, resolution) : Continental(direction, resolution);

    private TerrainSample Continental(double3 d, double resolution) {

        var f = _data.ContinentFrequency;
        var p = d * f;

        var wx = _noise.Noise(p.X * 1.7 + 3.1, p.Y * 1.7 + 7.2, p.Z * 1.7 + 1.3);
        var wy = _noise.Noise(p.X * 1.7 + 9.4, p.Y * 1.7 + 2.8, p.Z * 1.7 + 5.5);
        var wz = _noise.Noise(p.X * 1.7 + 4.6, p.Y * 1.7 + 8.1, p.Z * 1.7 + 6.9);

        var continent = _noise.Fbm(p.X + 0.45 * wx, p.Y + 0.45 * wy, p.Z + 0.45 * wz, 6) - 0.06;

        var land = SmoothStep(-0.012, 0.05, continent);
        var shelf = -120 - (_data.OceanDepth - 120) * SmoothStep(0.0, 0.16, -continent);
        var inland = SmoothStep(0.0, 0.3, continent);

        var belts = _noise.Fbm(p.X * 2.3 + 41.0, p.Y * 2.3 + 13.0, p.Z * 2.3 + 77.0, 3);
        var mountainMask = SmoothStep(0.12, 0.4, belts) * land;
        var ridges = mountainMask > 0 ? _noise.Ridged(p.X * 16, p.Y * 16, p.Z * 16, 7) : 0;
        var mountains = _data.MountainHeight * mountainMask * Math.Pow(ridges, 1.6);

        var lowland = 15 + 650 * inland;
        var height = shelf + (lowland + mountains - shelf) * land;

        height += Detail(d, resolution, 0.6 + 2.5 * mountainMask) * (0.3 + 0.7 * land);

        // Climate sets the broad belts; drainage and soil break them into patches a few kilometres across, so no plain is one colour.
        var climate = _noise.Fbm(p.X * 3.1 + 101.0, p.Y * 3.1 + 59.0, p.Z * 3.1 + 23.0, 4) * 1.4 + 0.5;
        var local = _noise.Fbm(p.X * 160.0 + 13.0, p.Y * 160.0 + 71.0, p.Z * 160.0 + 37.0, 4);
        var patches = _noise.Fbm(p.X * 1300.0 + 5.0, p.Y * 1300.0 + 43.0, p.Z * 1300.0 + 89.0, 3);
        var moisture = climate + 0.45 * local + 0.7 * patches;

        return new TerrainSample { Height = height, Moisture = (float)Math.Clamp(moisture, 0, 1), Feature = (float)(mountainMask * ridges) };

    }

    private TerrainSample Cratered(double3 d, double resolution) {

        var f = _data.ContinentFrequency;
        var p = d * f;

        var wx = _noise.Noise(p.X * 2.1 + 5.0, p.Y * 2.1 + 1.0, p.Z * 2.1 + 9.0);
        var wy = _noise.Noise(p.X * 2.1 + 2.0, p.Y * 2.1 + 8.0, p.Z * 2.1 + 3.0);
        var wz = _noise.Noise(p.X * 2.1 + 7.0, p.Y * 2.1 + 4.0, p.Z * 2.1 + 6.0);
        var warped = new double3(p.X + 0.45 * wx, p.Y + 0.45 * wy, p.Z + 0.45 * wz);

        // Mare shores trace a contour near zero, which hugs one lattice's planes; two lattices turned against each other leave none straight.
        var tilted = MareLattice * warped;
        var field = (_noise.Fbm(warped.X + 0.37, warped.Y + 0.61, warped.Z + 0.19, 5) + _noise.Fbm(tilted.X + 3.7, tilted.Y + 1.3, tilted.Z + 8.9, 5)) * Math.Sqrt(0.5);
        var mare = SmoothStep(0.04, 0.16, field);

        var height = -_data.MareDepth * mare + Detail(d, resolution, 1.0 - 0.65 * mare);
        var feature = 0.0;

        _craters.Apply(d, resolution, mare, ref height, ref feature);

        var regolith = 0.08 * _noise.Fbm(p.X * 37 + 17, p.Y * 37 + 31, p.Z * 37 + 53, 3);
        var tone = Math.Clamp(mare + regolith, 0, 1);

        return new TerrainSample { Height = height, Moisture = (float)tone, Feature = (float)Math.Clamp(feature, 0, 1) };

    }

    // Fractal detail from the base wavelength down to twice the requested resolution.
    private double Detail(double3 d, double resolution, double scale) {

        var wavelength = _data.DetailWavelength;
        var amplitude = _data.DetailAmplitude * scale;
        var decay = Math.Pow(0.5, _data.Roughness);
        var sum = 0.0;

        for (var octave = 0; octave < MaxDetailOctaves && wavelength >= resolution; octave++) {

            var frequency = _radius / wavelength;
            var weight = SmoothStep(resolution, 2 * resolution, wavelength);
            var offset = octave * 31.7;

            sum += amplitude * weight * _noise.Noise(d.X * frequency + offset, d.Y * frequency - offset, d.Z * frequency + offset * 0.5);

            wavelength *= 0.5;
            amplitude *= decay;

        }

        return sum;

    }

    private static double SmoothStep(double edge0, double edge1, double x) {

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);

        return t * t * (3 - 2 * t);

    }

}
