using Brutal.Numerics;
using Brutal.StbApi;
using FullThrust.Assets;

namespace FullThrust.ModelGen.Grounds;

// Walls out of photographs: what lies between four corners in one, seen square on.
public static class PhotoWall {

    private const int Samples = 3;

    // How bright the part of a wall is that counts as its paint: windows and lettering are darker.
    private const float Paint = 0.65f;

    // Corners in pixels: upper left, upper right, lower right, lower left. The wall's paint comes out in the colour given, whatever light it was taken in.
    public static TextureData Load(string path, double[][] corners, int width, int height, float3 paint, float contrast = 1) {

        using var photo = Stb.Load(path, 4);

        var source = photo.AsSpan();
        var (columns, rows) = (photo.Width, photo.Height);
        var square = Square(corners);
        var color = new float3[width * height];

        for (var y = 0; y < height; y++) {

            for (var x = 0; x < width; x++) {

                var sum = float3.Zero;

                for (var s = 0; s < Samples * Samples; s++) {

                    var u = (x + (s % Samples + 0.5) / Samples) / width;
                    var v = (y + (s / Samples + 0.5) / Samples) / height;
                    var w = square[6] * u + square[7] * v + 1;

                    sum += Sample(source, columns, rows, (square[0] * u + square[1] * v + square[2]) / w, (square[3] * u + square[4] * v + square[5]) / w);

                }

                color[y * width + x] = sum / (Samples * Samples);

            }

        }

        var gain = paint / new float3(Level(color, c => c.X), Level(color, c => c.Y), Level(color, c => c.Z));
        var pixels = new byte[color.Length * 4];

        for (var i = 0; i < color.Length; i++) {

            var lit = paint + (color[i] * gain - paint) * contrast;

            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (Stored(lit.X), Stored(lit.Y), Stored(lit.Z), 255);

        }

        return new TextureData { Name = Path.GetFileNameWithoutExtension(path), Width = width, Height = height, Pixels = pixels, Srgb = true };

    }

    // Beside and below itself, mirrored, so that it can be laid over and over.
    public static TextureData Mirrored(TextureData texture) {

        var (width, height) = (texture.Width * 2, texture.Height * 2);
        var pixels = new byte[width * height * 4];

        for (var y = 0; y < height; y++) {

            for (var x = 0; x < width; x++) {

                var from = (Math.Min(y, height - 1 - y) * texture.Width + Math.Min(x, width - 1 - x)) * 4;

                texture.Pixels.AsSpan(from, 4).CopyTo(pixels.AsSpan((y * width + x) * 4));

            }

        }

        return new TextureData { Name = texture.Name + "_mirrored", Width = width, Height = height, Pixels = pixels, Srgb = texture.Srgb };

    }

    private static float Level(float3[] color, Func<float3, float> channel) {

        var values = color.Select(channel).Order().ToArray();

        return MathF.Max(values[(int)(values.Length * Paint)], 0.02f);

    }

    private static float3 Sample(ReadOnlySpan<byte> pixels, int columns, int rows, double x, double y) {

        var (left, top) = (Math.Clamp((int)x, 0, columns - 2), Math.Clamp((int)y, 0, rows - 2));
        var (across, down) = ((float)Math.Clamp(x - left, 0, 1), (float)Math.Clamp(y - top, 0, 1));
        var at = (top * columns + left) * 4;

        return float3.Lerp(
            float3.Lerp(Linear(pixels[at..]), Linear(pixels[(at + 4)..]), across),
            float3.Lerp(Linear(pixels[(at + columns * 4)..]), Linear(pixels[(at + columns * 4 + 4)..]), across), down);

    }

    private static float3 Linear(ReadOnlySpan<byte> pixel) => new(MathF.Pow(pixel[0] / 255f, 2.2f), MathF.Pow(pixel[1] / 255f, 2.2f), MathF.Pow(pixel[2] / 255f, 2.2f));

    private static byte Stored(float value) => (byte)MathF.Round(255 * MathF.Pow(Math.Clamp(value, 0, 1), 1 / 2.2f));

    // The projection that takes the unit square to the corners (Heckbert 1989).
    private static double[] Square(double[][] corners) {

        var (a, b, c, d) = (corners[0], corners[1], corners[2], corners[3]);
        var (dx1, dx2, dx3) = (b[0] - c[0], d[0] - c[0], a[0] - b[0] + c[0] - d[0]);
        var (dy1, dy2, dy3) = (b[1] - c[1], d[1] - c[1], a[1] - b[1] + c[1] - d[1]);
        var whole = dx1 * dy2 - dx2 * dy1;
        var g = (dx3 * dy2 - dx2 * dy3) / whole;
        var h = (dx1 * dy3 - dx3 * dy1) / whole;

        return [b[0] - a[0] + g * b[0], d[0] - a[0] + h * d[0], a[0], b[1] - a[1] + g * b[1], d[1] - a[1] + h * d[1], a[1], g, h];

    }

}
