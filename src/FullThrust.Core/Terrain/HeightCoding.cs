using System.IO.Compression;

namespace FullThrust.Core.Terrain;

// Lossless packing of a grid of heights in whole steps: each value less what its neighbours predict, low and high bytes apart, deflated.
public static class HeightCoding {

    public static byte[] Pack(ReadOnlySpan<float> texels, int width, float scale) {

        var values = new int[texels.Length];
        var planes = new byte[texels.Length * 2];

        for (var i = 0; i < texels.Length; i++) {

            values[i] = (int)Math.Clamp(Math.Round(texels[i] / scale), short.MinValue, short.MaxValue);

            var rest = (short)(values[i] - Predict(values, i, width));
            var folded = (ushort)(rest << 1 ^ rest >> 15);

            planes[i] = (byte)folded;
            planes[texels.Length + i] = (byte)(folded >> 8);

        }

        using var packed = new MemoryStream();

        using (var deflate = new ZLibStream(packed, CompressionLevel.SmallestSize)) {

            deflate.Write(planes);

        }

        return packed.ToArray();

    }

    public static void Unpack(byte[] packed, Span<float> texels, int width, float scale) {

        var values = new int[texels.Length];
        var planes = new byte[texels.Length * 2];

        using var inflate = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);

        inflate.ReadExactly(planes);

        for (var i = 0; i < texels.Length; i++) {

            var folded = planes[i] | planes[texels.Length + i] << 8;

            values[i] = (short)(Predict(values, i, width) + (folded >> 1 ^ -(folded & 1)));
            texels[i] = values[i] * scale;

        }

    }

    // The plane through the three neighbours already known.
    private static int Predict(int[] values, int i, int width) {

        if (i < width) {

            return i == 0 ? 0 : values[i - 1];

        }

        return i % width == 0 ? values[i - width] : values[i - 1] + values[i - width] - values[i - width - 1];

    }

}
