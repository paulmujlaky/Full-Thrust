using Brutal.Numerics;
using FullThrust.Core.Rendering;

namespace FullThrust.Core.Tests;

public class SeaFoamTests {

    private const int Size = 256;
    private const double Step = 0.15;

    private static readonly double[] Patches = [5471.0, 389.3, 27.83, 1.987];
    private static readonly float4[][] Web = FoamWeb.Bake(Size);

    [Theory]
    [InlineData(0.02)]
    [InlineData(0.1)]
    [InlineData(0.35)]
    [InlineData(0.8)]
    public void WebWhitensTheSameShareAtEveryMip(double share) {

        const double Soft = 0.12;

        foreach (var level in Web) {

            var line = FoamWeb.NormalNumber(share) * Math.Sqrt(1 + Soft * Soft);
            var white = level.Average(t => FoamWeb.ShareBelow((line - t.X) / Math.Sqrt(Math.Max(t.W - t.X * t.X, 0) + Soft * Soft)));

            Assert.InRange(white, share - 0.02, share + 0.02);

        }

    }

    [Fact]
    public void StreaksHideAsMuchAsLace() {

        foreach (var level in Web) {

            Assert.Equal(level.Average(t => t.X * t.X), level.Average(t => t.Y * t.Y), 0.03);

        }

    }

    [Fact]
    public void NormalNumbersInvertShares() {

        for (var share = 0.001; share < 1; share += 0.013) {

            Assert.Equal(share, FoamWeb.ShareBelow(FoamWeb.NormalNumber(share)), 1e-3);

        }

    }

    [Theory]
    [InlineData(7)]
    [InlineData(12)]
    [InlineData(20)]
    [InlineData(30)]
    public void BreakingCrestsLeaveTheCoverageSeenAtSea(double wind) {

        var choppiness = Math.Clamp(0.65 + 0.075 * wind, 0.9, 2.15);
        var amplitudes = new float4[Size * Size * Patches.Length];

        OceanSpectrum.Generate(Size, OceanSpectrum.Cascades(Patches), wind, 0.85, 7741, amplitudes, new double[Patches.Length], new OceanSwell(Math.Clamp(0.6 + 0.075 * wind, 0.7, 2.8), 110, 0.45));

        var breaking = Whitecaps.Breaking(Size, Patches[Whitecaps.Cascade], amplitudes.AsSpan(Whitecaps.Cascade * Size * Size, Size * Size), choppiness, wind);
        var crests = Foam(amplitudes, Whitecaps.Cascade, choppiness, breaking.X, breaking.Y);
        var covered = 1 - (1 - crests) * (1 - Whitecaps.Streaks(wind) * crests);

        Assert.InRange(covered / Whitecaps.Coverage(wind), 0.8, 1.25);

    }

    [Fact]
    public void PatchesStayPutWhenTheOriginMoves() {

        var point = new double2(48_213.7, -91_377.2);

        foreach (var tile in Patches) {

            var here = Seen(point, new double2(47_900, -91_000), 0.7, tile);
            var there = Seen(point, new double2(49_100, -91_950), 0.7, tile);

            Assert.Equal(here.Patch, there.Patch);
            Assert.Equal(here.Lattice.X, there.Lattice.X, 1e-6);
            Assert.Equal(here.Lattice.Y, there.Lattice.Y, 1e-6);
            Assert.Equal(1, Math.Cos(Math.Tau * (here.Tile.X - there.Tile.X)), 1e-9);
            Assert.Equal(1, Math.Cos(Math.Tau * (here.Tile.Y - there.Tile.Y)), 1e-9);

        }

    }

    // What the shader makes of a point, given its place from the floating origin.
    private static (int2 Patch, double2 Lattice, double2 Tile) Seen(double2 point, double2 origin, double heading, double tile) {

        var place = SeaPatches.Place(origin, heading, tile);
        var away = new double2(point.X - origin.X, point.Y - origin.Y);
        var tiles = new double2((Math.Cos(heading) * away.X + Math.Sin(heading) * away.Y) / tile, (Math.Cos(heading) * away.Y - Math.Sin(heading) * away.X) / tile);
        var skewed = SeaPatches.Skew(tiles);
        var x = place.Z + skewed.X;
        var y = place.W + skewed.Y;

        return (new int2((int)Math.Floor(x) & (SeaPatches.Period - 1), (int)Math.Floor(y) & (SeaPatches.Period - 1)), new double2(x - Math.Floor(x), y - Math.Floor(y)), new double2(place.X + tiles.X, place.Y + tiles.Y));

    }

    // Mean foam of a cascade as ocean_spectrum.comp, ocean_fft.comp and ocean_assemble.comp leave it, once it has settled.
    private static double Foam(float4[] amplitudes, int cascade, double choppiness, double threshold, double sharpness) {

        const int Frames = 40;
        const int Settled = 24;

        var foam = new double[Size * Size];
        var fade = Whitecaps.Kept(Step);
        var sum = 0.0;

        for (var frame = 0; frame < Frames; frame++) {

            var jacobian = Jacobian(amplitudes, cascade, choppiness, 100 + frame * Step);

            for (var i = 0; i < foam.Length; i++) {

                foam[i] = Math.Max(foam[i] * fade, Math.Clamp((threshold - jacobian[i]) * sharpness, 0, 1));

            }

            sum += frame >= Settled ? foam.Average() : 0;

        }

        return sum / (Frames - Settled);

    }

    private static double[] Jacobian(float4[] amplitudes, int cascade, double choppiness, double time) {

        var shear = new double2[Size * Size];
        var stretch = new double2[Size * Size];

        for (var i = 0; i < shear.Length; i++) {

            var x = i % Size;
            var y = i / Size;
            var kx = (x < Size / 2 ? x : x - Size) * Math.Tau / Patches[cascade];
            var ky = (y < Size / 2 ? y : y - Size) * Math.Tau / Patches[cascade];
            var k = Math.Max(Math.Sqrt(kx * kx + ky * ky), 1e-6);
            var phase = -OceanSpectrum.Dispersion(k) * time;
            var a = amplitudes[cascade * Size * Size + i];
            var h = Multiply(new double2(a.X, a.Y), phase) + Multiply(new double2(a.Z, a.W), -phase);
            var across = -kx * ky / k;

            shear[i] = new double2(h.X - across * h.Y, h.Y + across * h.X);
            stretch[i] = new double2(-kx * kx / k * h.X + ky * ky / k * h.Y, -kx * kx / k * h.Y - ky * ky / k * h.X);

        }

        Transform(shear);
        Transform(stretch);

        var jacobian = new double[shear.Length];

        for (var i = 0; i < jacobian.Length; i++) {

            jacobian[i] = (1 + choppiness * stretch[i].X) * (1 + choppiness * stretch[i].Y) - choppiness * choppiness * shear[i].Y * shear[i].Y;

        }

        return jacobian;

    }

    private static double2 Multiply(double2 a, double phase) => new(a.X * Math.Cos(phase) - a.Y * Math.Sin(phase), a.X * Math.Sin(phase) + a.Y * Math.Cos(phase));

    private static void Transform(double2[] field) {

        Parallel.For(0, Size, row => Transform(field, row * Size, 1));
        Parallel.For(0, Size, column => Transform(field, column, Size));

    }

    private static void Transform(double2[] field, int start, int stride) {

        var line = new double2[Size];

        for (var i = 0; i < Size; i++) {

            var reversed = 0;

            for (var bit = 1; bit < Size; bit <<= 1) {

                reversed = reversed << 1 | ((i & bit) != 0 ? 1 : 0);

            }

            line[reversed] = field[start + i * stride];

        }

        for (var span = 1; span < Size; span *= 2) {

            for (var position = 0; position < span; position++) {

                var angle = Math.PI * position / span;

                for (var i = position; i < Size; i += 2 * span) {

                    var a = line[i];
                    var b = Multiply(line[i + span], angle);

                    line[i] = a + b;
                    line[i + span] = a - b;

                }

            }

        }

        for (var i = 0; i < Size; i++) {

            field[start + i * stride] = line[i];

        }

    }

}
