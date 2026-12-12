using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Rendering;
using FullThrust.Core.Scatter;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Terrain;

[InlineArray(TerrainWeights.Count)]
public struct ChannelVectors {

    private float4 _element;

}

[InlineArray(TerrainMaterials.CanopyVectors)]
public struct CanopyVectors {

    private float4 _element;

}

// Mirrors TerrainBody in Shaders/terrain_materials.glsl (std140).
[StructLayout(LayoutKind.Sequential)]
public struct TerrainBodyUniforms {

    // w: 1 on bodies with an ocean, -1 on airless cratered ones shaded as regolith; ShallowWater.w: city light luminance, 0 for none.
    public float4 DeepWater;
    public float4 ShallowWater;

    // Texture array layer for each channel, -1 where the channel has no detail material.
    public int4 Layers0;
    public int4 Layers1;

    // Repeats per metre for each channel.
    public float4 TileScale0;
    public float4 TileScale1;

    // Texture array layer and repeats per metre of each channel's broader macro set; layer -1 for none.
    public int4 MacroLayers0;
    public int4 MacroLayers1;
    public float4 MacroScale0;
    public float4 MacroScale1;

    // x, y: town and city lattice cells per unit of body direction; z: settled share; w: seed.
    public float4 Settlements;

    // x: body radius; y, z: street block length and street width in metres; w: farm lattice cells per unit of body direction.
    public float4 Streets;

    // Baked imagery: x albedo gain, y saturation, z metres per unit of normalised tile height, w how much of the hue comes from the palette instead.
    public float4 Imagery;

    // xyz: the launch site's body-fixed direction; w: metres from it within which the graded apron overrides baked water.
    public float4 Site;

    // xyz: the paved slab's body-fixed x axis, as the pad model is stood on the site; w: its half-width in metres, 0 for none.
    public float4 Pad;

    // rgb: linear albedo of distant forest canopy; w: 1 when the body has one.
    public float4 Canopy;

    // ScatterCatalog.CanopyShares, four to a vector.
    public CanopyVectors CanopyShares;

    // rgb: palette colour; w: relief depth of the channel's texture in metres, for parallax.
    public ChannelVectors Palette;

    // rgb: 1 / mean colour of the channel's texture, so detail averages back to the palette at a distance; w: mean height.
    public ChannelVectors InverseMean;

    // The same for the macro sets.
    public ChannelVectors MacroInverseMean;

    // The channel slot of each land cover's ground material, four covers to a vector; -1 for none.
    public GroundSlotVectors GroundSlots;

    // ImageryTrust of each channel slot.
    public float4 Trust0;
    public float4 Trust1;

    // rgb: linear balance applied to imagery; w: TerrainData.ImageryGround.
    public float4 Balance;

    // rgb: linear haze taken off imagery before the balance.
    public float4 Haze;

}

[InlineArray(TerrainMaterials.GroundSlotVectors)]
public struct GroundSlotVectors {

    private int4 _element;

}

[InlineArray(TerrainMaterials.MaxBodies)]
public struct TerrainBodyArray {

    private TerrainBodyUniforms _element;

}

// Per-body detail texture arrays and uniforms mapping palette channels to layers.
public sealed class TerrainMaterials : IDisposable {

    public const int CanopyVectors = (ScatterCatalog.CanopyBands * TerrainCovers.Count + 3) / 4;

    public const int GroundSlotVectors = (TerrainCovers.Count + 3) / 4;

    public const int MaxBodies = 4;

    private readonly DeviceEx _device;

    private readonly GpuTexture? _albedo;
    private readonly GpuTexture? _surface;
    private readonly GpuTexture _fallback;
    private readonly BufferEx _uniforms;
    private TerrainBodyArray _bodyUniforms;
    private readonly VkSampler _sampler;
    private readonly VkSampler _tileSampler;
    private readonly VkSampler _coverSampler;
    private readonly VkSampler _imagerySampler;
    private readonly VkDescriptorPool _pool;

    public TerrainMaterials(DeviceEx device, GpuUploader uploader, float anisotropy, string texturesRoot, TerrainTileAtlas tiles, VkImageView imagery, IReadOnlyList<(TerrainData Data, TerrainPalette Palette, double Radius, ITerrain Terrain)> bodies) {

        _device = device;

        if (bodies.Count > MaxBodies) {

            throw new InvalidOperationException($"At most {MaxBodies} bodies can have terrain materials.");

        }

        var layers = new List<string>();
        var flatten = new HashSet<string>();
        var macros = new HashSet<string>();

        foreach (var (data, _, _, _) in bodies) {

            foreach (var material in data.Materials) {

                foreach (var id in (ReadOnlySpan<string>)[material.Texture, material.Macro]) {

                    if (id.Length > 0 && !layers.Contains(id)) {

                        layers.Add(id);

                    }

                }

                if (material.Macro.Length > 0) {

                    flatten.Add(material.Texture);
                    macros.Add(material.Macro);

                }

            }

            foreach (var ground in data.GroundCovers) {

                if (!layers.Contains(ground.Texture)) {

                    layers.Add(ground.Texture);

                }

            }

        }

        // A set that is some channel's macro keeps its broad variation, since that is what it is for.
        flatten.ExceptWith(macros);

        var means = new float4[layers.Count];

        if (layers.Count > 0) {

            var sets = TerrainTextureSets.Load(texturesRoot, layers, flatten, means);

            _albedo = new GpuTexture(uploader, "TerrainAlbedo", VkFormat.Bc3SRGBBlock, BlockCompression.Bc3BlockBytes, sets.Albedo, sets.Size, sets.Size, sets.MipLevels, layers.Count);
            _surface = new GpuTexture(uploader, "TerrainSurface", VkFormat.Bc3UNormBlock, BlockCompression.Bc3BlockBytes, sets.Surface, sets.Size, sets.Size, sets.MipLevels, layers.Count);

        }

        _fallback = new GpuTexture(uploader, "TerrainFallback", [128, 128, 255, 255], 1, 1, srgb: false, layers: 1);

        var uniforms = new TerrainBodyArray();

        for (var b = 0; b < bodies.Count; b++) {

            uniforms[b] = Describe(bodies[b].Data, bodies[b].Palette, bodies[b].Radius, bodies[b].Terrain, layers, means);

        }

        _bodyUniforms = uniforms;
        _uniforms = uploader.CreateDeviceBuffer<TerrainBodyArray>("TerrainBodies", [uniforms], VkBufferUsageFlags.UniformBufferBit);
        uploader.Flush();

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.Repeat,
            AddressModeW = VkSamplerAddressMode.Repeat,
            AnisotropyEnable = anisotropy > 1,
            // Every pixel takes up to a dozen triplanar fetches, so 16x costs two thirds more terrain time than 4x; 8x keeps grazing ground sharp for half that.
            MaxAnisotropy = Math.Min(anisotropy, 8.0f),
            MaxLod = 32,

        }, null);

        _tileSampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            AnisotropyEnable = anisotropy > 1,
            MaxAnisotropy = Math.Min(anisotropy, 4.0f),
            MaxLod = TerrainTileFormat.AlbedoMips,

        }, null);

        // Cover classes are integers, which cannot be filtered.
        _coverSampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Nearest,
            MinFilter = VkFilter.Nearest,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        // Clipmap levels wrap toroidally, and the shader picks the level, so one mip suffices.
        _imagerySampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.Repeat,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            AnisotropyEnable = anisotropy > 1,
            MaxAnisotropy = Math.Min(anisotropy, 4.0f),
            MaxLod = 0,

        }, null);

        SetLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.UniformBuffer, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(3, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(5, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(6, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 6 },

        ]);

        Set = Descriptors.Allocate(device, _pool, SetLayout);

        Descriptors.WriteUniformBuffer(device, Set, 0, _uniforms.VkBuffer, ByteSize.Of<TerrainBodyArray>());
        Descriptors.WriteImage(device, Set, 1, (_albedo ?? _fallback).View, _sampler);
        Descriptors.WriteImage(device, Set, 2, (_surface ?? _fallback).View, _sampler);
        Descriptors.WriteImage(device, Set, 3, tiles.AlbedoView, _tileSampler);
        Descriptors.WriteImage(device, Set, 4, tiles.HeightView, _tileSampler);
        Descriptors.WriteImage(device, Set, 5, tiles.CoverView, _coverSampler);
        Descriptors.WriteImage(device, Set, 6, imagery, _imagerySampler);

    }

    // Only before the first frame: every terrain draw reads these uniforms.
    public void SetCanopyShares(GpuUploader uploader, int slot, ReadOnlySpan<float> shares) {

        ref var body = ref _bodyUniforms[slot];
        Span<float> padded = stackalloc float[CanopyVectors * 4];

        shares[..Math.Min(shares.Length, padded.Length)].CopyTo(padded);

        for (var v = 0; v < CanopyVectors; v++) {

            body.CanopyShares[v] = new float4(padded[4 * v], padded[4 * v + 1], padded[4 * v + 2], padded[4 * v + 3]);

        }

        var staging = uploader.Stage<TerrainBodyArray>([_bodyUniforms]);

        uploader.Commands.CopyBuffer(staging.VkBuffer, _uniforms.VkBuffer, [new VkBufferCopy { Size = ByteSize.Of<TerrainBodyArray>() }]);
        uploader.Flush();

    }

    public VkDescriptorSetLayout SetLayout { get; }

    public VkDescriptorSet Set { get; }

    private static TerrainBodyUniforms Describe(TerrainData data, TerrainPalette palette, double radius, ITerrain terrain, List<string> layers, float4[] means) {

        var result = new TerrainBodyUniforms {

            DeepWater = new float4(palette.DeepWater, data.Ocean ? 1 : data.Type == "cratered" ? -1 : 0),
            ShallowWater = new float4(palette.ShallowWater, (float)data.CityLights),

            Settlements = new float4((float)(radius / data.TownSpacing), (float)(radius / data.CitySpacing), (float)data.Settled, data.Seed & 0xFFFF),
            Streets = new float4((float)radius, (float)data.BlockLength, (float)data.StreetWidth, (float)(radius / data.FarmSpacing)),

            Imagery = new float4((float)data.AlbedoGain, (float)data.AlbedoSaturation, (float)((terrain as ITerrainTileSource)?.HeightScale * short.MaxValue ?? 0), data.AlbedoSaturation <= 0 ? 1 : 0),

        };

        if (terrain.Sites.Count > 0) {

            var site = terrain.Sites[0];

            result.Site = new float4(SpaceMath.ToFloat(site.Direction), (float)(site.Radius + 0.65 * site.Blend));

            // Model x under the shortest rotation from +y to the site direction, as SpaceMath.FromTo turns the pad.
            var d = site.Direction;
            var axis = new double3(d.Y + d.Z * d.Z / (1 + d.Y), -d.X, -d.X * d.Z / (1 + d.Y));
            var pad = data.Sites.Count > 0 ? data.Sites[0].Pad : 0;

            result.Pad = new float4(SpaceMath.ToFloat(double3.Normalize(axis)), (float)pad);

        }

        if (data.CanopyAlbedo.Length == 3) {

            result.Canopy = new float4((float)data.CanopyAlbedo[0], (float)data.CanopyAlbedo[1], (float)data.CanopyAlbedo[2], 1);

        }

        var balance = data.AlbedoBalance.Length == 3 ? data.AlbedoBalance : [1, 1, 1];

        result.Balance = new float4((float)balance[0], (float)balance[1], (float)balance[2], (float)Math.Clamp(data.ImageryGround, 0, 1));

        if (data.AlbedoHaze.Length == 3) {

            result.Haze = new float4((float)data.AlbedoHaze[0], (float)data.AlbedoHaze[1], (float)data.AlbedoHaze[2], 0);

        }

        Span<int> layerOf = stackalloc int[TerrainWeights.Count];
        Span<float> scaleOf = stackalloc float[TerrainWeights.Count];
        Span<int> macroLayerOf = stackalloc int[TerrainWeights.Count];
        Span<float> macroScaleOf = stackalloc float[TerrainWeights.Count];
        Span<float> trustOf = stackalloc float[TerrainWeights.Count];
        Span<int> groundSlotOf = stackalloc int[GroundSlotVectors * 4];

        layerOf.Fill(-1);
        scaleOf.Fill(1);
        macroLayerOf.Fill(-1);
        macroScaleOf.Fill(1);
        trustOf.Fill(1);
        groundSlotOf.Fill(-1);

        foreach (var material in data.Materials) {

            if (!Enum.TryParse<TerrainChannel>(material.Channel, ignoreCase: true, out var channel)) {

                throw new InvalidDataException($"Unknown terrain channel '{material.Channel}'.");

            }

            var c = (int)channel;
            var layer = layers.IndexOf(material.Texture);
            var scale = (float)(1 / Math.Max(material.TileSize, 0.01));
            var color = palette.ChannelColor(channel);
            var mean = means[layer];

            layerOf[c] = layer;
            scaleOf[c] = scale;
            trustOf[c] = (float)Math.Clamp(material.ImageryTrust, 0, 1);

            result.Palette[c] = new float4(color, (float)material.Relief);
            result.InverseMean[c] = InverseMean(mean);

            if (material.Macro.Length > 0) {

                var macro = layers.IndexOf(material.Macro);

                macroLayerOf[c] = macro;
                macroScaleOf[c] = (float)(1 / Math.Max(material.MacroTileSize, 0.01));
                result.MacroInverseMean[c] = InverseMean(means[macro]);

            }

        }

        // Ground covers take the channel slots left without a material, in order.
        var slot = 0;

        foreach (var ground in data.GroundCovers) {

            while (slot < TerrainWeights.Count && layerOf[slot] >= 0) {

                slot++;

            }

            if (slot == TerrainWeights.Count) {

                throw new InvalidDataException($"No free channel slot for ground cover '{ground.Texture}'.");

            }

            var layer = layers.IndexOf(ground.Texture);
            var mean = means[layer];
            var color = ground.Color.Length == 3 ? new float3((float)ground.Color[0], (float)ground.Color[1], (float)ground.Color[2]) : mean.XYZ;

            layerOf[slot] = layer;
            scaleOf[slot] = (float)(1 / Math.Max(ground.TileSize, 0.01));
            trustOf[slot] = (float)Math.Clamp(ground.ImageryTrust, 0, 1);

            result.Palette[slot] = new float4(color, (float)ground.Relief);
            result.InverseMean[slot] = InverseMean(mean);

            foreach (var cover in ground.Covers) {

                groundSlotOf[(int)TerrainCovers.Parse(cover)] = slot;

            }

            slot++;

        }

        for (var v = 0; v < GroundSlotVectors; v++) {

            result.GroundSlots[v] = new int4(groundSlotOf[4 * v], groundSlotOf[4 * v + 1], groundSlotOf[4 * v + 2], groundSlotOf[4 * v + 3]);

        }

        result.Trust0 = new float4(trustOf[0], trustOf[1], trustOf[2], trustOf[3]);
        result.Trust1 = new float4(trustOf[4], trustOf[5], trustOf[6], trustOf[7]);
        result.Layers0 = new int4(layerOf[0], layerOf[1], layerOf[2], layerOf[3]);
        result.Layers1 = new int4(layerOf[4], layerOf[5], layerOf[6], layerOf[7]);
        result.TileScale0 = new float4(scaleOf[0], scaleOf[1], scaleOf[2], scaleOf[3]);
        result.TileScale1 = new float4(scaleOf[4], scaleOf[5], scaleOf[6], scaleOf[7]);
        result.MacroLayers0 = new int4(macroLayerOf[0], macroLayerOf[1], macroLayerOf[2], macroLayerOf[3]);
        result.MacroLayers1 = new int4(macroLayerOf[4], macroLayerOf[5], macroLayerOf[6], macroLayerOf[7]);
        result.MacroScale0 = new float4(macroScaleOf[0], macroScaleOf[1], macroScaleOf[2], macroScaleOf[3]);
        result.MacroScale1 = new float4(macroScaleOf[4], macroScaleOf[5], macroScaleOf[6], macroScaleOf[7]);

        return result;

    }

    private static float4 InverseMean(float4 mean) => new(1 / Math.Max(mean.X, 1e-3f), 1 / Math.Max(mean.Y, 1e-3f), 1 / Math.Max(mean.Z, 1e-3f), mean.W);

    public void Dispose() {

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(SetLayout, null);
        _device.DestroySampler(_sampler, null);
        _device.DestroySampler(_tileSampler, null);
        _device.DestroySampler(_coverSampler, null);
        _device.DestroySampler(_imagerySampler, null);

        _uniforms.Dispose();
        _albedo?.Dispose();
        _surface?.Dispose();
        _fallback.Dispose();

    }

}
