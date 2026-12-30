using System.Runtime.InteropServices;
using Brutal.Numerics;
using Brutal.StbApi;
using FullThrust.Assets;
using FullThrust.Core.Rendering;

namespace FullThrust.Game.Terrain;

// A texture set's averages: linear albedo, height and roughness as stored, floor applied.
public readonly record struct TextureSetMean(float3 Color, float Height, float Roughness);

// Terrain texture sets as two BC3 arrays with full mip chains, level by level with every layer in turn: albedo with height, and the packed surface maps.
public sealed class TerrainTextureSets {

    // Part of the cache key: raise it when the output changes for the same images.
    private const string Version = "2";

    // Normal y rides in green, the only six-bit channel; roughness and occlusion share the leftover precision.
    private static readonly float3 SurfaceWeights = new(0.2f, 1f, 0.2f);

    private static readonly string[] Resolutions = ["2k", "1k"];

    private TerrainTextureSets(byte[] albedo, byte[] surface, int size, int mipLevels) {

        Albedo = albedo;
        Surface = surface;
        Size = size;
        MipLevels = mipLevels;

    }

    public byte[] Albedo { get; }

    public byte[] Surface { get; }

    public int Size { get; }

    public int MipLevels { get; }

    // Sets smaller than the largest are resampled up to it; means gets each set's averages. Flattened sets lose their broad variation, which a macro set supplies; a set with a roughness floor has its map lifted to start there.
    public static TerrainTextureSets Load(string root, IReadOnlyList<string> ids, IReadOnlySet<string> flatten, IReadOnlyDictionary<string, float> roughnessFloors, TextureSetMean[] means) {

        var sources = ids.Select(id => string.Join('\n', [

            $"{id} {flatten.Contains(id)} {roughnessFloors.GetValueOrDefault(id)}",
            .. Directory.GetFiles(Path.Combine(root, id)).Order(StringComparer.Ordinal).Select(DerivedCache.Stamp),

        ]));

        var key = DerivedCache.Key([Version, .. sources]);

        if (DerivedCache.Read("terrain/means", key) is { } cached && DerivedCache.Read("terrain/albedo", key) is { } albedo && DerivedCache.Read("terrain/surface", key) is { } surface) {

            MemoryMarshal.Cast<byte, TextureSetMean>(cached).CopyTo(means);

            var size = LargestSize(root, ids);

            return new TerrainTextureSets(albedo, surface, size, 1 + (int)Math.Log2(size));

        }

        var sets = Build(root, ids, flatten, roughnessFloors, means);

        DerivedCache.Write("terrain/means", key, MemoryMarshal.AsBytes(means.AsSpan()));
        DerivedCache.Write("terrain/albedo", key, sets.Albedo);
        DerivedCache.Write("terrain/surface", key, sets.Surface);

        return sets;

    }

    private static int LargestSize(string root, IReadOnlyList<string> ids) => ids.Max(id => Resolution(Path.Combine(root, id), id));

    private static TerrainTextureSets Build(string root, IReadOnlyList<string> ids, IReadOnlySet<string> flatten, IReadOnlyDictionary<string, float> roughnessFloors, TextureSetMean[] means) {

        var size = LargestSize(root, ids);

        var mipLevels = 1 + (int)Math.Log2(size);
        var levelOffsets = new long[mipLevels];
        var total = 0L;

        for (var level = 0; level < mipLevels; level++) {

            levelOffsets[level] = total;
            total += (long)BlockCompression.Bytes(Math.Max(1, size >> level), Math.Max(1, size >> level), BlockCompression.Bc3BlockBytes) * ids.Count;

        }

        var albedo = new byte[total];
        var surface = new byte[total];

        // A few sets at a time: each holds several full-size images while it is built.
        Parallel.For(0, ids.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, layer => {

            var id = ids[layer];
            var folder = Path.Combine(root, id);
            var albedoLevel = new byte[size * size * 4];
            var surfaceLevel = new byte[size * size * 4];

            using (var diffuse = Load(folder, id, "diff"))
            using (var height = Load(folder, id, "disp"))
            using (var normal = Load(folder, id, "nor_gl"))
            using (var arm = Load(folder, id, "arm")) {

                var d = Resample(diffuse, size);
                var h = Resample(height, size);

                if (flatten.Contains(id)) {

                    Flatten(d, h, size);

                }

                var n = Resample(normal, size);
                var a = Resample(arm, size);

                // ambientCG keeps occlusion in a map of its own, which this packs in with the roughness.
                if (Directory.GetFiles(folder, "*_AmbientOcclusion.jpg") is [_, ..]) {

                    using var occlusion = Load(folder, id, "AmbientOcclusion");

                    var o = Resample(occlusion, size);

                    for (var i = 0; i < a.Length; i += 4) {

                        a[i] = o[i];

                    }

                }

                var sum = double3.Zero;
                var heights = 0.0;
                var roughness = 0.0;
                var floor = roughnessFloors.GetValueOrDefault(id);

                for (var i = 0; i < size * size; i++) {

                    var o = i * 4;

                    albedoLevel[o] = d[o];
                    albedoLevel[o + 1] = d[o + 1];
                    albedoLevel[o + 2] = d[o + 2];
                    albedoLevel[o + 3] = h[o];

                    surfaceLevel[o] = (byte)Math.Round(255 * floor + a[o + 1] * (1 - floor));
                    // OpenGL maps point green up the image, and v runs down it.
                    surfaceLevel[o + 1] = (byte)(255 - n[o + 1]);
                    surfaceLevel[o + 2] = a[o];
                    surfaceLevel[o + 3] = n[o];

                    sum += new double3(SrgbToLinear(d[o]), SrgbToLinear(d[o + 1]), SrgbToLinear(d[o + 2]));
                    heights += h[o] / 255.0;
                    roughness += surfaceLevel[o] / 255.0;

                }

                var count = (double)size * size;
                var mean = sum / count;

                means[layer] = new TextureSetMean(new float3((float)mean.X, (float)mean.Y, (float)mean.Z), (float)(heights / count), (float)(roughness / count));

            }

            for (var level = 0; level < mipLevels; level++) {

                var extent = Math.Max(1, size >> level);
                var offset = levelOffsets[level] + (long)layer * BlockCompression.Bytes(extent, extent, BlockCompression.Bc3BlockBytes);

                BlockCompression.EncodeBc3(albedoLevel, extent, extent, BlockCompression.Luminance, albedo, (int)offset);
                BlockCompression.EncodeBc3(surfaceLevel, extent, extent, SurfaceWeights, surface, (int)offset);

                if (extent > 1) {

                    albedoLevel = Halve(albedoLevel, extent);
                    surfaceLevel = Halve(surfaceLevel, extent);

                }

            }

        });

        return new TerrainTextureSets(albedo, surface, size, mipLevels);

    }

    private static int Resolution(string folder, string id) {

        foreach (var resolution in Resolutions) {

            if (File.Exists(Path.Combine(folder, $"{id}_diff_{resolution}.jpg")) || File.Exists(Path.Combine(folder, $"{id}_{resolution.ToUpperInvariant()}-JPG_Color.jpg"))) {

                return resolution == "2k" ? 2048 : 1024;

            }

        }

        throw new FileNotFoundException($"Missing terrain texture set '{id}' in '{folder}'.");

    }

    // Poly Haven's names, or else ambientCG's.
    private static StbImage8 Load(string folder, string id, string map) {

        var other = map switch { "diff" => "Color", "disp" => "Displacement", "nor_gl" => "NormalGL", "arm" => "Roughness", _ => map };

        foreach (var resolution in Resolutions) {

            foreach (var name in (ReadOnlySpan<string>)[$"{id}_{map}_{resolution}.jpg", $"{id}_{resolution.ToUpperInvariant()}-JPG_{other}.jpg"]) {

                var path = Path.Combine(folder, name);

                if (File.Exists(path)) {

                    return Stb.Load(path, 4);

                }

            }

        }

        throw new FileNotFoundException($"Missing terrain texture '{id}_{map}' in '{folder}'.");

    }

    // Bilinear with wrap-around, since the sets tile.
    private static byte[] Resample(StbImage8 image, int size) {

        var source = image.AsSpan();
        var width = image.Width;
        var height = image.Height;
        var result = new byte[size * size * 4];

        if (width == size && height == size) {

            source[..result.Length].CopyTo(result);

            return result;

        }

        for (var y = 0; y < size; y++) {

            var sy = (y + 0.5f) * height / size - 0.5f;
            var y0 = (int)MathF.Floor(sy);
            var fy = sy - y0;
            var r0 = (y0 % height + height) % height * width;
            var r1 = ((y0 + 1) % height + height) % height * width;

            for (var x = 0; x < size; x++) {

                var sx = (x + 0.5f) * width / size - 0.5f;
                var x0 = (int)MathF.Floor(sx);
                var fx = sx - x0;
                var c0 = (x0 % width + width) % width;
                var c1 = ((x0 + 1) % width + width) % width;

                for (var c = 0; c < 4; c++) {

                    var top = source[(r0 + c0) * 4 + c] * (1 - fx) + source[(r0 + c1) * 4 + c] * fx;
                    var bottom = source[(r1 + c0) * 4 + c] * (1 - fx) + source[(r1 + c1) * 4 + c] * fx;

                    result[(y * size + x) * 4 + c] = (byte)MathF.Round(top * (1 - fy) + bottom * fy);

                }

            }

        }

        return result;

    }

    // A tile's own broad variation repeats with it and prints a pattern once mips blur the rest away: colour is divided by its local mean, height loses it.
    private static void Flatten(byte[] diffuse, byte[] height, int size) {

        var radius = size / 8;
        var count = size * size;
        var channels = new float[4][];
        var means = new double[4];

        for (var c = 0; c < 4; c++) {

            var values = new float[count];

            for (var i = 0; i < count; i++) {

                values[i] = c < 3 ? (float)SrgbToLinear(diffuse[i * 4 + c]) : height[i * 4] / 255f;
                means[c] += values[i];

            }

            means[c] /= count;
            channels[c] = values;

        }

        var scratch = new float[count];

        for (var c = 0; c < 4; c++) {

            var blurred = (float[])channels[c].Clone();

            // Two passes of a box filter each way approach a Gaussian.
            for (var pass = 0; pass < 2; pass++) {

                BoxBlur(blurred, scratch, size, radius, 1, size);
                BoxBlur(scratch, blurred, size, radius, size, 1);

            }

            for (var i = 0; i < count; i++) {

                var value = channels[c][i];

                if (c < 3) {

                    diffuse[i * 4 + c] = LinearToSrgb(value * (float)means[c] / Math.Max(blurred[i], 1e-4f));

                } else {

                    var flattened = (byte)Math.Clamp(MathF.Round((value - blurred[i] + (float)means[c]) * 255), 0, 255);

                    height[i * 4] = flattened;
                    height[i * 4 + 1] = flattened;
                    height[i * 4 + 2] = flattened;

                }

            }

        }

    }

    // Sliding window along rows (step 1, stride size) or columns (step size, stride 1), wrapping at the edges.
    private static void BoxBlur(float[] source, float[] target, int size, int radius, int step, int stride) {

        var width = 2 * radius + 1;

        for (var line = 0; line < size; line++) {

            var start = line * stride;
            var sum = 0.0;

            for (var k = -radius; k <= radius; k++) {

                sum += source[start + (k + size) % size * step];

            }

            for (var x = 0; x < size; x++) {

                target[start + x * step] = (float)(sum / width);
                sum += source[start + (x + radius + 1) % size * step] - source[start + (x - radius + size) % size * step];

            }

        }

    }

    private static byte LinearToSrgb(float value) {

        var c = Math.Clamp(value, 0, 1);
        var s = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

        return (byte)MathF.Round(s * 255);

    }

    private static byte[] Halve(byte[] rgba, int extent) {

        var half = extent / 2;
        var result = new byte[half * half * 4];

        for (var y = 0; y < half; y++) {

            for (var x = 0; x < half; x++) {

                for (var c = 0; c < 4; c++) {

                    var i = (2 * y * extent + 2 * x) * 4 + c;
                    var sum = rgba[i] + rgba[i + 4] + rgba[i + extent * 4] + rgba[i + extent * 4 + 4];

                    result[(y * half + x) * 4 + c] = (byte)((sum + 2) / 4);

                }

            }

        }

        return result;

    }

    private static double SrgbToLinear(byte value) {

        var c = value / 255.0;

        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    }

}
