using Brutal.Numerics;

namespace FullThrust.Core.Rendering;

// After Overclock.js (MIT), foam-web-wgsl.js.
// A tiling net of floating foam: grains strewn evenly are carried by eddies as far as they go before turning over, then counted. Each texel holds the share of the net with more grains than it, as a normal number, so a threshold whitens the same share at any mip.
public static class FoamWeb {

    // Grains per texel, each way.
    private const int Over = 3;

    // Root mean square slope of the gradient noise, per cell.
    private const double Steep = 0.938;

    // Cells across a tile, how far they carry a grain against their width, and how much of that goes round and gathers nothing.
    private readonly record struct Eddy(int Across, int Along, double Far, double Round);

    // Metres are only relative; Even is how wide a stretch, as a share of the tile, a grain count is weighed against, and Much how far.
    private sealed record Net(double Across, double Along, Eddy[] Eddies, double EvenAcross, double EvenAlong, double Much);

    private static readonly Net Lace = new(12.8, 12.8, [new(5, 5, 0.15, 0.25), new(11, 11, 0.17, 0.3), new(27, 27, 0.14, 0.45), new(64, 64, 0.11, 0.5)], 0.3 / 12.8, 0.3 / 12.8, 0.8);

    private static readonly Net Streaks = new(12.8, 51.2, [new(6, 2, 0.04, 0.1), new(13, 5, 0.042, 0.12), new(21, 13, 0.045, 0.2), new(47, 40, 0.055, 0.3)], 0.3 / 12.8, 2 / 51.2, 0.85);

    // Cells across a tile of each octave of the lumps, and its share.
    private static readonly (int Cells, double Share)[] Lumps = [(3, 0.75), (8, 0.55), (23, 0.37)];

    // Every mip level of a size * size tile: lace, streaks drawn out along y, lumps and the square of the lace, whose mips less the squared lace give the variance a pixel hides.
    public static float4[][] Bake(int size) {

        double[] lace = [], streaks = [], lumps = [];

        Parallel.Invoke(() => lace = Ranks(Gather(Lace, size, 211)), () => streaks = Ranks(Gather(Streaks, size, 4211)), () => lumps = Heap(size, 9001));

        var levels = new List<float4[]> { new float4[size * size] };

        for (var i = 0; i < size * size; i++) {

            levels[0][i] = new float4((float)lace[i], (float)streaks[i], (float)lumps[i], (float)(lace[i] * lace[i]));

        }

        for (var side = size / 2; side > 0; side /= 2) {

            var finer = levels[^1];
            var level = new float4[side * side];

            for (var i = 0; i < level.Length; i++) {

                var corner = i / side * 2 * (side * 2) + i % side * 2;

                level[i] = 0.25f * (finer[corner] + finer[corner + 1] + finer[corner + side * 2] + finer[corner + side * 2 + 1]);

            }

            levels.Add(level);

        }

        return [.. levels];

    }

    // Share of a normal distribution under x (Winitzki); must match ShareBelow in foam_web.glsl.
    public static double ShareBelow(double x) {

        var u = 0.5 * x * x;

        return 0.5 + 0.5 * Math.Sign(x) * Math.Sqrt(1 - Math.Exp(-u * (1.27324 + 0.147 * u) / (1 + 0.147 * u)));

    }

    // The number that a share lies under, its inverse; must match NormalNumber in foam_web.glsl.
    public static double NormalNumber(double share) {

        var s = Math.Clamp(share, 0.0001, 0.9999);
        var l = Math.Log(4 * s * (1 - s));
        var a = 4.33075 + 0.5 * l;

        return Math.Sign(s - 0.5) * Math.Sqrt(2 * Math.Max(Math.Sqrt(Math.Max(a * a - 6.802721 * l, 0)) - a, 0));

    }

    // Grains at each texel, against how many lie round about, so threads far from any knot count as well.
    private static double[] Gather(Net net, int size, int seed) {

        var side = size * Over;
        var landed = new double2[side * side];
        var noises = net.Eddies.Select((e, k) => (Draw: new Gradients(e.Across, e.Along, seed + 2 * k), Turn: new Gradients(e.Across, e.Along, seed + 2 * k + 1))).ToArray();

        Parallel.For(0, side, y => {

            for (var x = 0; x < side; x++) {

                var u = (x + 0.5) / side;
                var v = (y + 0.5) / side;
                var at = new double2(u, v);

                for (var k = 0; k < noises.Length; k++) {

                    var eddy = net.Eddies[k];
                    var across = net.Across / eddy.Across;
                    var along = net.Along / eddy.Along;
                    var way = eddy.Far * Math.Sqrt(across * along) / (Steep * Math.Sqrt(0.5 * (1 / (across * across) + 1 / (along * along))));
                    var draw = noises[k].Draw.Slope(u, v);
                    var turn = noises[k].Turn.Slope(u, v);

                    at.X += way / net.Across * (draw.X / across + eddy.Round * turn.Y / along);
                    at.Y += way / net.Along * (draw.Y / along - eddy.Round * turn.X / across);

                }

                landed[y * side + x] = new double2(at.X * size - 0.5, at.Y * size - 0.5);

            }

        });

        var grains = new double[size * size];

        foreach (var at in landed) {

            var x = (int)Math.Floor(at.X);
            var y = (int)Math.Floor(at.Y);
            var fx = at.X - x;
            var fy = at.Y - y;

            grains[Wrap(y, size) * size + Wrap(x, size)] += (1 - fx) * (1 - fy);
            grains[Wrap(y, size) * size + Wrap(x + 1, size)] += fx * (1 - fy);
            grains[Wrap(y + 1, size) * size + Wrap(x, size)] += (1 - fx) * fy;
            grains[Wrap(y + 1, size) * size + Wrap(x + 1, size)] += fx * fy;

        }

        var dense = Blur(grains, size, 0.8, 0.8);
        var broad = Blur(dense, size, net.EvenAcross * size, net.EvenAlong * size);

        for (var i = 0; i < dense.Length; i++) {

            dense[i] = dense[i] / (Over * Over) / Math.Pow(broad[i] / (Over * Over) + 0.12, net.Much);

        }

        return dense;

    }

    // The densest texel gets the lowest number.
    private static double[] Ranks(double[] values) {

        var order = Enumerable.Range(0, values.Length).ToArray();

        Array.Sort((double[])values.Clone(), order);

        var ranks = new double[values.Length];

        for (var i = 0; i < order.Length; i++) {

            ranks[order[i]] = -NormalNumber((i + 0.5) / order.Length);

        }

        return ranks;

    }

    // Smooth noise of zero mean and unit variance.
    private static double[] Heap(int size, int seed) {

        var octaves = Lumps.Select((l, k) => new Gradients(l.Cells, l.Cells, seed + k)).ToArray();
        var values = new double[size * size];

        for (var i = 0; i < values.Length; i++) {

            for (var k = 0; k < octaves.Length; k++) {

                values[i] += Lumps[k].Share * octaves[k].Value((i % size + 0.5) / size, (i / size + 0.5) / size);

            }

        }

        var mean = values.Average();
        var deviation = Math.Sqrt(values.Average(v => (v - mean) * (v - mean)));

        for (var i = 0; i < values.Length; i++) {

            values[i] = (values[i] - mean) / deviation;

        }

        return values;

    }

    private static double[] Blur(double[] source, int size, double across, double along) {

        var rows = Blur(source, size, across, 1, size);

        return Blur(rows, size, along, size, 1);

    }

    private static double[] Blur(double[] source, int size, double width, int step, int line) {

        var reach = (int)Math.Ceiling(2.6 * width);
        var weights = Enumerable.Range(-reach, 2 * reach + 1).Select(k => Math.Exp(-0.5 * k * k / (width * width))).ToArray();
        var total = weights.Sum();
        var result = new double[source.Length];

        for (var row = 0; row < size; row++) {

            for (var i = 0; i < size; i++) {

                var sum = 0.0;

                for (var k = -reach; k <= reach; k++) {

                    sum += weights[k + reach] * source[row * line + Wrap(i + k, size) * step];

                }

                result[row * line + i * step] = sum / total;

            }

        }

        return result;

    }

    private static int Wrap(int i, int size) => (i % size + size) % size;

    // Gradient noise that repeats after so many cells.
    private sealed class Gradients {

        private readonly int _across;
        private readonly int _along;
        private readonly double2[] _gradients;

        public Gradients(int across, int along, int seed) {

            var random = new Random(seed);

            _across = across;
            _along = along;
            _gradients = new double2[across * along];

            for (var i = 0; i < _gradients.Length; i++) {

                var angle = random.NextDouble() * Math.Tau;

                _gradients[i] = new double2(Math.Cos(angle), Math.Sin(angle));

            }

        }

        public double Value(double u, double v) {

            var c = At(u, v);

            return 1.5 * double.Lerp(double.Lerp(c.A, c.B, c.Ease.X), double.Lerp(c.C, c.D, c.Ease.X), c.Ease.Y);

        }

        // How the noise changes across and along, per cell.
        public double2 Slope(double u, double v) {

            var c = At(u, v);
            var f = c.F;
            var steep = new double2(30 * f.X * f.X * (f.X * (f.X - 2) + 1), 30 * f.Y * f.Y * (f.Y * (f.Y - 2) + 1));
            var x = double.Lerp(double.Lerp(c.Ga.X, c.Gb.X, c.Ease.X), double.Lerp(c.Gc.X, c.Gd.X, c.Ease.X), c.Ease.Y);
            var y = double.Lerp(double.Lerp(c.Ga.Y, c.Gb.Y, c.Ease.X), double.Lerp(c.Gc.Y, c.Gd.Y, c.Ease.X), c.Ease.Y);

            return new double2(1.5 * (x + steep.X * double.Lerp(c.B - c.A, c.D - c.C, c.Ease.Y)), 1.5 * (y + steep.Y * double.Lerp(c.C - c.A, c.D - c.B, c.Ease.X)));

        }

        private (double2 F, double2 Ease, double2 Ga, double2 Gb, double2 Gc, double2 Gd, double A, double B, double C, double D) At(double u, double v) {

            var x = u * _across;
            var y = v * _along;
            var i = (int)Math.Floor(x);
            var j = (int)Math.Floor(y);
            var f = new double2(x - i, y - j);
            var ga = Gradient(i, j);
            var gb = Gradient(i + 1, j);
            var gc = Gradient(i, j + 1);
            var gd = Gradient(i + 1, j + 1);

            return (f, new double2(Ease(f.X), Ease(f.Y)), ga, gb, gc, gd, ga.X * f.X + ga.Y * f.Y, gb.X * (f.X - 1) + gb.Y * f.Y, gc.X * f.X + gc.Y * (f.Y - 1), gd.X * (f.X - 1) + gd.Y * (f.Y - 1));

        }

        private double2 Gradient(int i, int j) => _gradients[Wrap(j, _along) * _across + Wrap(i, _across)];

        private static double Ease(double f) => f * f * f * (f * (f * 6 - 15) + 10);

    }

}
