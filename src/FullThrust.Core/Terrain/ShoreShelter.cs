using System.Collections.Concurrent;
using Brutal.Numerics;

namespace FullThrust.Core.Terrain;

// How far land shuts the sea at a shore in, 0 on an open coast to 1 on a lagoon: the share of bearings along which the water runs on for kilometres, worked out a tile at a time.
public sealed class ShoreShelter(ReliefField relief) {

    // Metres of water a bearing has to cross to count as open. Lagoons are long, but only along one bearing.
    private const double Reach = 12_000;
    private const int Bearings = 24;

    // Shares of open bearings: a straight beach has half of them, a bay between headlands about a fifth.
    private const double Closed = 0.17;
    private const double Open = 0.32;

    // Metres between a tile's texels are twice as many on ground only the world's own measurements cover.
    private const int FineLevel = 9;
    private const double FineSpacing = 200;

    // The grid ponds are looked for on, 38 metres between its texels; a pond is water that ends within the margin.
    private const int PondLevel = 11;
    private const int PondMargin = 32;
    private const int PondSpread = 5;

    private const int Interior = ReliefTile.Interior;
    private const int Border = 2;
    private const int Side = Interior + 2 * Border;

    // Share of a texel the land is widened by, so that no bearing slips through a narrow spit.
    private const double Widening = 0.3;

    // Texels inland that take the value of the water beside them.
    private const int Spread = 2;

    private const int Kept = 8192;

    private readonly ConcurrentDictionary<ulong, Lazy<byte[]>> _tiles = new();

    public float At(double3 direction, double spacing) {

        var fine = spacing < FineSpacing;
        var shelter = Read(direction, fine ? FineLevel : FineLevel - 1);

        return fine && shelter < 1 ? Math.Max(shelter, Read(direction, PondLevel)) : shelter;

    }

    private float Read(double3 direction, int level) {

        var face = CubeSphere.Face(direction, out var u, out var v);
        var cells = 1 << level;
        var node = new TerrainNode(face, level, Math.Clamp((int)((u + 1) * 0.5 * cells), 0, cells - 1), Math.Clamp((int)((v + 1) * 0.5 * cells), 0, cells - 1));
        var tile = Tile(node);
        var x = (u - node.U0) / node.Size * Interior + Border - 0.5;
        var y = (v - node.V0) / node.Size * Interior + Border - 0.5;
        var i = (int)y * Side + (int)x;
        var tx = (float)(x - (int)x);
        var ty = (float)(y - (int)y);

        return float.Lerp(float.Lerp(tile[i], tile[i + 1], tx), float.Lerp(tile[i + Side], tile[i + Side + 1], tx), ty) / 255;

    }

    private byte[] Tile(TerrainNode node) {

        if (_tiles.TryGetValue(node.Key, out var held)) {

            return held.Value;

        }

        return Add(node);

    }

    private byte[] Add(TerrainNode node) {

        if (_tiles.Count >= Kept) {

            _tiles.Clear();

        }

        return _tiles.GetOrAdd(node.Key, _ => new Lazy<byte[]>(() => node.Level == PondLevel ? Ponds(node) : Build(node))).Value;

    }

    private byte[] Build(TerrainNode node) {

        var texel = relief.Spacing(node.Level);
        var margin = (int)Math.Ceiling(Reach / texel) + Spread + Border;
        var shores = Shores(node, margin, texel);
        var wet = Array.ConvertAll(shores, s => s < 0);
        var open = Openness(wet, Array.ConvertAll(shores, s => s < -Widening * texel), Interior + 2 * margin, Reach / texel);

        SpreadOntoLand(open, wet, Interior + 2 * margin, Spread);

        return Cut(open, margin, o => Noise.SmoothStep(Open, Closed, o));

    }

    // Waters too small for the bearings' grid: those that end within the tile's margin.
    private byte[] Ponds(TerrainNode node) {

        var wide = Interior + 2 * PondMargin;
        var wet = Array.ConvertAll(Shores(node, PondMargin, relief.Spacing(node.Level)), s => s < 0);
        var open = new float[wet.Length];
        var edge = new Stack<int>();

        void Reach(int i) {

            if (wet[i] && open[i] == 0) {

                open[i] = 1;
                edge.Push(i);

            }

        }

        for (var k = 0; k < wide; k++) {

            Reach(k);
            Reach(wet.Length - 1 - k);
            Reach(k * wide);
            Reach(k * wide + wide - 1);

        }

        while (edge.TryPop(out var i)) {

            if (i % wide > 0) {

                Reach(i - 1);

            }

            if (i % wide < wide - 1) {

                Reach(i + 1);

            }

            if (i >= wide) {

                Reach(i - wide);

            }

            if (i < wet.Length - wide) {

                Reach(i + wide);

            }

        }

        SpreadOntoLand(open, wet, wide, PondSpread);

        return Cut(open, PondMargin, o => 1 - o);

    }

    // Metres to the nearest shore over a tile and its margin, negative over the sea. Lakes count as land.
    private double[] Shores(in TerrainNode node, int margin, double texel) {

        var wide = Interior + 2 * margin;
        var shores = new double[wide * wide];

        for (var i = 0; i < shores.Length; i++) {

            var direction = CubeSphere.Direction(node.Face, node.U0 + (i % wide - margin + 0.5) * node.Size / Interior, node.V0 + (i / wide - margin + 0.5) * node.Size / Interior);

            relief.Sample(direction, texel, false, out var point);
            shores[i] = point.Sea >= 0.5 ? point.Shore : Math.Abs(point.Shore);

        }

        return shores;

    }

    private static byte[] Cut(float[] open, int margin, Func<double, double> shelter) {

        var wide = Interior + 2 * margin;
        var tile = new byte[Side * Side];

        for (var i = 0; i < tile.Length; i++) {

            tile[i] = (byte)Math.Round(255 * shelter(open[(i / Side + margin - Border) * wide + i % Side + margin - Border]));

        }

        return tile;

    }

    // Share of bearings along which water runs on for reach texels, past the grid's edge as well. Each texel adds a step to what the next along the bearing has; water that is not clear is told how open it lies, but lets no bearing through.
    public static float[] Openness(bool[] wet, bool[] clear, int side, double reach) {

        var open = new float[wet.Length];
        var run = new float[side];
        var next = new float[side];

        for (var b = 0; b < Bearings; b++) {

            var (dy, dx) = Math.SinCos(Math.Tau * (b + 0.5) / Bearings);
            var level = Math.Abs(dx) >= Math.Abs(dy);
            var ahead = level ? dx : dy;
            var lean = (level ? dy : dx) / Math.Abs(ahead);
            var step = (float)Math.Sqrt(1 + lean * lean);
            var shift = (int)Math.Floor(lean);
            var share = (float)(lean - shift);

            Array.Fill(next, (float)reach);

            for (var n = 0; n < side; n++) {

                var row = ahead > 0 ? side - 1 - n : n;

                for (var m = 0; m < side; m++) {

                    var i = level ? m * side + row : row * side + m;

                    if (!wet[i]) {

                        run[m] = 0;

                        continue;

                    }

                    var from = next[Math.Clamp(m + shift, 0, side - 1)];
                    var to = next[Math.Clamp(m + shift + 1, 0, side - 1)];

                    run[m] = Math.Min(float.Lerp(from, to, share) + step, (float)reach);
                    open[i] += (float)Noise.SmoothStep(0.5 * reach, reach, run[m]) / Bearings;
                    run[m] = clear[i] ? run[m] : 0;

                }

                (run, next) = (next, run);

            }

        }

        return open;

    }

    // Each step inland takes the mean of what the last one reached, so the two sides of a spit keep their own waters' values.
    private static void SpreadOntoLand(float[] open, bool[] wet, int side, int steps) {

        for (var pass = 0; pass < steps; pass++) {

            var known = (bool[])wet.Clone();

            for (var i = side + 1; i < wet.Length - side - 1; i++) {

                if (known[i]) {

                    continue;

                }

                var sum = 0f;
                var count = 0;

                for (var k = 0; k < 9; k++) {

                    var at = i + (k / 3 - 1) * side + k % 3 - 1;

                    if (known[at]) {

                        sum += open[at];
                        count++;

                    }

                }

                if (count > 0) {

                    open[i] = sum / count;
                    wet[i] = true;

                }

            }

        }

    }

}
