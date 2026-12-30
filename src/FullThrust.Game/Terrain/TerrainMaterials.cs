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

// Mirrors TerrainBody in Shaders/terrain_materials.glsl (std140).
[StructLayout(LayoutKind.Sequential)]
public struct TerrainBodyUniforms {

    // w: 1 on bodies with an ocean, -1 on airless cratered ones shaded as regolith, -2 on those drawn from GroundMaps; ShallowWater.w: the body's radius in metres.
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

    // What each channel's macro roughness is shifted by to centre on its fine set's mean: aerial sets carry the gloss of the photo, not of the ground.
    public float4 MacroRoughnessShift0;
    public float4 MacroRoughnessShift1;

    // For asphalt, then concrete: 1 / mean colour of its texture and its mean height, and its own colour with repeats per metre.
    public float4 AsphaltInverseMean;
    public float4 ConcreteInverseMean;
    public float4 AsphaltColor;
    public float4 ConcreteColor;

    // rgb: linear albedo of distant forest canopy; w: 1 when the body has one.
    public float4 Canopy;

    // rgb: palette colour; w: relief depth of the channel's texture in metres, for parallax.
    public ChannelVectors Palette;

    // rgb: 1 / mean colour of the channel's texture, so detail averages back to the palette at a distance; w: mean height.
    public ChannelVectors InverseMean;

    // The same for the macro sets.
    public ChannelVectors MacroInverseMean;

    // The channel slot of each land cover's ground material, four covers to a vector; -1 for none.
    public GroundSlotVectors GroundSlots;

    // Texture array layers of asphalt and concrete, then of drifted sand or -1.
    public int4 PavingLayers;

    // Each channel's variant as the channel itself is described: layer or -1, repeats per metre, colour with relief, and 1 / mean colour with mean height.
    public int4 VariantLayers0;
    public int4 VariantLayers1;
    public float4 VariantScale0;
    public float4 VariantScale1;
    public ChannelVectors Variants;
    public ChannelVectors VariantInverseMean;

    // Drifted sand's colour with repeats per metre, and 1 / mean colour with mean height.
    public float4 DriftColor;
    public float4 DriftInverseMean;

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

    public const int GroundSlotVectors = (TerrainCovers.Count + 3) / 4;

    public const int MaxBodies = 4;

    private readonly DeviceEx _device;

    private readonly GpuTexture? _albedo;
    private readonly GpuTexture? _surface;
    private readonly GpuTexture _fallback;
    private readonly BufferEx _uniforms;
    private TerrainBodyArray _bodyUniforms;
    private readonly VkSampler _sampler;
    private readonly VkDescriptorPool _pool;

    public TerrainMaterials(DeviceEx device, GpuUploader uploader, float anisotropy, string texturesRoot, IReadOnlyList<(TerrainData Data, TerrainPalette Palette, double Radius, ITerrain Terrain)> bodies) {

        _device = device;

        if (bodies.Count > MaxBodies) {

            throw new InvalidOperationException($"At most {MaxBodies} bodies can have terrain materials.");

        }

        var layers = new List<string>();
        var flatten = new HashSet<string>();
        var macros = new HashSet<string>();
        var roughnessFloors = new Dictionary<string, float>();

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

                RaiseFloor(roughnessFloors, material.Texture, material.RoughnessFloor);

                if (material.Variant is { } variant) {

                    if (!layers.Contains(variant.Texture)) {

                        layers.Add(variant.Texture);

                    }

                    // The channel's macro set carries its broad variation too.
                    flatten.Add(variant.Texture);
                    RaiseFloor(roughnessFloors, variant.Texture, variant.RoughnessFloor);

                }

            }

            if (data.Drift is { } sand) {

                if (!layers.Contains(sand.Texture)) {

                    layers.Add(sand.Texture);

                }

                flatten.Add(sand.Texture);

            }

            foreach (var ground in data.GroundCovers) {

                if (!layers.Contains(ground.Texture)) {

                    layers.Add(ground.Texture);

                }

                RaiseFloor(roughnessFloors, ground.Texture, ground.RoughnessFloor);

                if (ground.Variant is { } variant) {

                    if (!layers.Contains(variant.Texture)) {

                        layers.Add(variant.Texture);

                    }

                    RaiseFloor(roughnessFloors, variant.Texture, variant.RoughnessFloor);

                }

            }

            foreach (var surface in data.PavingMaterials) {

                if (!layers.Contains(surface.Texture)) {

                    layers.Add(surface.Texture);

                }

                flatten.Add(surface.Texture);

            }

        }

        // A set that is some channel's macro keeps its broad variation, since that is what it is for.
        flatten.ExceptWith(macros);

        var means = new TextureSetMean[layers.Count];

        if (layers.Count > 0) {

            var sets = TerrainTextureSets.Load(texturesRoot, layers, flatten, roughnessFloors, means);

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
            MipLodBias = VulkanContext.MaterialLodBias,
            MaxLod = 32,

        }, null);

        SetLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.UniformBuffer, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 2 },

        ]);

        Set = Descriptors.Allocate(device, _pool, SetLayout);

        Descriptors.WriteUniformBuffer(device, Set, 0, _uniforms.VkBuffer, ByteSize.Of<TerrainBodyArray>());
        Descriptors.WriteImage(device, Set, 1, (_albedo ?? _fallback).View, _sampler);
        Descriptors.WriteImage(device, Set, 2, (_surface ?? _fallback).View, _sampler);

    }

    public VkDescriptorSetLayout SetLayout { get; }

    public VkDescriptorSet Set { get; }

    private static TerrainBodyUniforms Describe(TerrainData data, TerrainPalette palette, double radius, ITerrain terrain, List<string> layers, TextureSetMean[] means) {

        var result = new TerrainBodyUniforms {

            DeepWater = new float4(palette.DeepWater, data.Ocean ? 1 : data.Type != "cratered" ? 0 : data.Albedo.Length > 0 ? -2 : -1),
            ShallowWater = new float4(palette.ShallowWater, (float)radius),

        };

        if (data.PavingMaterials is [var asphalt, var concrete]) {

            float4 Color(GroundCoverData surface) => new((float)surface.Color[0], (float)surface.Color[1], (float)surface.Color[2], (float)(1 / surface.TileSize));

            result.PavingLayers = new int4(layers.IndexOf(asphalt.Texture), layers.IndexOf(concrete.Texture), 0, 0);
            result.AsphaltInverseMean = InverseMean(means[result.PavingLayers.X]);
            result.ConcreteInverseMean = InverseMean(means[result.PavingLayers.Y]);
            result.AsphaltColor = Color(asphalt);
            result.ConcreteColor = Color(concrete);

        }

        result.PavingLayers.Z = -1;

        if (data.Drift is { } drift) {

            var mean = means[layers.IndexOf(drift.Texture)];

            result.PavingLayers.Z = layers.IndexOf(drift.Texture);
            result.DriftColor = new float4(CoverColor(drift, mean), (float)(1 / drift.TileSize));
            result.DriftInverseMean = InverseMean(mean);

        }

        if (data.CanopyAlbedo.Length == 3) {

            result.Canopy = new float4((float)data.CanopyAlbedo[0], (float)data.CanopyAlbedo[1], (float)data.CanopyAlbedo[2], 1);

        }

        Span<int> layerOf = stackalloc int[TerrainWeights.Count];
        Span<float> scaleOf = stackalloc float[TerrainWeights.Count];
        Span<int> macroLayerOf = stackalloc int[TerrainWeights.Count];
        Span<float> macroScaleOf = stackalloc float[TerrainWeights.Count];
        Span<float> macroShiftOf = stackalloc float[TerrainWeights.Count];
        Span<int> groundSlotOf = stackalloc int[GroundSlotVectors * 4];
        Span<int> variantLayerOf = stackalloc int[TerrainWeights.Count];
        Span<float> variantScaleOf = stackalloc float[TerrainWeights.Count];

        layerOf.Fill(-1);
        scaleOf.Fill(1);
        macroLayerOf.Fill(-1);
        macroScaleOf.Fill(1);
        macroShiftOf.Clear();
        groundSlotOf.Fill(-1);
        variantLayerOf.Fill(-1);
        variantScaleOf.Fill(1);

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

            result.Palette[c] = new float4(color, (float)material.Relief);
            result.InverseMean[c] = InverseMean(mean);

            Vary(c, material.Variant, ref result, variantLayerOf, variantScaleOf);

            if (material.Macro.Length > 0) {

                var macro = layers.IndexOf(material.Macro);

                macroLayerOf[c] = macro;
                macroScaleOf[c] = (float)(1 / Math.Max(material.MacroTileSize, 0.01));
                macroShiftOf[c] = mean.Roughness - means[macro].Roughness;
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
            var color = CoverColor(ground, mean);

            layerOf[slot] = layer;
            scaleOf[slot] = (float)(1 / Math.Max(ground.TileSize, 0.01));

            result.Palette[slot] = new float4(color, (float)ground.Relief);
            result.InverseMean[slot] = InverseMean(mean);

            Vary(slot, ground.Variant, ref result, variantLayerOf, variantScaleOf);

            foreach (var cover in ground.Covers) {

                groundSlotOf[(int)TerrainCovers.Parse(cover)] = slot;

            }

            slot++;

        }

        for (var v = 0; v < GroundSlotVectors; v++) {

            result.GroundSlots[v] = new int4(groundSlotOf[4 * v], groundSlotOf[4 * v + 1], groundSlotOf[4 * v + 2], groundSlotOf[4 * v + 3]);

        }

        result.Layers0 = new int4(layerOf[0], layerOf[1], layerOf[2], layerOf[3]);
        result.Layers1 = new int4(layerOf[4], layerOf[5], layerOf[6], layerOf[7]);
        result.TileScale0 = new float4(scaleOf[0], scaleOf[1], scaleOf[2], scaleOf[3]);
        result.TileScale1 = new float4(scaleOf[4], scaleOf[5], scaleOf[6], scaleOf[7]);
        result.MacroLayers0 = new int4(macroLayerOf[0], macroLayerOf[1], macroLayerOf[2], macroLayerOf[3]);
        result.MacroLayers1 = new int4(macroLayerOf[4], macroLayerOf[5], macroLayerOf[6], macroLayerOf[7]);
        result.MacroScale0 = new float4(macroScaleOf[0], macroScaleOf[1], macroScaleOf[2], macroScaleOf[3]);
        result.MacroScale1 = new float4(macroScaleOf[4], macroScaleOf[5], macroScaleOf[6], macroScaleOf[7]);
        result.MacroRoughnessShift0 = new float4(macroShiftOf[0], macroShiftOf[1], macroShiftOf[2], macroShiftOf[3]);
        result.MacroRoughnessShift1 = new float4(macroShiftOf[4], macroShiftOf[5], macroShiftOf[6], macroShiftOf[7]);

        result.VariantLayers0 = new int4(variantLayerOf[0], variantLayerOf[1], variantLayerOf[2], variantLayerOf[3]);
        result.VariantLayers1 = new int4(variantLayerOf[4], variantLayerOf[5], variantLayerOf[6], variantLayerOf[7]);
        result.VariantScale0 = new float4(variantScaleOf[0], variantScaleOf[1], variantScaleOf[2], variantScaleOf[3]);
        result.VariantScale1 = new float4(variantScaleOf[4], variantScaleOf[5], variantScaleOf[6], variantScaleOf[7]);

        return result;

        void Vary(int c, GroundCoverData? variant, ref TerrainBodyUniforms body, Span<int> layerOf, Span<float> scaleOf) {

            if (variant is null) {

                return;

            }

            var layer = layers.IndexOf(variant.Texture);

            layerOf[c] = layer;
            scaleOf[c] = (float)(1 / Math.Max(variant.TileSize, 0.01));
            body.Variants[c] = new float4(CoverColor(variant, means[layer]), (float)variant.Relief);
            body.VariantInverseMean[c] = InverseMean(means[layer]);

        }

    }

    private static float3 CoverColor(GroundCoverData cover, TextureSetMean mean) => cover.Color.Length == 3 ? new float3((float)cover.Color[0], (float)cover.Color[1], (float)cover.Color[2]) : mean.Color;

    private static float4 InverseMean(TextureSetMean mean) => new(1 / Math.Max(mean.Color.X, 1e-3f), 1 / Math.Max(mean.Color.Y, 1e-3f), 1 / Math.Max(mean.Color.Z, 1e-3f), mean.Height);

    // A set shared by several materials keeps the highest floor any of them asks for.
    private static void RaiseFloor(Dictionary<string, float> floors, string id, double floor) {

        if (id.Length == 0 || floor <= 0) {

            return;

        }

        floors[id] = Math.Max(floors.GetValueOrDefault(id), (float)Math.Min(floor, 1));

    }

    public void Dispose() {

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(SetLayout, null);
        _device.DestroySampler(_sampler, null);

        _uniforms.Dispose();
        _albedo?.Dispose();
        _surface?.Dispose();
        _fallback.Dispose();

    }

}
