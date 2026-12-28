using System.IO.Compression;

namespace FullThrust.Core.Terrain;

// One square of measured ground on a cube face: heights, how far each texel lies from water, and what covers it.
public sealed class ReliefTile {

    public const int Interior = 128;

    // Texels past each edge, so a cubic stencil near one never leaves the tile.
    public const int Border = 3;
    public const int Side = Interior + 2 * Border;
    public const int Texels = Side * Side;

    // Steps of the stored shore distance to a texel, whose range then reaches eight texels either way.
    public const int ShoreSteps = 15;
    public const double ShoreReach = 127.0 / ShoreSteps;

    // Metres above sea level: the ground, a lake's surface under it, and the bed under the sea.
    public readonly float[] Heights = new float[Texels];

    // Signed distance to the nearest shore in texels times ShoreSteps, negative over water.
    public readonly sbyte[] Shores = new sbyte[Texels];

    public readonly byte[] Covers = new byte[Texels];

    // Linear albedo of the land round here with towns and water taken out, three to a texel, or empty.
    public byte[] Tint = [];

    public bool HasTint => Tint.Length > 0;

    public static byte[] Pack(ReliefTile tile, float step) {

        var level = tile.Heights.Min();
        var planes = new byte[Texels * 4];
        var values = new int[Texels];

        for (var i = 0; i < Texels; i++) {

            values[i] = (int)Math.Clamp(Math.Round((tile.Heights[i] - level) / step), 0, ushort.MaxValue);

            var rest = (short)(values[i] - Predict(values, i));
            var folded = (ushort)(rest << 1 ^ rest >> 15);

            planes[i] = (byte)folded;
            planes[Texels + i] = (byte)(folded >> 8);
            planes[2 * Texels + i] = (byte)(tile.Shores[i] - (i % Side == 0 ? 0 : tile.Shores[i - 1]));
            planes[3 * Texels + i] = tile.Covers[i];

        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write(level);
        writer.Write(step);
        writer.Write(tile.HasTint);

        using (var brotli = new BrotliStream(stream, new BrotliCompressionOptions { Quality = 10 }, true)) {

            brotli.Write(planes);

            if (tile.HasTint) {

                var deltas = new byte[Texels * 3];

                for (var i = 0; i < Texels; i++) {

                    for (var c = 0; c < 3; c++) {

                        deltas[c * Texels + i] = (byte)(tile.Tint[i * 3 + c] - (i % Side == 0 ? 0 : tile.Tint[(i - 1) * 3 + c]));

                    }

                }

                brotli.Write(deltas);

            }

        }

        return stream.ToArray();

    }

    // Fills this tile from a packed one; scratch keeps its size between calls.
    public void Unpack(ReadOnlySpan<byte> packed, ref byte[] scratch) {

        if (scratch is null || scratch.Length < Texels * 7) {

            scratch = new byte[Texels * 7];

        }

        var level = BitConverter.ToSingle(packed);
        var step = BitConverter.ToSingle(packed[4..]);
        var tinted = packed[8] != 0;
        var planes = scratch.AsSpan(0, Texels * (tinted ? 7 : 4));

        if (!BrotliDecoder.TryDecompress(packed[9..], planes, out var written) || written != planes.Length) {

            throw new InvalidDataException("A terrain tile is damaged.");

        }

        Span<int> above = stackalloc int[Side];
        var heights = Heights;

        for (var y = 0; y < Side; y++) {

            var left = 0;
            var corner = 0;
            var shore = (sbyte)0;

            for (var x = 0; x < Side; x++) {

                var i = y * Side + x;
                var folded = planes[i] | planes[Texels + i] << 8;
                var predicted = y == 0 ? left : x == 0 ? above[0] : Median(left, above[x], corner);
                var value = (ushort)(predicted + (folded >> 1 ^ -(folded & 1)));

                corner = above[x];
                above[x] = value;
                left = value;

                heights[i] = level + value * step;

                shore = (sbyte)(shore + (sbyte)planes[2 * Texels + i]);
                Shores[i] = shore;

            }

        }

        planes.Slice(3 * Texels, Texels).CopyTo(Covers);

        if (!tinted) {

            Tint = [];
            return;

        }

        if (Tint.Length == 0) {

            Tint = new byte[Texels * 3];

        }

        for (var c = 0; c < 3; c++) {

            var plane = planes.Slice((4 + c) * Texels, Texels);
            var value = (byte)0;

            for (var i = 0; i < Texels; i++) {

                value = (byte)((i % Side == 0 ? 0 : value) + plane[i]);
                Tint[i * 3 + c] = value;

            }

        }

    }

    private static int Predict(int[] values, int i) {

        var x = i % Side;

        if (i < Side) {

            return x == 0 ? 0 : values[i - 1];

        }

        return x == 0 ? values[i - Side] : Median(values[i - 1], values[i - Side], values[i - Side - 1]);

    }

    // The neighbour's value past an edge, the plane through all three on a slope.
    private static int Median(int left, int above, int corner) {

        var high = Math.Max(left, above);
        var low = Math.Min(left, above);

        return corner >= high ? low : corner <= low ? high : left + above - corner;

    }

}
