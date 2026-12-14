using Brutal.Numerics;
using Brutal.StbApi;
using FullThrust.Assets;

namespace FullThrust.ModelGen;

// Alpha for cut-out textures: merged from separate coverage maps, and bled into empty texels so mips keep the leaf colour.
public static class Coverage {

    // Sources that ship coverage apart from colour (Poly Haven's glTFs point at the JPEG diffuse alone) get it written into alpha here.
    public static TextureData Merge(TextureData color, string alphaPath) {

        using var image = Stb.Load(alphaPath, 1);

        var mask = image.AsSpan();
        var pixels = (byte[])color.Pixels.Clone();

        for (var y = 0; y < color.Height; y++) {

            var sy = Math.Min(y * image.Height / color.Height, image.Height - 1);

            for (var x = 0; x < color.Width; x++) {

                var sx = Math.Min(x * image.Width / color.Width, image.Width - 1);

                pixels[(y * color.Width + x) * 4 + 3] = mask[sy * image.Width + sx];

            }

        }

        Bleed(pixels, color.Width, color.Height, 16);

        return new TextureData { Name = color.Name, Width = color.Width, Height = color.Height, Pixels = pixels, Srgb = color.Srgb };

    }

    // Grows colour outwards for a few texels, then fills what is left with the mean, so no mip level averages towards black.
    public static void Bleed(byte[] pixels, int width, int height, int passes) {

        var filled = new bool[width * height];
        var mean = float3.Zero;
        var count = 0;

        for (var i = 0; i < filled.Length; i++) {

            filled[i] = pixels[i * 4 + 3] > 0;

            if (filled[i]) {

                mean += new float3(pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2]);
                count++;

            }

        }

        if (count == 0) {

            return;

        }

        mean /= count;

        for (var pass = 0; pass < passes; pass++) {

            var next = (bool[])filled.Clone();

            for (var y = 0; y < height; y++) {

                for (var x = 0; x < width; x++) {

                    var i = y * width + x;

                    if (filled[i]) {

                        continue;

                    }

                    var sum = float3.Zero;
                    var neighbours = 0;

                    for (var k = 0; k < 4; k++) {

                        var nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0);
                        var ny = y + (k == 2 ? 1 : k == 3 ? -1 : 0);

                        if (nx < 0 || ny < 0 || nx >= width || ny >= height || !filled[ny * width + nx]) {

                            continue;

                        }

                        var o = (ny * width + nx) * 4;

                        sum += new float3(pixels[o], pixels[o + 1], pixels[o + 2]);
                        neighbours++;

                    }

                    if (neighbours > 0) {

                        pixels[i * 4] = (byte)(sum.X / neighbours);
                        pixels[i * 4 + 1] = (byte)(sum.Y / neighbours);
                        pixels[i * 4 + 2] = (byte)(sum.Z / neighbours);
                        next[i] = true;

                    }

                }

            }

            filled = next;

        }

        for (var i = 0; i < filled.Length; i++) {

            if (!filled[i]) {

                pixels[i * 4] = (byte)mean.X;
                pixels[i * 4 + 1] = (byte)mean.Y;
                pixels[i * 4 + 2] = (byte)mean.Z;

            }

        }

    }

}
