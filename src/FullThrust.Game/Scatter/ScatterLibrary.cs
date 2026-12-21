using Brutal;
using Brutal.Logging;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Assets;
using FullThrust.Core.Scatter;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Scatter;

// One indexed range of a prototype's level, drawn with one pipeline class.
public readonly record struct ScatterPart(int Class, int FirstIndex, int IndexCount, int VertexOffset);

// Every scatter model in one vertex and index buffer, with the material, prototype, rule and layer tables the shaders read.
public sealed class ScatterLibrary : IDisposable {

    public const int MaxTextures = 256;

    // Opaque single-sided meshes, double-sided or cut-out meshes, impostor billboards.
    public const int ClassCount = 3;

    public const int ImpostorClass = 2;

    private const int WhiteSrgb = 0;
    private const int FlatNormal = 1;

    // Mirrors the tallest StandAge and MaxCrownStretch in the scatter shaders.
    private const float MaxGrowth = 1.22f * 1.15f;

    private static readonly LogCategory Log = LogCategory.Make("Scatter");

    private readonly DeviceEx _device;

    private readonly List<GpuTexture> _textures = [];
    private readonly Dictionary<string, int> _textureSlots = [];

    private readonly ScatterPart[][] _parts;

    private readonly int[] _classStart = new int[ClassCount];
    private readonly int[] _classCount = new int[ClassCount];

    public ScatterLibrary(VulkanContext context, GpuUploader uploader, ScatterCatalog catalog, string modelsRoot) {

        Catalog = catalog;

        _device = context.Device;
        _textures.Add(new GpuTexture(uploader, "ScatterWhite", [255, 255, 255, 255], 1, 1, srgb: true));
        _textures.Add(new GpuTexture(uploader, "ScatterFlatNormal", [128, 128, 255, 255], 1, 1, srgb: false));

        var vertices = new List<ScatterVertex>(1 << 16);
        var indices = new List<uint>(1 << 18);
        var materials = new List<GpuScatterMaterial>();
        var files = new Dictionary<string, LoadedModel>(StringComparer.OrdinalIgnoreCase);

        // The shared impostor quad comes first.
        for (var i = 0; i < 4; i++) {

            var corner = new float2(i is 1 or 2 ? 1 : -1, i >= 2 ? 1 : -1);

            vertices.Add(new ScatterVertex { Position = new float3(corner, 0), Uv = corner * 0.5f + new float2(0.5f) });

        }

        indices.AddRange([0, 1, 2, 0, 2, 3]);

        var prototypes = catalog.Prototypes;

        _parts = new ScatterPart[prototypes.Count * ScatterCatalog.MaxLods][];
        Prototypes = new GpuScatterPrototype[prototypes.Count];
        ImpostorLayer = new int[prototypes.Count];

        var ranges = SpeciesRanges(catalog);
        var buckets = 0;
        var templates = new List<(int Class, int4 Template)>();

        for (var p = 0; p < prototypes.Count; p++) {

            var prototype = prototypes[p];
            var species = catalog.Species[prototype.Species];
            var meshLods = prototype.Models.Length;
            var slots = meshLods + (species.Impostor ? 1 : 0);
            var shape = default(Shape);

            for (var lod = 0; lod < meshLods; lod++) {

                var path = prototype.Models[lod];

                if (!files.TryGetValue(path, out var model)) {

                    model = Load(uploader, Path.Combine(modelsRoot, path), species, vertices, indices, materials);
                    files[path] = model;

                }

                if (lod == 0) {

                    shape = model.Shape;

                }

                _parts[p * ScatterCatalog.MaxLods + lod] = model.Parts;

                foreach (var part in model.Parts) {

                    templates.Add((part.Class, new int4(buckets + lod, part.IndexCount, part.FirstIndex, part.VertexOffset)));

                }

            }

            ImpostorLayer[p] = -1;

            if (species.Impostor) {

                ImpostorLayer[p] = ImpostorCount++;
                templates.Add((ImpostorClass, new int4(buckets + meshLods, 6, 0, 0)));

            }

            var lods = species.LodDistances;

            Prototypes[p] = new GpuScatterPrototype {

                Bounds = new float4(shape.Center, shape.Radius),
                Lods = new float4(lods[0], lods.Length > 1 ? lods[1] : 1e9f, lods.Length > 2 ? lods[2] : 1e9f, shape.Height),
                Info = new int4(meshLods, ImpostorLayer[p], buckets, (int)species.Kind | (species.CastShadows ? 1 << 8 : 0)),
                Shading = new float4(species.GroundTint, species.Translucency, species.Flexibility, species.ColorJitter),
                Placement = new float4(species.Bury, species.Conform, species.Lean, (float)ranges[prototype.Species]),

            };

            buckets += slots;

        }

        BucketsPerView = buckets;

        if (BucketsPerView * ScatterViews.Count > ScatterRenderer.MaxBuckets) {

            throw new InvalidDataException($"Scatter prototypes need {BucketsPerView * ScatterViews.Count} draw buckets; at most {ScatterRenderer.MaxBuckets}.");

        }

        if (_textures.Count > MaxTextures) {

            throw new InvalidDataException($"Scatter models use {_textures.Count} textures; at most {MaxTextures}.");

        }

        // Grouped by class, so each pipeline draws one contiguous run of commands.
        var ordered = new int4[templates.Count];
        var next = 0;

        for (var c = 0; c < ClassCount; c++) {

            _classStart[c] = next;

            foreach (var (cls, template) in templates) {

                if (cls == c) {

                    ordered[next++] = template;

                }

            }

            _classCount[c] = next - _classStart[c];

        }

        TemplateCount = ordered.Length;

        SetLayerHeights(catalog);

        var device = context.Device;
        var storage = VkBufferUsageFlags.StorageBufferBit;

        Vertices = uploader.CreateDeviceBuffer("Scatter.Vertices", vertices.ToArray().AsSpan(), VkBufferUsageFlags.VertexBufferBit);
        Indices = uploader.CreateDeviceBuffer("Scatter.Indices", indices.ToArray().AsSpan(), VkBufferUsageFlags.IndexBufferBit);
        Materials = uploader.CreateDeviceBuffer("Scatter.Materials", materials.ToArray().AsSpan(), storage);
        PrototypeBuffer = uploader.CreateDeviceBuffer("Scatter.Prototypes", Prototypes.AsSpan(), storage);
        RuleBuffer = uploader.CreateDeviceBuffer("Scatter.Rules", BuildRules(catalog).AsSpan(), storage);
        LayerBuffer = uploader.CreateDeviceBuffer("Scatter.Layers", BuildLayers(catalog).AsSpan(), storage);
        Templates = uploader.CreateDeviceBuffer("Scatter.Templates", ordered.AsSpan(), storage);

        uploader.Flush();

        Sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.Repeat,
            AddressModeW = VkSamplerAddressMode.Repeat,
            AnisotropyEnable = context.SamplerAnisotropy > 1,
            MaxAnisotropy = context.SamplerAnisotropy,
            MipLodBias = VulkanContext.MaterialLodBias,
            MaxLod = 32,

        }, null);

        Log.Info($"Scatter library: {prototypes.Count} prototypes, {files.Count} models, {vertices.Count} vertices, {indices.Count / 3} triangles, {_textures.Count} textures, {ImpostorCount} impostors");

    }

    public ScatterCatalog Catalog { get; }

    public GpuScatterPrototype[] Prototypes { get; }

    // Impostor atlas layer of each prototype, or -1.
    public int[] ImpostorLayer { get; }

    public int ImpostorCount { get; }

    public int BucketsPerView { get; }

    public int TemplateCount { get; }

    public BufferEx Vertices { get; }

    public BufferEx Indices { get; }

    public BufferEx Materials { get; }

    public BufferEx PrototypeBuffer { get; }

    public BufferEx RuleBuffer { get; }

    public BufferEx LayerBuffer { get; }

    public BufferEx Templates { get; }

    public VkSampler Sampler { get; }

    public int TextureCount => _textures.Count;

    public VkImageView Texture(int index) => _textures[Math.Min(index, _textures.Count - 1)].View;

    public int ClassStart(int cls) => _classStart[cls];

    public int ClassTemplates(int cls) => _classCount[cls];

    public ReadOnlySpan<ScatterPart> Parts(int prototype, int lod) => _parts[prototype * ScatterCatalog.MaxLods + lod];

    // The farthest any layer places the species.
    private static double[] SpeciesRanges(ScatterCatalog catalog) {

        var ranges = new double[catalog.Species.Count];

        foreach (var layer in catalog.Layers) {

            for (var r = layer.FirstRule; r < layer.FirstRule + layer.RuleCount; r++) {

                var species = catalog.Rules[r].Species;

                ranges[species] = Math.Max(ranges[species], layer.Range);

            }

        }

        return ranges;

    }

    // Chunks count as visible when anything their layers grow could reach into view.
    private void SetLayerHeights(ScatterCatalog catalog) {

        foreach (var layer in catalog.Layers) {

            var height = 0f;

            for (var r = layer.FirstRule; r < layer.FirstRule + layer.RuleCount; r++) {

                var rule = catalog.Rules[r];
                var species = catalog.Species[rule.Species];

                for (var p = species.FirstPrototype; p < species.FirstPrototype + species.PrototypeCount; p++) {

                    height = MathF.Max(height, (Prototypes[p].Lods.W + Prototypes[p].Bounds.W) * rule.ScaleMax * MaxGrowth);

                }

            }

            layer.MaxHeight = height;

        }

    }

    private static GpuScatterRule[] BuildRules(ScatterCatalog catalog) {

        var rules = new GpuScatterRule[Math.Max(1, catalog.Rules.Count)];

        Span<float> cover = stackalloc float[20];
        Span<float> channels = stackalloc float[8];

        for (var i = 0; i < catalog.Rules.Count; i++) {

            var rule = catalog.Rules[i];
            var species = catalog.Species[rule.Species];
            ref var gpu = ref rules[i];

            cover.Clear();
            channels.Clear();
            rule.CoverDensity.AsSpan(0, Math.Min(rule.CoverDensity.Length, 20)).CopyTo(cover);
            rule.ChannelDensity.AsSpan(0, Math.Min(rule.ChannelDensity.Length, 8)).CopyTo(channels);

            for (var v = 0; v < 5; v++) {

                gpu.Cover[v] = new float4(cover[v * 4], cover[v * 4 + 1], cover[v * 4 + 2], cover[v * 4 + 3]);

            }

            gpu.Channels[0] = new float4(channels[0], channels[1], channels[2], channels[3]);
            gpu.Channels[1] = new float4(channels[4], channels[5], channels[6], channels[7]);
            gpu.Band = new float4(rule.LatitudeMin, rule.LatitudeMax, rule.AltitudeMin, rule.AltitudeMax);
            gpu.Shape = new float4(rule.SlopeCosMin, rule.SlopeCosMax, rule.ScaleMin, rule.ScaleMax);
            gpu.Cluster = new float4(rule.ClusterSize, rule.Clustering, rule.Shore, rule.ScalePower);
            gpu.Species = new int4(species.FirstPrototype, species.PrototypeCount, 0, 0);

        }

        return rules;

    }

    private static GpuScatterLayer[] BuildLayers(ScatterCatalog catalog) {

        var layers = new GpuScatterLayer[Math.Max(1, catalog.Layers.Count)];

        for (var i = 0; i < catalog.Layers.Count; i++) {

            var layer = catalog.Layers[i];

            layers[i] = new GpuScatterLayer {

                Info = new int4(layer.FirstRule, layer.RuleCount, layer.Seed, layer.CellLevel),
                Params = new float4((float)layer.Range, (float)layer.CellSize, (float)layer.Start, layer.CastShadows ? 0 : 1),

            };

        }

        return layers;

    }

    private LoadedModel Load(GpuUploader uploader, string path, ScatterSpecies species, List<ScatterVertex> vertices, List<uint> indices, List<GpuScatterMaterial> materials) {

        var model = GltfModelLoader.Load(path);

        model.ComputeBounds();

        // Generated plants embed the same bark and foliage in every variant; upload each image once.
        var slots = new int[model.Textures.Length];

        for (var t = 0; t < model.Textures.Length; t++) {

            var texture = model.Textures[t];
            var key = TextureKey(texture);

            if (!_textureSlots.TryGetValue(key, out var slot)) {

                slot = _textures.Count;
                _textures.Add(new GpuTexture(uploader, texture.Name, texture.Pixels, texture.Width, texture.Height, texture.Srgb));
                _textureSlots[key] = slot;

            }

            slots[t] = slot;

        }

        var materialBase = materials.Count;

        foreach (var material in model.Materials) {

            var cutout = material.AlphaMode != AlphaMode.Opaque;
            var foliage = species.IsFoliage && (cutout || material.DoubleSided);

            materials.Add(new GpuScatterMaterial {

                BaseColor = material.BaseColor,
                Textures = new int4(material.BaseColorTexture >= 0 ? slots[material.BaseColorTexture] : WhiteSrgb, material.NormalTexture >= 0 ? slots[material.NormalTexture] : -1, material.MetallicRoughnessTexture >= 0 ? slots[material.MetallicRoughnessTexture] : -1, (cutout ? 1 : 0) | (foliage ? 2 : 0)),
                Params = new float4(material.Metallic, material.Roughness, material.AlphaCutoff, material.NormalScale),
                Mean = new float4(MeanColor(material.BaseColorTexture >= 0 ? model.Textures[material.BaseColorTexture] : null) * new float3(material.BaseColor.X, material.BaseColor.Y, material.BaseColor.Z), 0),

            });

        }

        var min = model.BoundsMin;
        var max = model.BoundsMax;
        var height = MathF.Max(max.Y, 0.05f);
        var crown = MathF.Max(MathF.Max(MathF.Abs(min.X), MathF.Abs(max.X)), MathF.Max(MathF.Abs(min.Z), MathF.Abs(max.Z)));
        var center = (min + max) * 0.5f;
        var shape = new Shape { Center = center, Radius = (max - min).Length() * 0.5f, Height = height };

        var remap = new int[model.Vertices.Length];
        var parts = new List<ScatterPart>();
        var canopy = Canopy(model, materials, materialBase);

        // Every class gets its own run of indices, so a level draws as at most one command per class.
        for (var cls = 0; cls < ImpostorClass; cls++) {

            var first = indices.Count;
            var vertexBase = vertices.Count;

            foreach (var instance in model.Instances) {

                float4x4.Invert(instance.Transform, out var inverse);

                var normalMatrix = float4x4.Transpose(inverse);
                var mesh = model.Meshes[instance.Mesh];

                for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                    var primitive = model.Primitives[p];
                    var material = model.Materials[primitive.Material];
                    var primitiveClass = material.AlphaMode != AlphaMode.Opaque || material.DoubleSided ? 1 : 0;

                    if (primitiveClass != cls) {

                        continue;

                    }

                    Array.Fill(remap, -1);

                    for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i++) {

                        var source = (int)model.Indices[i];

                        if (remap[source] < 0) {

                            remap[source] = vertices.Count - vertexBase;
                            vertices.Add(Convert(model.Vertices[source], instance.Transform, normalMatrix, materialBase + primitive.Material, species, height, crown, (materials[materialBase + primitive.Material].Textures.W & 2) != 0, canopy));

                        }

                        indices.Add((uint)remap[source]);

                    }

                }

            }

            if (indices.Count > first) {

                parts.Add(new ScatterPart(cls, first, indices.Count - first, vertexBase));

            }

        }

        return new LoadedModel(parts.ToArray(), shape);

    }

    // Linear mean of a colour texture, so ground tinting can carry a prop to the ground's brightness and keep its detail.
    private static float3 MeanColor(TextureData? texture) {

        if (texture is null || texture.Pixels.Length < 4) {

            return float3.One;

        }

        var sum = float3.Zero;
        var weight = 0f;
        var pixels = texture.Pixels;

        for (var i = 0; i + 3 < pixels.Length; i += 4 * 37) {

            var alpha = pixels[i + 3] / 255f;
            var color = new float3(Linear(pixels[i]), Linear(pixels[i + 1]), Linear(pixels[i + 2]));

            sum += (texture.Srgb ? color : new float3(pixels[i], pixels[i + 1], pixels[i + 2]) / 255f) * alpha;
            weight += alpha;

        }

        return weight > 0 ? sum / weight : float3.One;

        static float Linear(byte value) {

            var c = value / 255f;

            return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

        }

    }

    private static string TextureKey(TextureData texture) {

        var hash = 2166136261u;
        var pixels = texture.Pixels;

        for (var i = 0; i < pixels.Length; i += 61) {

            hash = (hash ^ pixels[i]) * 16777619u;

        }

        return $"{texture.Name}|{texture.Width}x{texture.Height}|{texture.Srgb}|{hash:x8}";

    }

    // The foliage's bounding ellipsoid, which leaf normals and occlusion are shaped by.
    private static (float3 Center, float3 Extent) Canopy(ModelData model, List<GpuScatterMaterial> materials, int materialBase) {

        var min = new float3(float.MaxValue);
        var max = new float3(float.MinValue);

        foreach (var instance in model.Instances) {

            var mesh = model.Meshes[instance.Mesh];

            for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                var primitive = model.Primitives[p];

                if ((materials[materialBase + primitive.Material].Textures.W & 2) == 0) {

                    continue;

                }

                for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i++) {

                    var position = float3.Transform(model.Vertices[model.Indices[i]].Position, instance.Transform);

                    min = float3.Min(min, position);
                    max = float3.Max(max, position);

                }

            }

        }

        if (min.X > max.X) {

            return (float3.Zero, float3.One);

        }

        return ((min + max) * 0.5f, float3.Max((max - min) * 0.5f, new float3(0.05f)));

    }

    private static ScatterVertex Convert(in MeshVertex source, in float4x4 transform, in float4x4 normalMatrix, int material, ScatterSpecies species, float height, float crown, bool foliage, (float3 Center, float3 Extent) canopy) {

        var position = float3.Transform(source.Position, transform);
        var normal = float3.NormalizeOrZero(float3.TransformNormal(source.Normal, normalMatrix));
        var tangent = float3.NormalizeOrZero(float3.TransformNormal(new float3(source.Tangent.X, source.Tangent.Y, source.Tangent.Z), transform));

        if (normal == float3.Zero) {

            normal = float3.UnitY;

        }

        var along = Math.Clamp(position.Y / height, 0, 1);
        var radial = Math.Clamp(MathF.Sqrt(position.X * position.X + position.Z * position.Z) / MathF.Max(crown, 0.05f), 0, 1);
        var inside = (position - canopy.Center) / canopy.Extent;
        var depth = Math.Clamp(inside.Length(), 0, 1);

        // Sway grows out along branches; leaves flutter with a phase shared by nearby leaves.
        var (branch, leaf, occlusion) = species.Kind switch {

            ScatterKind.Grass => (along, foliage ? 0.6f : 0.2f, 0.45f + 0.55f * along),
            ScatterKind.Tree or ScatterKind.Palm or ScatterKind.Shrub when foliage => (radial * along, 1.0f, 0.3f + 0.7f * depth * depth),
            ScatterKind.Tree or ScatterKind.Palm or ScatterKind.Shrub => (radial * along, 0.0f, Math.Clamp(0.42f + 0.38f * radial + 0.3f * along, 0.4f, 1.0f)),
            _ => (0.0f, 0.0f, 1.0f),

        };

        if (foliage) {

            // Cards are lit as part of a rounded crown rather than as flat planes, so both faces share one normal; clump normals keep some lumpiness.
            var outward = species.Kind == ScatterKind.Grass
                ? float3.NormalizeOrZero(new float3(position.X, 0, position.Z) * 0.6f + float3.UnitY)
                : float3.NormalizeOrZero(inside / canopy.Extent);

            if (outward != float3.Zero) {

                var facing = float3.Dot(normal, outward) < 0 ? -normal : normal;

                normal = float3.NormalizeOrZero(float3.Lerp(facing, outward, species.Kind == ScatterKind.Grass ? 0.5f : 0.55f));

                if (normal == float3.Zero) {

                    normal = outward;

                }

            }

        }

        var hash = (int)MathF.Floor(position.X * 1.5f) * 73856093 ^ (int)MathF.Floor(position.Y * 1.5f) * 19349663 ^ (int)MathF.Floor(position.Z * 1.5f) * 83492791;
        var phase = (uint)hash % 255 / 255.0f;

        return new ScatterVertex {

            Position = position,
            Normal = ScatterPacking.Snorm16x2(ScatterPacking.OctEncode(normal)),
            Tangent = ScatterPacking.Snorm8x4(new float4(tangent, source.Tangent.W < 0 ? -1 : 1)),
            Uv = source.Uv,
            Material = (uint)material | ((uint)MathF.Round(occlusion * 255) << 16),
            Wind = ScatterPacking.Unorm8x4(new float4(branch, leaf, phase, 0)),

        };

    }

    public void Dispose() {

        foreach (var texture in _textures) {

            texture.Dispose();

        }

        Vertices.Dispose();
        Indices.Dispose();
        Materials.Dispose();
        PrototypeBuffer.Dispose();
        RuleBuffer.Dispose();
        LayerBuffer.Dispose();
        Templates.Dispose();

        _device.DestroySampler(Sampler, null);

    }

    private struct Shape {

        public float3 Center;
        public float Radius;
        public float Height;

    }

    private sealed record LoadedModel(ScatterPart[] Parts, Shape Shape);

}
