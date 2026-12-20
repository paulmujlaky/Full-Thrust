using Brutal.Numerics;
using FullThrust.Core.Rendering;

namespace FullThrust.Core.Tests;

public class OceanSpectrumTests {

    private const int Size = 64;
    private const double Wind = 10;
    private const double Share = 0.75;

    private static readonly double[] Patches = [5471.0, 389.3, 27.83, 1.987];

    private static (float4[] Amplitudes, double[] Variances, OceanCascade[] Cascades) Generate(int seed) {

        var cascades = OceanSpectrum.Cascades(Patches);
        var amplitudes = new float4[Size * Size * Patches.Length];
        var variances = new double[Patches.Length];

        OceanSpectrum.Generate(Size, cascades, Wind, Share, seed, amplitudes, variances);

        return (amplitudes, variances, cascades);

    }

    private static double Wavenumber(int x, int y, double patch) {

        var kx = (x < Size / 2 ? x : x - Size) * Math.Tau / patch;
        var ky = (y < Size / 2 ? y : y - Size) * Math.Tau / patch;

        return Math.Sqrt(kx * kx + ky * ky);

    }

    [Fact]
    public void CascadesCarryTheCoxMunkSlopeVariance() {

        var (_, variances, _) = Generate(1);

        Assert.Equal(Share * OceanSpectrum.SlopeVariance(Wind), variances.Sum(), 9);
        Assert.All(variances, v => Assert.True(v > 0));

    }

    [Fact]
    public void RandomAmplitudesMatchTheExpectedSlopes() {

        // Averaged over seeds, the realised mean square slope of each cascade matches its expectation.
        var (_, expected, cascades) = Generate(1);
        var realised = new double[Patches.Length];
        const int Seeds = 40;

        for (var seed = 0; seed < Seeds; seed++) {

            var (amplitudes, _, _) = Generate(seed + 100);

            for (var c = 0; c < cascades.Length; c++) {

                for (var y = 0; y < Size; y++) {

                    for (var x = 0; x < Size; x++) {

                        var a = amplitudes[c * Size * Size + y * Size + x];
                        var k = Wavenumber(x, y, cascades[c].Patch);

                        realised[c] += k * k * (a.X * a.X + a.Y * a.Y + a.Z * a.Z + a.W * a.W) / Seeds;

                    }

                }

            }

        }

        for (var c = 0; c < cascades.Length; c++) {

            Assert.InRange(realised[c] / expected[c], 0.85, 1.15);

        }

    }

    [Fact]
    public void CascadesNeverCountAWaveTwice() {

        var (amplitudes, _, cascades) = Generate(3);

        for (var c = 0; c < cascades.Length; c++) {

            var cascade = cascades[c];

            for (var y = 0; y < Size; y++) {

                for (var x = 0; x < Size; x++) {

                    var a = amplitudes[c * Size * Size + y * Size + x];
                    var k = Wavenumber(x, y, cascade.Patch);
                    var inside = k > 0 && Math.Tau / k <= cascade.LongestWavelength && Math.Tau / k > cascade.ShortestWavelength;

                    if (!inside) {

                        Assert.Equal(0f, a.X);
                        Assert.Equal(0f, a.Y);

                    }

                }

            }

            if (c + 1 < cascades.Length) {

                Assert.Equal(cascade.ShortestWavelength, cascades[c + 1].LongestWavelength);

            }

        }

    }

    [Fact]
    public void SwellCarriesItsSignificantHeight() {

        const int Grid = 256;
        const int Seeds = 10;

        var swell = new OceanSwell(1.2, 110, 0.4);
        var cascades = OceanSpectrum.Cascades(Patches);
        var count = Grid * Grid;
        var realised = 0.0;

        for (var seed = 0; seed < Seeds; seed++) {

            var calm = new float4[count * Patches.Length];
            var swollen = new float4[count * Patches.Length];
            var variances = new double[Patches.Length];

            OceanSpectrum.Generate(Grid, cascades, Wind, Share, seed, calm, variances);
            OceanSpectrum.Generate(Grid, cascades, Wind, Share, seed, swollen, variances, swell);

            // Each texel holds h0(k) and conj(h0(-k)), so its square sums to that wave's share of the height variance.
            for (var i = 0; i < calm.Length; i++) {

                var d = swollen[i] - calm[i];

                realised += (d.X * d.X + d.Y * d.Y + d.Z * d.Z + d.W * d.W) / Seeds;

            }

        }

        Assert.InRange(realised / (swell.Height * swell.Height / 16), 0.8, 1.2);

    }

    [Fact]
    public void ConjugatePairsMakeARealSurface() {

        var (amplitudes, _, _) = Generate(5);

        for (var y = 0; y < Size; y++) {

            for (var x = 0; x < Size; x++) {

                var a = amplitudes[y * Size + x];
                var mirror = amplitudes[(Size - y) % Size * Size + (Size - x) % Size];

                Assert.Equal(mirror.X, a.Z);
                Assert.Equal(-mirror.Y, a.W);

            }

        }

    }

}
