using System.Runtime.InteropServices;
using Brutal.Numerics;
using FullThrust.Core.Terrain;

namespace FullThrust.LandmassTool;

// The Moon from NASA's measurements, as tools/fetch-moon.sh lays them out in external/moon.
public static class MoonBuilder {

    private const double Radius = 1_737_400;
    private const double Degree = Math.PI / 180;

    private const int HeightFace = 2048;
    private const int MareFace = 512;
    private const int ColorFace = 4096;

    // Texels past a face's stored border that sharpening needs so it ends the same on both faces of an edge.
    private const int Margin = 16;

    // Height in metres and linear colour, both on a global grid from 180 degrees west.
    private sealed record Raster(int Width, int Height, float[] Values) {

        public float Bilinear(double latitude, double longitude) {

            var x = (longitude / Math.Tau + 0.5) * Width - 0.5;
            var y = (0.5 - latitude / Math.PI) * Height - 0.5;
            var ix = (int)Math.Floor(x);
            var iy = (int)Math.Floor(y);
            var fx = (float)(x - ix);
            var fy = (float)(y - iy);
            var x0 = (ix + Width) % Width;
            var x1 = (ix + 1 + Width) % Width;
            var r0 = Math.Clamp(iy, 0, Height - 1) * Width;
            var r1 = Math.Clamp(iy + 1, 0, Height - 1) * Width;

            return (Values[r0 + x0] * (1 - fx) + Values[r0 + x1] * fx) * (1 - fy) + (Values[r1 + x0] * (1 - fx) + Values[r1 + x1] * fx) * fy;

        }

    }

    public static void Build(string sources, string output, string textures) {

        Console.WriteLine("Heights");

        var heights = Heights(Path.Combine(sources, "ldem_64_uint.tif"));
        var height = Sharpened(heights, HeightFace);

        Console.WriteLine("Colour");

        var colors = Colors(Path.Combine(sources, "lroc_color_poles_16k.tif"));
        var mare = CubeGrid.Build(MareFace, d => Darkness(Blurred(colors[1], d, 5_000)));

        var landmass = new Landmass((LandmassChannel.Height, height), (LandmassChannel.Mare, mare));

        using (var file = File.Create(Path.Combine(output, "moon.landmass"))) {

            landmass.Write(file, 0.5f, 1f / 128);

        }

        Console.WriteLine($"moon.landmass: heights {landmass.MinHeight:F0} to {landmass.MaxHeight:F0} m");

        Directory.CreateDirectory(textures);
        Parallel.For(0, 6, new ParallelOptions { MaxDegreeOfParallelism = 3 }, face => File.WriteAllBytes(Path.Combine(textures, $"albedo-{face}.jpg"), JpegEncoder.Encode(Face(colors, face), ColorFace, ColorFace, 88)));

        Console.WriteLine("Landing site");

        var region = Region(sources);
        var site = Site(Path.Combine(sources, "NAC_DTM_APOLLO11.TIF"), region);

        foreach (var (patch, name, scale) in new[] { (region, "moon-tranquility.patch", 0.25f), (site, "moon-apollo-11.patch", 0.05f) }) {

            using var file = File.Create(Path.Combine(output, name));

            patch.Write(file, scale);
            Console.WriteLine($"{name}: {patch.Width} x {patch.Height} at {patch.Spacing} m, heights {patch.MinHeight:F0} to {patch.MaxHeight:F0} m, {file.Length / 1024} KiB");

        }

    }

    // Half metres above 10 km below the reference sphere.
    private static Raster Heights(string path) {

        using var tiff = new GeoTiff(path);
        var offset = tiff.ContiguousOffset();
        var raw = new ushort[tiff.Width * tiff.Height];

        using var file = File.OpenRead(path);

        file.Position = offset >= 0 ? offset : throw new InvalidDataException($"{path} is not stored in one piece.");

        for (var y = 0; y < tiff.Height; y++) {

            file.ReadExactly(MemoryMarshal.AsBytes(raw.AsSpan(y * tiff.Width, tiff.Width)));

        }

        var values = new float[raw.Length];

        for (var i = 0; i < raw.Length; i++) {

            values[i] = raw[i] * 0.5f - 10_000;

        }

        return new Raster(tiff.Width, tiff.Height, values);

    }

    private static Raster[] Colors(string path) {

        int width, height, rows;

        using (var tiff = new GeoTiff(path)) {

            (width, height, rows) = (tiff.Width, tiff.Height, tiff.BlockHeight);

        }

        var bands = Enumerable.Range(0, 3).Select(_ => new Raster(width, height, new float[width * height])).ToArray();

        Parallel.For(0, (height + rows - 1) / rows, new ParallelOptions { MaxDegreeOfParallelism = 6 }, strip => {

            using var tiff = new GeoTiff(path, 1);

            for (var y = strip * rows; y < Math.Min((strip + 1) * rows, height); y++) {

                for (var x = 0; x < width; x++) {

                    for (var band = 0; band < 3; band++) {

                        bands[band].Values[y * width + x] = Linear(tiff.Pixel(x, y, band) / 255);

                    }

                }

            }

        });

        return bands;

    }

    // Cube face heights whose cubic B-spline runs through the data rather than smoothing it further.
    private static CubeGrid Sharpened(Raster heights, int faceSize) {

        var side = faceSize + 2 * CubeGrid.Border;
        var wide = side + 2 * Margin;
        var texels = new float[CubeGrid.Count(faceSize)];
        var sigma = 0.4 * Radius * Math.PI / 2 / faceSize;

        for (var face = 0; face < 6; face++) {

            var target = new float[wide * wide];

            Parallel.For(0, wide, y => {

                for (var x = 0; x < wide; x++) {

                    target[y * wide + x] = (float)Blurred(heights, CubeSphere.Direction(face, CubeGrid.Coordinate(faceSize, x - Margin), CubeGrid.Coordinate(faceSize, y - Margin)), sigma);

                }

            });

            var sharp = (float[])target.Clone();

            for (var pass = 0; pass < 4; pass++) {

                var smooth = Spline(sharp, wide);

                Parallel.For(0, sharp.Length, i => sharp[i] += target[i] - smooth[i]);

            }

            for (var y = 0; y < side; y++) {

                sharp.AsSpan((y + Margin) * wide + Margin, side).CopyTo(texels.AsSpan((face * side + y) * side));

            }

        }

        return new CubeGrid(faceSize, texels);

    }

    // A cubic B-spline's value at its own texels.
    private static float[] Spline(float[] values, int side) {

        var across = new float[values.Length];
        var result = new float[values.Length];

        Parallel.For(0, side, y => {

            for (var x = 0; x < side; x++) {

                var i = y * side + x;

                across[i] = (values[y * side + Math.Max(x - 1, 0)] + 4 * values[i] + values[y * side + Math.Min(x + 1, side - 1)]) / 6;

            }

        });

        Parallel.For(0, side, y => {

            for (var x = 0; x < side; x++) {

                result[y * side + x] = (across[Math.Max(y - 1, 0) * side + x] + 4 * across[y * side + x] + across[Math.Min(y + 1, side - 1) * side + x]) / 6;

            }

        });

        return result;

    }

    // A Gaussian-weighted disc of the raster around a direction, sigma metres wide.
    private static double Blurred(Raster raster, double3 direction, double sigma) {

        const int Taps = 24;

        var east = double3.Cross(double3.UnitY, direction);

        east = east.LengthSquared() < 1e-12 ? double3.UnitX : double3.Normalize(east);

        var north = double3.Cross(direction, east);
        var sum = 0.0;
        var total = 0.0;

        for (var k = 0; k < Taps; k++) {

            var r = 2.2 * Math.Sqrt((k + 0.5) / Taps);
            var angle = k * 2.399963;
            var weight = Math.Exp(-r * r / 2);
            var d = double3.Normalize(direction + (east * Math.Cos(angle) + north * Math.Sin(angle)) * (r * sigma / Radius));

            sum += weight * raster.Bilinear(Math.Asin(Math.Clamp(d.Y, -1, 1)), Math.Atan2(-d.Z, d.X));
            total += weight;

        }

        return sum / total;

    }

    private static double Darkness(double green) => 1 - Noise.SmoothStep(0.115, 0.185, green);

    private static byte[] Face(Raster[] colors, int face) {

        var rgb = new byte[ColorFace * ColorFace * 3];
        var spacing = Math.PI / 2 / ColorFace;

        Parallel.For(0, ColorFace, y => {

            for (var x = 0; x < ColorFace; x++) {

                var d = CubeSphere.Direction(face, -1 + (x + 0.5) * 2 / ColorFace, -1 + (y + 0.5) * 2 / ColorFace);
                var latitude = Math.Asin(Math.Clamp(d.Y, -1, 1));
                var longitude = Math.Atan2(-d.Z, d.X);

                // Meridians crowd towards the poles, where a texel spans many of the map's.
                var across = spacing / Math.Max(Math.Cos(latitude), 1e-3);
                var taps = Math.Clamp((int)Math.Round(across / spacing), 1, 256);

                for (var band = 0; band < 3; band++) {

                    var sum = 0f;

                    for (var k = 0; k < taps; k++) {

                        sum += colors[band].Bilinear(latitude, Math.IEEERemainder(longitude + ((k + 0.5) / taps - 0.5) * across, Math.Tau));

                    }

                    rgb[(y * ColorFace + x) * 3 + band] = (byte)Math.Round(255 * Encoded(sum / taps));

                }

            }

        });

        return rgb;

    }

    // SLDEM2015 at 512 samples a degree, kilometres, from the rows of two tiles either side of the equator.
    private static TerrainPatch Region(string sources) {

        const int Columns = 23040;
        const int Size = 1600;
        const double North = 2.5;

        var rows = MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(Path.Combine(sources, "sldem-north.f32")).Concat(File.ReadAllBytes(Path.Combine(sources, "sldem-south.f32"))).ToArray()).ToArray();

        return Patch(0.674, 23.473, 60, Size, Size, (latitude, longitude) => {

            var x = longitude * 512 - 0.5;
            var y = (North - latitude) * 512 - 0.5;

            return 1000 * Bilinear(rows, Columns, x, y);

        });

    }

    // The stereo model at two metres, averaged to four and settled onto the wider ground's level.
    private static TerrainPatch Site(string path, TerrainPatch region) {

        const double Middle = 23.4424;

        using var tiff = new GeoTiff(path);
        var values = new float[tiff.Width * tiff.Height];

        for (var y = 0; y < tiff.Height; y++) {

            for (var x = 0; x < tiff.Width; x++) {

                var height = tiff.Pixel(x, y);

                values[y * tiff.Width + x] = height > -10_000 ? height : float.NaN;

            }

        }

        // Its map stretches longitudes by the cosine of one degree and counts them from the far side.
        var stretch = Radius * Math.Cos(Degree);

        float Read(double latitude, double longitude) {

            var x = ((longitude - 180) * Degree * stretch - tiff.West) / tiff.PixelWidth - 0.5;
            var y = (tiff.North - latitude * Degree * Radius) / tiff.PixelHeight - 0.5;
            var sum = 0f;
            var count = 0;

            // The model has pinholes, which their neighbours cover.
            for (var k = 0; k < 9; k++) {

                var tap = Bilinear(values, tiff.Width, x + (k % 3 - 1) * 1.2, y + (k / 3 - 1) * 1.2);

                if (float.IsNaN(tap)) {

                    continue;

                }

                sum += tap;
                count++;

            }

            return sum / count;

        }

        var raw = Patch(0.674, Middle, 4, 1014, 2000, Read);

        var gaps = raw.Texels.Count(float.IsNaN);

        if (gaps > 0) {

            throw new InvalidDataException($"{path} has {gaps} gaps inside the landing site, the first at {Array.FindIndex(raw.Texels, float.IsNaN)}.");

        }

        var differences = new List<double>();

        for (var i = 0; i < raw.Texels.Length; i += 997) {

            var x = (i % raw.Width - raw.Width / 2.0 + 0.5) * raw.Spacing;
            var y = (raw.Height / 2.0 - i / raw.Width - 0.5) * raw.Spacing;
            var point = double3.Normalize(raw.Up * Radius + raw.East * x + raw.North * y) * Radius;

            differences.Add(region.Sample(point, out _) - raw.Texels[i]);

        }

        differences.Sort();

        var shift = (float)differences[differences.Count / 2];

        Console.WriteLine($"Site raised {shift:F1} m, spread {differences[differences.Count / 10] - shift:F1} to {differences[differences.Count * 9 / 10] - shift:F1} m");

        return new TerrainPatch(raw.Latitude, raw.Longitude, raw.Spacing, raw.Width, raw.Height, raw.Texels.Select(t => t + shift).ToArray());

    }

    private static TerrainPatch Patch(double latitude, double longitude, double spacing, int width, int height, Func<double, double, float> read) {

        var empty = new TerrainPatch(latitude * Degree, longitude * Degree, spacing, width, height, new float[width * height]);
        var texels = new float[width * height];

        Parallel.For(0, height, row => {

            for (var column = 0; column < width; column++) {

                var x = (column - width / 2.0 + 0.5) * spacing / Radius;
                var y = (height / 2.0 - row - 0.5) * spacing / Radius;
                var d = empty.Up * Math.Sqrt(1 - x * x - y * y) + empty.East * x + empty.North * y;

                texels[row * width + column] = read(Math.Asin(d.Y) / Degree, Math.Atan2(-d.Z, d.X) / Degree);

            }

        });

        return new TerrainPatch(latitude * Degree, longitude * Degree, spacing, width, height, texels);

    }

    private static float Bilinear(float[] values, int width, double x, double y) {

        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        var fx = (float)(x - ix);
        var fy = (float)(y - iy);
        var i = iy * width + ix;

        return (values[i] * (1 - fx) + values[i + 1] * fx) * (1 - fy) + (values[i + width] * (1 - fx) + values[i + width + 1] * fx) * fy;

    }

    private static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    private static float Encoded(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

}
