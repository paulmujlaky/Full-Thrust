using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.StbApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Assets;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Terrain;

// Mirrors GroundPatch in Shaders/regolith.glsl (std140).
[StructLayout(LayoutKind.Sequential)]
public struct GroundPatchUniforms {

    // xyz: the patch's body-fixed frame; w: metres over which it fades in, metres to a texel, and the largest radius of the made craters drawn over it.
    public float4 Up;
    public float4 East;
    public float4 North;

    // x, y: metres from the middle to where the patch ends; z: metres to a whole unit of its texture.
    public float4 Reach;

}

[InlineArray(GroundMaps.MaxPatches)]
public struct GroundPatchArray {

    private GroundPatchUniforms _element;

}

[StructLayout(LayoutKind.Sequential)]
public struct GroundMapUniforms {

    // x: the body's slot in TerrainMaterials; y: its patches; z: the seed of its made craters.
    public uint4 Body;

    // x: metres to a whole unit of the height map; y: metres between its texels; z: its texels along a face.
    public float4 Heights;

    public GroundPatchArray Patches;

}

// The measured heights and colour of an airless body, for shading its ground finer than the mesh: Shaders/terrain_regolith.frag.
public sealed class GroundMaps : IDisposable {

    public const int MaxPatches = 2;

    // Part of the cache key: raise it when the output changes for the same images.
    private const string Version = "1";

    private const int TintSize = 256;

    private readonly DeviceEx _device;
    private readonly GpuTexture _shade;
    private readonly GpuTexture _tint;
    private readonly GpuTexture _heights;
    private readonly GpuTexture[] _patches = new GpuTexture[MaxPatches];
    private readonly BufferEx _uniforms;
    private readonly VkSampler _sampler;
    private readonly VkDescriptorPool _pool;

    public GroundMaps(DeviceEx device, GpuUploader uploader, string folder, PlanetTerrain terrain, uint seed, double radius, int slot, float anisotropy) {

        _device = device;
        Slot = slot;

        var (shade, tint, size) = LoadColor(folder);

        _shade = new GpuTexture(uploader, "GroundShade", VkFormat.Bc4UNormBlock, BlockCompression.Bc4BlockBytes, shade, size, size, Levels(size), CubeTexture.Faces, cube: true);
        _tint = new GpuTexture(uploader, "GroundTint", VkFormat.R8G8B8A8UNorm, 4, tint, TintSize, TintSize, 1, CubeTexture.Faces, cube: true, block: 1);

        var grid = terrain.Landmass.Grid(LandmassChannel.Height);
        var whole = (float)Math.Max(Math.Abs(terrain.Landmass.MinHeight), Math.Abs(terrain.Landmass.MaxHeight));
        var faces = new float[CubeTexture.Faces][];

        // Cube map rows run down where the grid's run up.
        for (var face = 0; face < faces.Length; face++) {

            faces[face] = new float[grid.FaceSize * grid.FaceSize];

            for (var y = 0; y < grid.FaceSize; y++) {

                var row = (face * grid.Side + CubeGrid.Border + grid.FaceSize - 1 - y) * grid.Side + CubeGrid.Border;

                grid.Texels.AsSpan(row, grid.FaceSize).CopyTo(faces[face].AsSpan(y * grid.FaceSize));

            }

        }

        _heights = Heights(uploader, "GroundHeights", faces, grid.FaceSize, grid.FaceSize, 0, whole, cube: true);

        var uniforms = new GroundMapUniforms {

            Body = new uint4((uint)slot, (uint)terrain.Patches.Count, seed, 0),
            Heights = new float4(whole, (float)(radius * Math.PI / 2 / grid.FaceSize), grid.FaceSize, 0),

        };

        if (terrain.Patches.Count > MaxPatches) {

            throw new InvalidOperationException($"At most {MaxPatches} terrain patches can be drawn.");

        }

        for (var i = 0; i < MaxPatches; i++) {

            if (i >= terrain.Patches.Count) {

                _patches[i] = Heights(uploader, "GroundPatch", [new float[1]], 1, 1, 0, 1, cube: false);

                continue;

            }

            var patch = terrain.Patches[i];
            var middle = (float)((patch.MinHeight + patch.MaxHeight) / 2);
            var span = (float)Math.Max((patch.MaxHeight - patch.MinHeight) / 2, 1);

            _patches[i] = Heights(uploader, "GroundPatch", [patch.Texels], patch.Width, patch.Height, middle, span, cube: false);

            uniforms.Patches[i] = new GroundPatchUniforms {

                Up = new float4(SpaceMath.ToFloat(patch.Up), (float)patch.Blend),
                East = new float4(SpaceMath.ToFloat(patch.East), (float)patch.Spacing),
                North = new float4(SpaceMath.ToFloat(patch.North), (float)patch.Detail),
                Reach = new float4((float)(patch.Width * patch.Spacing / 2), (float)(patch.Height * patch.Spacing / 2), span, 0),

            };

        }

        _uniforms = uploader.CreateDeviceBuffer<GroundMapUniforms>("GroundMaps", [uniforms], VkBufferUsageFlags.UniformBufferBit);
        uploader.Flush();

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            AnisotropyEnable = anisotropy > 1,
            MaxAnisotropy = Math.Min(anisotropy, 8.0f),
            MaxLod = 32,

        }, null);

        SetLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.UniformBuffer, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(3, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(5, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 5 },

        ]);

        Set = Descriptors.Allocate(device, _pool, SetLayout);

        Descriptors.WriteUniformBuffer(device, Set, 0, _uniforms.VkBuffer, ByteSize.Of<GroundMapUniforms>());
        Descriptors.WriteImage(device, Set, 1, _shade.View, _sampler);
        Descriptors.WriteImage(device, Set, 2, _tint.View, _sampler);
        Descriptors.WriteImage(device, Set, 3, _heights.View, _sampler);
        Descriptors.WriteImage(device, Set, 4, _patches[0].View, _sampler);
        Descriptors.WriteImage(device, Set, 5, _patches[1].View, _sampler);

    }

    public int Slot { get; }

    public VkDescriptorSetLayout SetLayout { get; }

    public VkDescriptorSet Set { get; }

    private static int Levels(int size) => 1 + (int)Math.Log2(size);

    // Brightness at full size as the square root of its linear value, block compressed with mips, and the colour over it at a size its slow changes need.
    private static (byte[] Shade, byte[] Tint, int Size) LoadColor(string folder) {

        var paths = Enumerable.Range(0, CubeTexture.Faces).Select(f => Path.Combine(folder, $"albedo-{f}.jpg")).ToArray();

        if (Array.Find(paths, p => !File.Exists(p)) is { } missing) {

            throw new FileNotFoundException($"'{missing}' was not found. Make it again with tools/fetch-moon.sh.", missing);

        }

        var key = DerivedCache.Key([Version, .. paths.Select(DerivedCache.Stamp)]);

        if (DerivedCache.Read("ground/shade", key) is { } cached && DerivedCache.Read("ground/tint", key) is { } cachedTint) {

            // Whole mip chains hold four thirds of the first level's half byte a texel.
            return (cached, cachedTint, 1 << (int)Math.Log2(Math.Sqrt(cached.Length / 3.0)));

        }

        var shades = new byte[CubeTexture.Faces][][];
        var tint = new byte[CubeTexture.Faces * TintSize * TintSize * 4];
        var size = 0;

        Parallel.For(0, CubeTexture.Faces, new ParallelOptions { MaxDegreeOfParallelism = 3 }, face => {

            using var image = Stb.Load(paths[face], 4);

            size = image.Width;
            shades[face] = EncodeFace(image.AsSpan(), image.Width, tint.AsSpan(face * TintSize * TintSize * 4, TintSize * TintSize * 4));

        });

        var shade = Enumerable.Range(0, Levels(size)).SelectMany(level => shades.Select(f => f[level])).SelectMany(bytes => bytes).ToArray();

        DerivedCache.Write("ground/shade", key, shade);
        DerivedCache.Write("ground/tint", key, tint);

        return (shade, tint, size);

    }

    private static byte[][] EncodeFace(ReadOnlySpan<byte> rgba, int size, Span<byte> tint) {

        var linear = new float[256];

        for (var i = 0; i < 256; i++) {

            var c = i / 255f;

            linear[i] = c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

        }

        var level = new float[size * size];
        var sums = new float3[TintSize * TintSize];
        var per = size / TintSize;

        for (var y = 0; y < size; y++) {

            for (var x = 0; x < size; x++) {

                var i = ((size - 1 - y) * size + x) * 4;
                var color = new float3(linear[rgba[i]], linear[rgba[i + 1]], linear[rgba[i + 2]]);

                level[y * size + x] = 0.2126f * color.X + 0.7152f * color.Y + 0.0722f * color.Z;
                sums[y / per * TintSize + x / per] += color;

            }

        }

        for (var i = 0; i < sums.Length; i++) {

            var half = 0.5f / Math.Max(0.2126f * sums[i].X + 0.7152f * sums[i].Y + 0.0722f * sums[i].Z, 1e-6f);

            tint[i * 4] = Unit(sums[i].X * half);
            tint[i * 4 + 1] = Unit(sums[i].Y * half);
            tint[i * 4 + 2] = Unit(sums[i].Z * half);
            tint[i * 4 + 3] = 255;

        }

        var blocks = new byte[Levels(size)][];

        for (var l = 0; l < blocks.Length; l++) {

            var values = new byte[level.Length];
            var extent = size >> l;

            for (var i = 0; i < values.Length; i++) {

                values[i] = Unit(MathF.Sqrt(level[i]));

            }

            blocks[l] = BlockCompression.EncodeBc4(values, extent, extent);

            if (extent > 1) {

                level = Halve(level, extent, extent);

            }

        }

        return blocks;

    }

    private static GpuTexture Heights(GpuUploader uploader, string name, float[][] layers, int width, int height, float middle, float whole, bool cube) {

        var levels = Levels(Math.Min(width, height));
        var sizes = Enumerable.Range(0, levels).Select(l => (width >> l) * (height >> l)).ToArray();
        var texels = new short[sizes.Sum() * layers.Length];

        Parallel.For(0, layers.Length, layer => {

            var values = layers[layer];

            for (var l = 0; l < levels; l++) {

                var target = texels.AsSpan(sizes[..l].Sum() * layers.Length + layer * sizes[l], sizes[l]);

                for (var i = 0; i < target.Length; i++) {

                    target[i] = (short)MathF.Round(Math.Clamp((values[i] - middle) / whole, -1, 1) * short.MaxValue);

                }

                if (l + 1 < levels) {

                    values = Halve(values, width >> l, height >> l);

                }

            }

        });

        return new GpuTexture(uploader, name, VkFormat.R16SNorm, sizeof(short), MemoryMarshal.AsBytes(texels.AsSpan()), width, height, levels, cube ? layers.Length : 0, cube, block: 1);

    }

    private static float[] Halve(float[] values, int width, int height) {

        var half = new float[(width / 2) * (height / 2)];

        for (var y = 0; y < height / 2; y++) {

            for (var x = 0; x < width / 2; x++) {

                var i = 2 * y * width + 2 * x;

                half[y * (width / 2) + x] = (values[i] + values[i + 1] + values[i + width] + values[i + width + 1]) * 0.25f;

            }

        }

        return half;

    }

    private static byte Unit(float value) => (byte)MathF.Round(Math.Clamp(value, 0, 1) * 255);

    public void Dispose() {

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(SetLayout, null);
        _device.DestroySampler(_sampler, null);

        _uniforms.Dispose();
        _shade.Dispose();
        _tint.Dispose();
        _heights.Dispose();

        foreach (var patch in _patches) {

            patch.Dispose();

        }

    }

}
