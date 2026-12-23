using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Rendering;

namespace FullThrust.Assets;

public enum TextureEncoding {

    Bc7,
    Bc7Srgb,

    // Normal maps: x and y alone, z following from them.
    Bc5,

}

// A block-compressed texture with its mip chain, whose texels stay on disk until they are uploaded.
public sealed class CookedTexture {

    private const string Folder = "textures/";

    private byte[]? _levels;

    // Follows from the source image and the encoding, so models that share an image share its copy.
    public required string Key { get; init; }

    public required string Name { get; init; }

    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int MipLevels { get; init; }

    public required TextureEncoding Encoding { get; init; }

    // Linear mean colour, weighted by alpha.
    public required float3 Mean { get; init; }

    public bool Available => _levels is not null || DerivedCache.Contains(Folder + "image", Key);

    // Every level in turn, largest first.
    public byte[] Load() => _levels ?? DerivedCache.Read(Folder + "image", Key) ?? throw new InvalidDataException($"Cached texture {Key} ({Name}) is gone; delete the cache folder and start again.");

    public void Store(byte[] levels) {

        DerivedCache.Write(Folder + "image", Key, levels);

        _levels = Available ? null : levels;

    }

}

public static class TextureCooker {

    // Part of every key: raise it when the output changes for the same input.
    private const string Version = "1";

    private const int LinearSteps = 4096;

    private static readonly float[] ToLinear = BuildToLinear();
    private static readonly byte[] ToSrgb = BuildToSrgb();

    public static CookedTexture Cook(TextureData texture, bool normalMap) {

        var encoding = normalMap ? TextureEncoding.Bc5 : texture.Srgb ? TextureEncoding.Bc7Srgb : TextureEncoding.Bc7;
        var source = texture.Png ?? texture.Jpeg ?? texture.Pixels;

        var cooked = new CookedTexture {

            Key = DerivedCache.Key(Version, encoding.ToString(), $"{texture.Width}x{texture.Height}", DerivedCache.Key(source)),
            Name = texture.Name,

            Width = texture.Width,
            Height = texture.Height,
            MipLevels = 1 + (int)Math.Log2(Math.Max(texture.Width, texture.Height)),

            Encoding = encoding,
            Mean = MeanColor(texture),

        };

        if (!cooked.Available) {

            cooked.Store(Encode(texture, encoding, cooked.MipLevels));

        }

        return cooked;

    }

    private static byte[] Encode(TextureData texture, TextureEncoding encoding, int mipLevels) {

        var total = 0;

        for (var level = 0; level < mipLevels; level++) {

            total += BlockCompression.Bytes(Math.Max(1, texture.Width >> level), Math.Max(1, texture.Height >> level), BlockCompression.Bc7BlockBytes);

        }

        var output = new byte[total];
        var offset = 0;

        var pixels = texture.Pixels;
        var width = texture.Width;
        var height = texture.Height;

        for (var level = 0; level < mipLevels; level++) {

            if (encoding == TextureEncoding.Bc5) {

                BlockCompression.EncodeBc5(pixels, width, height, output, offset);

            } else {

                BlockCompression.EncodeBc7(pixels, width, height, output, offset);

            }

            offset += BlockCompression.Bytes(width, height, BlockCompression.Bc7BlockBytes);

            if (level + 1 < mipLevels) {

                pixels = Halve(pixels, width, height, texture.Srgb);
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);

            }

        }

        return output;

    }

    private static byte[] Halve(byte[] rgba, int width, int height, bool srgb) {

        var halfWidth = Math.Max(1, width / 2);
        var halfHeight = Math.Max(1, height / 2);
        var result = new byte[halfWidth * halfHeight * 4];

        Parallel.For(0, halfHeight, y => {

            var top = Math.Min(2 * y, height - 1) * width;
            var bottom = Math.Min(2 * y + 1, height - 1) * width;

            for (var x = 0; x < halfWidth; x++) {

                var left = Math.Min(2 * x, width - 1);
                var right = Math.Min(2 * x + 1, width - 1);

                var a = (top + left) * 4;
                var b = (top + right) * 4;
                var c = (bottom + left) * 4;
                var d = (bottom + right) * 4;
                var o = (y * halfWidth + x) * 4;

                for (var channel = 0; channel < 4; channel++) {

                    if (srgb && channel < 3) {

                        var linear = ToLinear[rgba[a + channel]] + ToLinear[rgba[b + channel]] + ToLinear[rgba[c + channel]] + ToLinear[rgba[d + channel]];

                        result[o + channel] = ToSrgb[(int)(linear * (LinearSteps / 4f) + 0.5f)];

                    } else {

                        result[o + channel] = (byte)((rgba[a + channel] + rgba[b + channel] + rgba[c + channel] + rgba[d + channel] + 2) / 4);

                    }

                }

            }

        });

        return result;

    }

    private static float3 MeanColor(TextureData texture) {

        var sum = float3.Zero;
        var weight = 0f;

        var pixels = MemoryMarshal.Cast<byte, byte4>(texture.Pixels.AsSpan());

        // A sparse sample is plenty for an average.
        for (var i = 0; i < pixels.Length; i += 37) {

            var pixel = pixels[i];
            var alpha = pixel.W / 255f;
            var color = texture.Srgb ? new float3(ToLinear[pixel.X], ToLinear[pixel.Y], ToLinear[pixel.Z]) : new float3(pixel.X, pixel.Y, pixel.Z) / 255f;

            sum += color * alpha;
            weight += alpha;

        }

        return weight > 0 ? sum / weight : float3.One;

    }

    private static float[] BuildToLinear() {

        var table = new float[256];

        for (var i = 0; i < table.Length; i++) {

            var c = i / 255f;

            table[i] = c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

        }

        return table;

    }

    private static byte[] BuildToSrgb() {

        var table = new byte[LinearSteps + 1];

        for (var i = 0; i < table.Length; i++) {

            var c = i / (float)LinearSteps;
            var s = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

            table[i] = (byte)MathF.Round(s * 255);

        }

        return table;

    }

}
