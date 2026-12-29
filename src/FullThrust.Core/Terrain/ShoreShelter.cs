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

    private const int Interior = ReliefTile.Interior;
    private const int Border = 2;
    private const int Side = Interior + 2 * Border;

    // Share of a texel the land is widened by, so that no bearing slips through a narrow spit.
    private const double Widening = 0.3;

    // Texels inland that take the value of the water beside them.
    private const int Spread = 4;

    private const int Kept = 2048;

    private readonly ConcurrentDictionary<ulong, Lazy<byte[]>> _tiles = new();

    public float At(double3 direction, double spacing) {

        var face = CubeSphere.Face(direction, out var u, out var v);
        var level = spacing < FineSpacing ? FineLevel : FineLevel - 1;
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

        return _tiles.GetOrAdd(node.Key, _ => new Lazy<byte[]>(() => Build(node))).Value;

    }

    private byte[] Build(TerrainNode node) {

        var texel = relief.Spacing(node.Level);
        var margin = (int)Math.Ceiling(Reach / texel) + Spread + Border;
        var wide = Interior + 2 * margin;
        var wet = new bool[wide * wide];

        for (var i = 0; i < wet.Length; i++) {

            var direction = CubeSphere.Direction(node.Face, node.U0 + (i % wide - margin + 0.5) * node.Size / Interior, node.V0 + (i / wide - margin + 0.5) * node.Size / Interior);

            relief.Sample(direction, texel, false, out var point);
            wet[i] = point.Shore < -Widening * texel && point.Sea >= 0.5;

        }

        var open = Openness(wet, wide, Reach / texel);
        var tile = new byte[Side * Side];

        SpreadOntoLand(open, wet, wide);

        for (var i = 0; i < tile.Length; i++) {

            var at = (i / Side + margin - Border) * wide + i % Side + margin - Border;

            tile[i] = (byte)Math.Round(255 * Noise.SmoothStep(Open, Closed, open[at]));

        }

        return tile;

    }

    // Share of bearings along which water runs on for reach texels, past the grid's edge as well. Each texel adds a step to what the next along the bearing has.
    public static float[] Openness(bool[] wet, int side, double reach) {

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

                }

                (run, next) = (next, run);

            }

        }

        return open;

    }

    // Each step inland takes the mean of what the last one reached, so the two sides of a spit keep their own waters' values.
    private static void SpreadOntoLand(float[] open, bool[] wet, int side) {

        for (var pass = 0; pass < Spread; pass++) {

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
