using System.Diagnostics;
using Brutal.Numerics;
using FullThrust.Core.Rendering;
using Xunit.Abstractions;

namespace FullThrust.Core.Tests;

public class ShoreSwellTests(ITestOutputHelper output) {

    private const int Side = 512;

    private static readonly double[] Straight = [0, 0];

    // depth: metres of water at a plane point, negative on land.
    private static SwellBed Bed(Func<double, double, double> depth, double texel, double2 centre) {

        var water = new float[Side * Side];
        var height = new float[Side * Side];
        var sea = new float[Side * Side];
        var offshore = new float[Side * Side];

        Parallel.For(0, Side, y => {

            for (var x = 0; x < Side; x++) {

                var i = y * Side + x;

                water[i] = (float)depth(centre.X + (x + 0.5 - Side * 0.5) * texel, centre.Y + (y + 0.5 - Side * 0.5) * texel);
                height[i] = -water[i];
                sea[i] = water[i] > 0 ? 1 : 0;

            }

        });

        OceanShore.Offshore(sea, height, Side, texel, 2000, offshore);

        return new SwellBed(water, offshore, Side, texel, centre);

    }

    // Land east of x = 500, the bed falling a fiftieth seaward to 60 m.
    private static double Beach(double x, double y) => Math.Min((500 - x) * 0.02, 60);

    // An island 500 m across on a shelf 25 m deep.
    private static double Island(double x, double y) => Math.Min((Math.Sqrt(x * x + y * y) - 250) * 0.03, 25);

    private static SwellMap Solve(Func<double, double, double> depth, double heading, double2 centre, SwellMap? previous = null, double2 outerCentre = default) {

        var outer = ShoreSwell.Solve(Bed(depth, 128, outerCentre), heading, Straight, null, null, new ShoreSwell.Scratch(Side));

        return ShoreSwell.Solve(Bed(depth, 8, centre), heading, Straight, outer, previous, new ShoreSwell.Scratch(Side))!;

    }

    // Radians a crest's phase falls behind over a texel's step, as the shaders put it together.
    private static double2 Number(SwellMap map, SwellBed bed, int train, int x, int y) {

        double Phase(int px, int py) => -(Math.Tau * map.Turns[train][py * Side + px] + ShoreSwell.Nominal(train, bed.Offshore[py * Side + px]));

        const int Reach = 12;

        return new double2(Phase(x + Reach, y) - Phase(x - Reach, y), Phase(x, y + Reach) - Phase(x, y - Reach)) / (2 * Reach * map.Texel);

    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ABeachTurnsCrestsBySnellsLaw(int train) {

        const double Angle = 0.7;

        var map = Solve(Beach, Angle, default);
        var bed = Bed(Beach, 8, default);
        var deep = ShoreSwell.WaveNumber(ShoreSwell.Frequency(train), 1000);

        // Averaged along the shore, past the coast's own unevenness.
        foreach (var offshore in new[] { 150, 300, 500 }) {

            var x = (int)((500 - offshore) / 8.0 + Side * 0.5);
            var sum = default(double2);
            var rows = 0;

            for (var y = 60; y < Side - 60; y += 4) {

                sum += Number(map, bed, train, x, y);
                rows++;

            }

            var k = ShoreSwell.WaveNumber(ShoreSwell.Frequency(train), offshore * 0.02);
            var expected = Math.Asin(Math.Sin(Angle) * deep / k);
            var mean = sum / rows;

            output.WriteLine($"{offshore} m: {Math.Atan2(mean.Y, mean.X):F3} against {expected:F3}, k {mean.Length():F4} against {k:F4}");
            Assert.InRange(Math.Atan2(mean.Y, mean.X), expected - 0.05, expected + 0.05);

        }

    }

    [Fact]
    public void AnIslandHasALeeAndCrestsWrapRoundIt() {

        var map = Solve(Island, 0, default);
        var bed = Bed(Island, 8, default);

        float Gain(double x, double y) => map.Gains[0][(int)(y / 8 + Side * 0.5) * Side + (int)(x / 8 + Side * 0.5)];

        output.WriteLine($"front {Gain(-300, 0):F2}, flank {Gain(0, 320):F2}, lee {Gain(300, 0):F2}, open {Gain(-1500, 900):F2}, far lee {Gain(1200, 0):F2}");

        Assert.InRange(Gain(-1500, 900), 0.9, 1.1);
        Assert.True(Gain(-300, 0) > 1.7 * Gain(300, 0));

        // Behind the island they come round either side towards its shore.
        var north = Number(map, bed, 0, (int)(230 / 8.0 + Side * 0.5), (int)(230 / 8.0 + Side * 0.5));
        var south = Number(map, bed, 0, (int)(230 / 8.0 + Side * 0.5), (int)(-230 / 8.0 + Side * 0.5));

        output.WriteLine($"north {north}, south {south}");
        Assert.True(north.Y < 0);
        Assert.True(south.Y > 0);

    }

    [Theory]
    [InlineData(false, 0, 0.05)]
    [InlineData(true, 0, 0.1)]
    [InlineData(true, 8192, 0.25)]
    public void ARebuiltMapCarriesItsPhasesOn(bool ragged, double outerStep, double most) {

        Func<double, double, double> depth = ragged ? Ragged : Island;
        var before = Solve(depth, 0.4, default);
        var after = Solve(depth, 0.4, new double2(512, -256), before, new double2(outerStep, 0));
        var bed = Bed(depth, 8, new double2(512, -256));
        var off = new List<double>();

        for (var y = 100; y < 400; y++) {

            for (var x = 100; x < 400; x++) {

                var i = y * Side + x;
                var j = (y - 32) * Side + x + 64;

                if (after.Reached[i] && before.Reached[j] && bed.Offshore[i] is > 0 and < 600) {

                    off.Add(Math.Abs(after.Turns[0][i] - before.Turns[0][j]));

                }

            }

        }

        off.Sort();
        output.WriteLine($"median {off[off.Count / 2]:F4} turns, 95% {off[off.Count * 95 / 100]:F4}, most {off[^1]:F4}");
        Assert.True(off[off.Count * 95 / 100] < most);

    }

    [Fact]
    public void AnOffshoreSwellAndAnEnclosedBayStaySmallAndFinite() {

        // A bay closed all round, and a coast the swell runs straight away from.
        double Bay(double x, double y) => Math.Min((900 - Math.Sqrt(x * x + y * y)) * 0.02, 12);

        foreach (var (depth, heading) in new (Func<double, double, double>, double)[] { (Bay, 0.3), (Beach, Math.PI), (Beach, Math.PI + 0.02), (Beach, Math.PI / 2) }) {

            var map = Solve(depth, heading, default);
            var bed = Bed(depth, 8, default);
            var swell = new Half[Side * Side * 4];
            var lie = new Half[Side * Side * 4];
            var most = 0f;

            ShoreSwell.WriteSwell(null, map, 1, swell);
            ShoreSwell.WriteLie(bed, map, lie);

            Assert.All(swell, v => Assert.True(Half.IsFinite(v)));
            Assert.All(lie, v => Assert.True(Half.IsFinite(v)));

            for (var y = 128; y < 384; y++) {

                for (var x = 0; x < Side; x++) {

                    if (bed.Offshore[y * Side + x] is > 0 and < 300) {

                        most = Math.Max(most, map.Gains[0][y * Side + x]);

                    }

                }

            }

            output.WriteLine($"heading {heading:F2}: most {most:F2}");
            Assert.True(most < (heading > 1.5 && heading < 1.6 ? 0.9 : 0.5));

        }

    }

    [Fact]
    public void AFadeStartsAtTheOldMapAndEndsAtTheNew() {

        var before = Solve(Island, 0.4, default);
        var after = Solve(Island, 0.4, new double2(512, 0), before);
        var turned = Solve(Island, 1.2, new double2(512, 0), before);
        var texels = new Half[Side * Side * 4];
        var i = 250 * Side + 150;

        ShoreSwell.WriteSwell(before, after, 0, texels);
        Assert.Equal(before.Turns[0][i + 64], (float)texels[i * 4] + after.Base[0], 1);

        ShoreSwell.WriteSwell(before, after, 1, texels);
        Assert.Equal(after.Turns[0][i], (float)texels[i * 4] + after.Base[0], 1);

        ShoreSwell.WriteSwell(null, turned, 0, texels);
        Assert.Equal(0f, (float)texels[i * 4 + 2]);

    }

    [Fact]
    public void AWaveFarOutOfPhaseSinksBeforeTheNewOneRises() {

        var before = Solve(Island, 0.4, default);
        var after = Solve(Island, 0.4, default);
        var texels = new Half[Side * Side * 4];
        var i = 250 * Side + 150;

        for (var t = 0; t < after.Turns[0].Length; t++) {

            after.Turns[0][t] += 3;

        }

        ShoreSwell.WriteSwell(before, after, 0, texels);
        Assert.Equal(before.Turns[0][i], (float)texels[i * 4] + after.Base[0], 1);
        Assert.Equal(before.Gains[0][i], (float)texels[i * 4 + 2], 2);

        ShoreSwell.WriteSwell(before, after, 0.5f, texels);
        Assert.Equal(0f, (float)texels[i * 4 + 2], 2);

        ShoreSwell.WriteSwell(before, after, 1, texels);
        Assert.Equal(after.Turns[0][i], (float)texels[i * 4] + after.Base[0], 1);
        Assert.Equal(after.Gains[0][i], (float)texels[i * 4 + 2], 2);

    }

    [Fact]
    public void TheSurfRunsOnTheWayTheOpenSeaRan() {

        const int Grid = 256;
        const double Patch = 5471;
        const double Wind = 7;
        const double Downwind = 0.3;

        // OceanWaves.Swell at this wind, in the cascade that fades out over the last metres of depth.
        var swell = new OceanSwell(1.125, 110, 0.45);
        var amplitudes = new float4[Grid * Grid * 2];

        OceanSpectrum.Generate(Grid, OceanSpectrum.Cascades([Patch, 389.3]), Wind, 0.85, 7741, amplitudes, new double[2], swell);

        // Height of the sea as ocean_spectrum.comp and ocean_fft.comp make it.
        double Height(double2 wind, double seconds) {

            var sum = 0.0;

            for (var i = 0; i < Grid * Grid; i++) {

                var kx = (i % Grid < Grid / 2 ? i % Grid : i % Grid - Grid) * Math.Tau / Patch;
                var ky = (i / Grid < Grid / 2 ? i / Grid : i / Grid - Grid) * Math.Tau / Patch;
                var h = amplitudes[i];

                if (h.X * h.X + h.Y * h.Y + h.Z * h.Z + h.W * h.W < 1e-7) {

                    continue;

                }

                var turn = -OceanSpectrum.Dispersion(Math.Sqrt(kx * kx + ky * ky)) * seconds;
                var place = kx * wind.X + ky * wind.Y;

                sum += h.X * Math.Cos(place + turn) - h.Y * Math.Sin(place + turn) + h.Z * Math.Cos(place - turn) - h.W * Math.Sin(place - turn);

            }

            return sum;

        }

        // Waves carry energy against the product of their rise in time and their slope.
        var random = new Random(3);
        var points = Enumerable.Range(0, 500).Select(_ => new double2(random.NextDouble() * Patch, random.NextDouble() * Patch)).ToArray();
        var flows = points.AsParallel().AsOrdered().Select(p => {

            var here = Height(p, 100);
            var rise = Height(p, 100.1) - here;

            return new double2(Height(p + new double2(1, 0), 100) - here, Height(p + new double2(0, 1), 100) - here) * -rise;

        }).ToArray();
        var open = Downwind + Math.Atan2(flows.Sum(f => f.Y), flows.Sum(f => f.X));

        // The long train where the open sea hands over to it, against that way bent by Snell's law.
        var map = Solve(Beach, Downwind + swell.Heading, default);
        var bed = Bed(Beach, 8, default);
        var x = (int)((500 - 600) / 8.0 + Side * 0.5);
        var number = default(double2);

        for (var y = 60; y < Side - 60; y += 4) {

            number += Number(map, bed, 0, x, y);

        }

        var deep = ShoreSwell.WaveNumber(ShoreSwell.Frequency(0), 1000);
        var shoal = ShoreSwell.WaveNumber(ShoreSwell.Frequency(0), 12);
        var expected = Math.Asin(Math.Sin(open) * deep / shoal);

        // A phase that falls behind along the number, and gains with time, sends its crests along the number.
        output.WriteLine($"open sea {open:F2}, bent {expected:F2}, surf {Math.Atan2(number.Y, number.X):F2}");
        Assert.InRange(open, Downwind + swell.Heading - 0.15, Downwind + swell.Heading + 0.15);
        Assert.InRange(Math.Atan2(number.Y, number.X), expected - 0.1, expected + 0.1);

    }

    // A ragged coast of bays, points and islets over a shelf.
    private static double Ragged(double x, double y) {

        var coast = 500 + 250 * Math.Sin(y / 310) + 140 * Math.Sin(y / 97 + 1) + 900 * Math.Sin(y / 5200);
        var islets = 14 * Math.Exp(-((x + 700) * (x + 700) + (y - 400) * (y - 400)) / 40000) + 11 * Math.Exp(-((x + 300) * (x + 300) + (y + 900) * (y + 900)) / 20000);

        return Math.Min((coast - x) * 0.012, 40) + 2 * Math.Sin(x / 130) * Math.Sin(y / 170) - islets;

    }

    [Fact]
    public void ASolveStaysWithinItsBudget() {

        var far = Bed(Ragged, 128, default);
        var near = Bed(Ragged, 8, default);
        var farScratch = new ShoreSwell.Scratch(Side);
        var nearScratch = new ShoreSwell.Scratch(Side);
        var texels = new Half[Side * Side * 4];
        var best = new double[4];

        Array.Fill(best, double.MaxValue);

        SwellMap? map = null;
        var allocated = 0L;

        for (var run = 0; run < 6; run++) {

            var clock = Stopwatch.StartNew();
            var outer = ShoreSwell.Solve(far, 0.5, Straight, null, null, farScratch);

            best[0] = Math.Min(best[0], clock.Elapsed.TotalMilliseconds);
            allocated = GC.GetAllocatedBytesForCurrentThread();
            clock.Restart();
            map = ShoreSwell.Solve(near, 0.5, Straight, outer, map, nearScratch);
            best[1] = Math.Min(best[1], clock.Elapsed.TotalMilliseconds);
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            clock.Restart();
            ShoreSwell.WriteLie(near, map, texels);
            best[2] = Math.Min(best[2], clock.Elapsed.TotalMilliseconds);
            clock.Restart();
            ShoreSwell.WriteSwell(map, map, 0.5f, texels);
            best[3] = Math.Min(best[3], clock.Elapsed.TotalMilliseconds);

        }

        output.WriteLine($"far {best[0]:F1} ms, near {best[1]:F1} ms, lie {best[2]:F1} ms, swell {best[3]:F1} ms, near allocates {allocated / 1048576.0:F1} MB");
        Assert.True(best[0] < 400 && best[1] < 400);
        Assert.True(allocated < 8 * 1048576);

    }

}
