using Brutal.Numerics;

namespace FullThrust.Core.Rendering;

// One FFT patch of the sea: its side in metres and the band of wavelengths it carries, so nested patches never count a wave twice.
public readonly record struct OceanCascade(double Patch, double LongestWavelength, double ShortestWavelength);

// Swell from distant weather: its significant height and wavelength in metres, and its heading in radians from the wind's.
public readonly record struct OceanSwell(double Height, double Wavelength, double Heading);

// A wind sea's directional spectrum (JONSWAP, Hasselmann spreading) as Tessendorf amplitudes on FFT grids, scaled so its slopes match Cox and Munk.
public static class OceanSpectrum {

    public const double Gravity = 9.81;

    // Wavenumber where gravity and capillary waves cross over.
    public const double CapillaryWavenumber = 370;

    // Ripples shorter than this are left to surface roughness, so no cascade carries detail its texels would alias.
    public const double ShortestWave = 0.05;

    public static double Dispersion(double k) => Math.Sqrt(Gravity * k * (1 + k * k / (CapillaryWavenumber * CapillaryWavenumber)));

    // Mean square slope of a wind sea (Cox and Munk 1954); must match SlopeVariance in ocean.glsl.
    public static double SlopeVariance(double wind) => 0.003 + 0.00512 * wind;

    // Patches whose sides share no simple ratio, each carrying waves from a quarter of the next one's side down to its own shortest.
    public static OceanCascade[] Cascades(ReadOnlySpan<double> patches) {

        var cascades = new OceanCascade[patches.Length];

        for (var i = 0; i < patches.Length; i++) {

            var longest = i == 0 ? double.PositiveInfinity : patches[i] / 4;
            var shortest = i + 1 < patches.Length ? patches[i + 1] / 4 : ShortestWave;

            cascades[i] = new OceanCascade(patches[i], longest, shortest);

        }

        return cascades;

    }

    // Fills size*size amplitudes per cascade (h0(k), then conj(h0(-k))) and each cascade's slope variance; all cascades together carry share of the Cox-Munk slope variance, and any swell rides on top.
    public static void Generate(int size, ReadOnlySpan<OceanCascade> cascades, double wind, double share, int seed, Span<float4> amplitudes, Span<double> variances, OceanSwell swell = default) {

        var random = new Random(seed);
        var count = size * size;
        var h0 = new double2[count];
        var total = 0.0;

        for (var c = 0; c < cascades.Length; c++) {

            var cascade = cascades[c];
            var dk = Math.Tau / cascade.Patch;
            var low = Math.Tau / cascade.LongestWavelength;
            var high = Math.Tau / cascade.ShortestWavelength;
            var variance = 0.0;

            for (var y = 0; y < size; y++) {

                for (var x = 0; x < size; x++) {

                    var kx = (x < size / 2 ? x : x - size) * dk;
                    var ky = (y < size / 2 ? y : y - size) * dk;
                    var k = Math.Sqrt(kx * kx + ky * ky);
                    var gaussian = Gaussian(random);
                    var spectrum = k >= low && k < high && k > 0 ? Directional(kx, ky, k, wind) * dk * dk : 0;

                    // Each of h0(k) and h0(-k) carries half of the energy, and the complex gaussian has a mean square of two.
                    h0[y * size + x] = gaussian * Math.Sqrt(spectrum * 0.25);
                    variance += k * k * spectrum;

                }

            }

            variances[c] = variance;
            total += variance;

            var output = amplitudes.Slice(c * count, count);

            for (var y = 0; y < size; y++) {

                for (var x = 0; x < size; x++) {

                    var a = h0[y * size + x];
                    var b = h0[(size - y) % size * size + (size - x) % size];

                    output[y * size + x] = new float4((float)a.X, (float)a.Y, (float)b.X, (float)-b.Y);

                }

            }

        }

        var scale = total > 0 ? share * SlopeVariance(wind) / total : 0;
        var amplitude = (float)Math.Sqrt(scale);

        for (var i = 0; i < cascades.Length * count; i++) {

            amplitudes[i] *= amplitude;

        }

        for (var c = 0; c < cascades.Length; c++) {

            variances[c] *= scale;

        }

        if (swell.Height > 0) {

            AddSwell(size, cascades, swell, seed, amplitudes);

        }

    }

    // Swell run in from distant storms: a narrow band of long waves around one wavelength and heading, carrying the given significant height, in whichever cascade holds that wavelength.
    private static void AddSwell(int size, ReadOnlySpan<OceanCascade> cascades, OceanSwell swell, int seed, Span<float4> amplitudes) {

        const double Width = 0.12;
        const double Spread = 24;

        var count = size * size;
        var peak = Math.Tau / swell.Wavelength;
        var c = 0;

        while (c + 1 < cascades.Length && swell.Wavelength <= cascades[c].ShortestWavelength) {

            c++;

        }

        var dk = Math.Tau / cascades[c].Patch;
        var shape = new double[count];
        var total = 0.0;

        for (var y = 0; y < size; y++) {

            for (var x = 0; x < size; x++) {

                var kx = (x < size / 2 ? x : x - size) * dk;
                var ky = (y < size / 2 ? y : y - size) * dk;
                var k = Math.Sqrt(kx * kx + ky * ky);

                if (k <= 0) {

                    continue;

                }

                var offset = (k - peak) / (Width * peak);
                var heading = Math.Cos((Math.Atan2(ky, kx) - swell.Heading) * 0.5);

                shape[y * size + x] = Math.Exp(-0.5 * offset * offset) * Math.Pow(Math.Abs(heading), 2 * Spread);
                total += shape[y * size + x];

            }

        }

        if (total <= 0) {

            return;

        }

        // Heights have a variance of a sixteenth of the significant height squared, shared out over the band.
        var random = new Random(seed ^ 0x5EA5);
        var variance = swell.Height * swell.Height / 16;
        var h0 = new double2[count];

        for (var i = 0; i < count; i++) {

            h0[i] = Gaussian(random) * Math.Sqrt(variance * shape[i] / total * 0.25);

        }

        var output = amplitudes.Slice(c * count, count);

        for (var y = 0; y < size; y++) {

            for (var x = 0; x < size; x++) {

                var a = h0[y * size + x];
                var b = h0[(size - y) % size * size + (size - x) % size];

                output[y * size + x] += new float4((float)a.X, (float)a.Y, (float)b.X, (float)-b.Y);

            }

        }

    }

    // Wave energy per unit wavenumber area travelling along (kx, ky), with the wind along +x.
    public static double Directional(double kx, double ky, double k, double wind) {

        var omega = Dispersion(k);
        var group = Gravity * (1 + 3 * k * k / (CapillaryWavenumber * CapillaryWavenumber)) / (2 * omega);
        var peak = 0.855 * Gravity / wind;

        return Jonswap(omega, peak) * group / k * Spreading(Math.Atan2(ky, kx), omega, peak, wind);

    }

    // A fully developed sea's frequency spectrum, its peak sharpened by the JONSWAP factor.
    private static double Jonswap(double omega, double peak) {

        const double Alpha = 0.0081;
        const double Gamma = 3.3;

        var sigma = omega <= peak ? 0.07 : 0.09;
        var r = Math.Exp(-(omega - peak) * (omega - peak) / (2 * sigma * sigma * peak * peak));

        return Alpha * Gravity * Gravity / Math.Pow(omega, 5) * Math.Exp(-1.25 * Math.Pow(peak / omega, 4)) * Math.Pow(Gamma, r);

    }

    // Hasselmann et al. 1980: waves near the peak run with the wind, shorter and longer ones spread wider.
    private static double Spreading(double theta, double omega, double peak, double wind) {

        var ratio = omega / peak;
        var s = ratio <= 1 ? 6.97 * Math.Pow(ratio, 4.06) : 9.77 * Math.Pow(ratio, -2.33 - 1.45 * (wind * peak / Gravity - 1.17));
        var normal = Math.Exp(LogGamma(s + 1) - LogGamma(s + 0.5)) / (2 * Math.Sqrt(Math.PI));

        return normal * Math.Pow(Math.Abs(Math.Cos(theta * 0.5)), 2 * s);

    }

    private static double2 Gaussian(Random random) {

        // Box-Muller.
        var u = 1 - random.NextDouble();
        var v = random.NextDouble();
        var r = Math.Sqrt(-2 * Math.Log(u));

        return new double2(r * Math.Cos(Math.Tau * v), r * Math.Sin(Math.Tau * v));

    }

    // Lanczos approximation, g = 7.
    private static double LogGamma(double x) {

        ReadOnlySpan<double> c = [0.99999999999980993, 676.5203681218851, -1259.1392167224028, 771.32342877765313, -176.61502916214059, 12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7];

        if (x < 0.5) {

            return Math.Log(Math.PI / Math.Sin(Math.PI * x)) - LogGamma(1 - x);

        }

        x -= 1;

        var sum = c[0];

        for (var i = 1; i < c.Length; i++) {

            sum += c[i] / (x + i);

        }

        var t = x + 7.5;

        return 0.5 * Math.Log(Math.Tau) + (x + 0.5) * Math.Log(t) - t + Math.Log(sum);

    }

}
