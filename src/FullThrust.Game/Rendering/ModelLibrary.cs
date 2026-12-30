using System.Runtime.InteropServices;
using Brutal;
using Brutal.Logging;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Assets;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering.Lighting;

namespace FullThrust.Game.Rendering;

// Mirrors the Material block in Shaders/mesh.frag.
[StructLayout(LayoutKind.Sequential)]
public struct MaterialUniforms {

    public float4 BaseColor;

    // w is the normal map scale.
    public float4 Emissive;

    // metallic, roughness, occlusion strength, alpha cutoff.
    public float4 Params;

    // x alpha mask enabled, y double sided, z laid with a texture whose repeats are hidden.
    public float4 Flags;

    // Authored finish over the material: x clear coat, y its roughness, z anisotropy, w soot.
    public float4 Layers;

    // x weathering, y frost, z hexagonal tiles across the texture.
    public float4 Wear;

}

// GPU copies of the models a ModelCatalog lists, plus each definition's placement (orientation and fit). Those of a vehicle come and go with it.
public sealed partial class ModelLibrary : IDisposable {

    public const int MaterialTextureCount = 5;

    // Spec maximum for minUniformBufferOffsetAlignment, so offsets are valid on every device.
    private const int MaterialStride = 256;

    private static readonly LogCategory Log = LogCategory.Make("Models");

    // Models worked out off the main thread, waiting to go to the GPU.
    public sealed class Batch {

        internal readonly List<(string File, CookedModel Model)> Cooked = [];
        internal readonly List<(int Definition, Placement Placement, string File)> Placed = [];

        // The files each is made from: itself, or the pieces of a hull.
        internal readonly Dictionary<string, string[]> Sources = new(StringComparer.OrdinalIgnoreCase);

    }

    private readonly DeviceEx _device;
    private readonly GpuUploader _uploader;
    private readonly ModelCatalog _catalog;
    private readonly string _root;
    private readonly SurfaceFinishes _finishes;

    private readonly Dictionary<string, GpuModel> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SharedTexture> _textures = [];

    // By definition; empty where a model is not loaded or there is nothing to show for it.
    private Placement[] _placements = [];

    private readonly VkSampler _sampler;

    private readonly GpuTexture _white;
    private readonly GpuTexture _whiteSrgb;
    private readonly GpuTexture _flatNormal;

    public ModelLibrary(VulkanContext context, GpuUploader uploader, ModelCatalog catalog, string modelsRoot) {

        _device = context.Device;
        _uploader = uploader;
        _catalog = catalog;
        _root = modelsRoot;
        _finishes = SurfaceFinishes.Load(Path.Combine(modelsRoot, "surfaces.json"));

        MaterialLayout = Descriptors.CreateLayout(_device, [

            Descriptors.Binding(0, VkDescriptorType.UniformBuffer, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(3, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(5, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _sampler = CreateSampler(context);

        _white = new GpuTexture(uploader, "White", [255, 255, 255, 255], 1, 1, srgb: false);
        _whiteSrgb = new GpuTexture(uploader, "WhiteSrgb", [255, 255, 255, 255], 1, 1, srgb: true);
        _flatNormal = new GpuTexture(uploader, "FlatNormal", [128, 128, 255, 255], 1, 1, srgb: false);

    }

    public VkDescriptorSetLayout MaterialLayout { get; }

    public int ModelCount => _models.Count;

    public int DrawCalls { get; private set; }

    public long Triangles { get; private set; }

    // Reads and fits whichever of these definitions' models are not loaded yet; safe off the main thread while nothing else loads.
    public Batch Prepare(IReadOnlyList<ModelDefinition> definitions, Action<double>? progress = null) {

        var batch = new Batch();
        var files = definitions.Where(d => !_models.ContainsKey(d.File)).GroupBy(d => d.File, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        var cooked = new CookedModel[files.Count];
        var read = 0;

        // Cooking a model from scratch holds all its images at once, so only a few go together.
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => {

            cooked[i] = ModelCooker.Load(files[i], _root);
            progress?.Invoke(Interlocked.Increment(ref read) / (double)files.Count);

        });

        for (var i = 0; i < files.Count; i++) {

            batch.Cooked.Add((files[i].File, cooked[i]));

        }

        var placed = new Placement[definitions.Count];

        Parallel.For(0, definitions.Count, i => {

            var fresh = files.FindIndex(f => string.Equals(f.File, definitions[i].File, StringComparison.OrdinalIgnoreCase));
            var model = fresh >= 0 ? cooked[fresh] : _models[definitions[i].File].Cooked;

            placed[i] = Placement.Create(model, definitions[i]);

        });

        for (var i = 0; i < definitions.Count; i++) {

            batch.Placed.Add((definitions[i].Index, placed[i], definitions[i].File));
            batch.Sources[definitions[i].File] = definitions[i].Pieces?.Select(p => p.Model ?? $"skins/{p.Finish}.glb").ToArray() ?? [definitions[i].File];

        }

        return batch;

    }

    // Sends a batch to the GPU; between frames, as it waits for the copies.
    public void Load(Batch batch) {

        foreach (var (file, cooked) in batch.Cooked) {

            if (!_models.ContainsKey(file)) {

                _models[file] = Upload(cooked, file, batch.Sources[file]);

                Log.Info($"Loaded {file}: {cooked.Model.TriangleCount} triangles, {cooked.Model.Materials.Length} materials, {cooked.Textures.Length} textures, {cooked.Parts.Length} parts");

            }

        }

        _uploader.Flush();

        if (_placements.Length < _catalog.Count) {

            Array.Resize(ref _placements, _catalog.Count);

        }

        foreach (var (definition, placement, file) in batch.Placed) {

            _placements[definition] = placement with { Model = _models.GetValueOrDefault(file) };

        }

    }

    // Frees what these definitions alone needed; the caller makes sure that nothing draws them any more and that the GPU is idle.
    public void Unload(IReadOnlyList<ModelDefinition> definitions) {

        foreach (var definition in definitions) {

            if (definition.Index < _placements.Length) {

                _placements[definition.Index] = default;

            }

        }

        SweepShards();

        var used = _placements.Where(p => p.Model is not null).Select(p => p.Model!).ToHashSet();

        foreach (var (file, model) in _models.Where(m => !used.Contains(m.Value)).ToList()) {

            foreach (var texture in model.Cooked.Textures) {

                if (--_textures[texture.Key].Users == 0) {

                    _textures[texture.Key].Texture.Dispose();
                    _textures.Remove(texture.Key);

                }

            }

            model.Dispose();
            _models.Remove(file);

        }

    }

    public void ResetStats() {

        DrawCalls = 0;
        Triangles = 0;

    }

    // A single tapered frustum slice extracted from a stage model along its local Y axis.
    public readonly record struct HullSlice(float Y0, float R0, float Y1, float R1);

    // Returns the placed model-space bounding box of a registered catalog entry (e.g. flaps, grid fins, legs).
    public bool TryGetBounds(int catalogIndex, out float3 min, out float3 max) {

        if (FindShard(catalogIndex) is { } shard) {

            (min, max) = (shard.Min, shard.Max);

            return true;

        }

        if ((uint)catalogIndex >= (uint)_placements.Length || _placements[catalogIndex].Model is null) {

            min = float3.Zero;
            max = float3.Zero;

            return false;

        }

        ref readonly var p = ref _placements[catalogIndex];

        min = p.Min;
        max = p.Max;

        return true;

    }

    // Extracts a compact, accurate piecewise-linear axis-of-revolution profile from a loaded mesh's actual vertices
    // (capturing curved ogive nosecones, interstage tapers, skirts, and hot-stage rings automatically for any vehicle).
    public HullSlice[] BuildAxisProfile(int catalogIndex, int maxSegments = 7) {

        if ((uint)catalogIndex >= (uint)_placements.Length || _placements[catalogIndex].Model is null) {

            return [];

        }

        ref readonly var placement = ref _placements[catalogIndex];
        var model = placement.Model!.Data;
        var minY = placement.Min.Y;
        var maxY = placement.Max.Y;
        var spanY = maxY - minY;

        if (spanY < 0.05f || model.Vertices.Length == 0) {

            return [];

        }

        const int Bins = 32;
        const int Sectors = 8;

        var sectorMax = new float[Bins * Sectors];

        for (var inst = 0; inst < model.Instances.Length; inst++) {

            var transform = placement.Locals[inst];
            var mesh = model.Meshes[model.Instances[inst].Mesh];

            for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                var primitive = model.Primitives[p];

                for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i++) {

                    var v = float3.Transform(model.Vertices[model.Indices[i]].Position, transform);
                    var r = MathF.Sqrt(v.X * v.X + v.Z * v.Z);
                    var bin = Math.Clamp((int)((v.Y - minY) / spanY * Bins), 0, Bins - 1);
                    var angle = MathF.Atan2(v.Z, v.X) + MathF.PI;
                    var sector = Math.Clamp((int)(angle / (2.0f * MathF.PI) * Sectors), 0, Sectors - 1);
                    var slot = bin * Sectors + sector;

                    if (r > sectorMax[slot]) {

                        sectorMax[slot] = r;

                    }

                }

            }

        }

        // Compute one clean radius per vertical station using the 75th-percentile occupied sector
        // so symmetric hulls (cylinders, ogives, rings) stay accurate without localized raceways/antennae bloating them.
        var stationsY = new float[Bins + 1];
        var stationsR = new float[Bins + 1];
        var hasData = new bool[Bins];
        Span<float> occupied = stackalloc float[Sectors];

        for (var b = 0; b < Bins; b++) {

            var count = 0;

            for (var s = 0; s < Sectors; s++) {

                var r = sectorMax[b * Sectors + s];

                if (r > 1e-3f) {

                    occupied[count++] = r;

                }

            }

            if (count == 0) {

                continue;

            }

            occupied[..count].Sort();

            var pick = Math.Min((int)(count * 0.75f), count - 1);

            stationsR[b] = occupied[pick];
            hasData[b] = true;

        }

        // Fill any sparse/empty bins smoothly from neighbouring stations.
        for (var b = 0; b < Bins; b++) {

            if (hasData[b]) {

                continue;

            }

            var prev = b - 1;
            var next = b + 1;

            while (prev >= 0 && !hasData[prev]) {

                prev--;

            }

            while (next < Bins && !hasData[next]) {

                next++;

            }

            if (prev >= 0 && next < Bins) {

                var f = (float)(b - prev) / (next - prev);

                stationsR[b] = float.Lerp(stationsR[prev], stationsR[next], f);

            } else if (prev >= 0) {

                stationsR[b] = stationsR[prev];

            } else if (next < Bins) {

                stationsR[b] = stationsR[next];

            }

        }

        var maxRadius = 0.0f;

        for (var b = 0; b < Bins; b++) {

            stationsY[b] = minY + (b + 0.5f) / Bins * spanY;
            maxRadius = MathF.Max(maxRadius, stationsR[b]);

        }

        // Anchor endpoints strictly to [minY, maxY] so the frustum stack spans the full mesh height.
        stationsY[0] = minY;
        stationsY[Bins] = maxY;
        stationsR[Bins] = stationsR[Bins - 1];

        if (maxRadius < 0.05f) {

            return [];

        }

        // Simplify the 33-point profile via iterative vertex selection (Ramer-Douglas-Peucker) up to maxSegments.
        var keep = new bool[Bins + 1];

        keep[0] = true;
        keep[Bins] = true;

        var tolerance = MathF.Max(maxRadius * 0.032f, 0.12f);
        var keptCount = 2;
        var targetVertices = Math.Max(maxSegments + 1, 2);

        while (keptCount < targetVertices) {

            var bestIndex = -1;
            var bestError = tolerance;
            var segStart = 0;

            for (var i = 1; i <= Bins; i++) {

                if (!keep[i]) {

                    continue;

                }

                var y0 = stationsY[segStart];
                var r0 = stationsR[segStart];
                var dy = MathF.Max(stationsY[i] - y0, 1e-5f);
                var dr = stationsR[i] - r0;

                for (var k = segStart + 1; k < i; k++) {

                    var interpR = r0 + dr * ((stationsY[k] - y0) / dy);
                    var err = MathF.Abs(stationsR[k] - interpR);

                    if (err > bestError) {

                        bestError = err;
                        bestIndex = k;

                    }

                }

                segStart = i;

            }

            if (bestIndex < 0) {

                break;

            }

            keep[bestIndex] = true;
            keptCount++;

        }

        var slices = new List<HullSlice>(keptCount - 1);
        var last = 0;

        for (var i = 1; i <= Bins; i++) {

            if (!keep[i]) {

                continue;

            }

            var y0 = stationsY[last];
            var y1 = stationsY[i];

            if (y1 - y0 >= 0.05f) {

                slices.Add(new HullSlice(y0, MathF.Max(stationsR[last], 0.15f), y1, MathF.Max(stationsR[i], 0.15f)));

            }

            last = i;

        }

        return [.. slices];

    }

    private GpuModel Upload(CookedModel cooked, string file, string[] sources) {

        var model = cooked.Model;
        var count = Math.Max(1, model.Materials.Length);

        var pool = Descriptors.CreatePool(_device, count, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = count },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = count * MaterialTextureCount },

        ]);

        var materials = _device.CreateBuffer(new BufferEx.CreateInfo {

            Name = model.Name + ".Materials",
            BufferSize = new ByteSize((nuint)(count * MaterialStride)),
            BufferUsage = VkBufferUsageFlags.UniformBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        var textures = new GpuTexture[cooked.Textures.Length];

        for (var i = 0; i < textures.Length; i++) {

            var texture = cooked.Textures[i];

            if (!_textures.TryGetValue(texture.Key, out var shared)) {

                _textures[texture.Key] = shared = new SharedTexture(new GpuTexture(_uploader, texture));

            }

            shared.Users++;
            textures[i] = shared.Texture;

        }

        var sets = new VkDescriptorSet[model.Materials.Length];
        var doubleSided = new bool[model.Materials.Length];

        using var mapped = materials.Map();

        var bytes = mapped.AsSpan<byte>();

        for (var i = 0; i < model.Materials.Length; i++) {

            var material = model.Materials[i];
            var offset = i * MaterialStride;
            var (layers, wear, laid) = _finishes.For(sources, material.Name);

            MemoryMarshal.Write(bytes[offset..], new MaterialUniforms {

                BaseColor = material.BaseColor,
                Emissive = new float4(material.Emissive, material.NormalScale),
                Params = new float4(material.Metallic, material.Roughness, material.OcclusionStrength, material.AlphaCutoff),
                Flags = new float4(material.AlphaMode == AlphaMode.Mask ? 1 : 0, material.DoubleSided ? 1 : 0, laid ? 1 : 0, 0),
                Layers = layers,
                Wear = wear,

            });

            var set = Descriptors.Allocate(_device, pool, MaterialLayout);

            WriteMaterialBuffer(set, materials, offset);

            Descriptors.WriteImage(_device, set, 1, Pick(textures, material.BaseColorTexture, _whiteSrgb), _sampler);
            Descriptors.WriteImage(_device, set, 2, Pick(textures, material.MetallicRoughnessTexture, _white), _sampler);
            Descriptors.WriteImage(_device, set, 3, Pick(textures, material.NormalTexture, _flatNormal), _sampler);
            Descriptors.WriteImage(_device, set, 4, Pick(textures, material.OcclusionTexture, _white), _sampler);
            Descriptors.WriteImage(_device, set, 5, Pick(textures, material.EmissiveTexture, _whiteSrgb), _sampler);

            sets[i] = set;
            doubleSided[i] = material.DoubleSided;

        }

        var vertices = _uploader.CreateDeviceBuffer(model.Name + ".Vertices", model.Vertices.AsSpan(), VkBufferUsageFlags.VertexBufferBit);
        var indices = _uploader.CreateDeviceBuffer(model.Name + ".Indices", model.Indices.AsSpan(), VkBufferUsageFlags.IndexBufferBit);

        return new GpuModel(_device, cooked, vertices, indices, materials, pool, sets, doubleSided);

    }

    private static VkImageView Pick(GpuTexture[] textures, int index, GpuTexture fallback) => index >= 0 ? textures[index].View : fallback.View;

    private unsafe void WriteMaterialBuffer(VkDescriptorSet set, BufferEx materials, int offset) {

        var info = new VkDescriptorBufferInfo { Buffer = materials.VkBuffer, Offset = new ByteSize64((ulong)offset), Range = ByteSize.Of<MaterialUniforms>() };

        _device.UpdateDescriptorSets([

            new VkWriteDescriptorSet {

                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.UniformBuffer,
                BufferInfo = &info,

            },

        ], []);

    }

    private static VkSampler CreateSampler(VulkanContext context) {

        var anisotropy = context.SamplerAnisotropy;

        return context.Device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.Repeat,
            AddressModeW = VkSamplerAddressMode.Repeat,
            AnisotropyEnable = anisotropy > 1,
            MaxAnisotropy = anisotropy,
            MipLodBias = VulkanContext.MaterialLodBias,
            MaxLod = 32,

        }, null);

    }

    // Records every instance of a catalog model; entity is the render-local placement of its owner.
    public bool InView(int definition, in float4x4 entity, in Frustum frustum) {

        if (FindShard(definition) is { } shard) {

            return frustum.Intersects(float3.Transform(shard.Center, entity), shard.Radius);

        }

        if ((uint)definition >= (uint)_placements.Length) {

            return false;

        }

        ref readonly var placement = ref _placements[definition];

        return placement.Model is not null && frustum.Intersects(float3.Transform(placement.Center, entity), placement.Radius);

    }

    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, VkPipeline single, VkPipeline both, VkPipeline cutout, int definition, int3 skin, in float4x4 entity, in float4x4 previousEntity, in Frustum frustum, in ViewDetail detail, bool depthOnly, int cascade) {

        if (FindShard(definition) is { } shard) {

            DrawShard(cmd, layout, both, cutout, shard, skin, entity, previousEntity, frustum, detail, depthOnly, cascade);

            return;

        }

        if ((uint)definition >= (uint)_placements.Length) {

            return;

        }

        ref readonly var placement = ref _placements[definition];

        if (placement.Model is not { } model) {

            return;

        }

        var middle = float3.Transform(placement.Center, entity);

        if (!frustum.Intersects(middle, placement.Radius) || placement.Radius * 2 < detail.Allowance(middle, placement.Radius)) {

            return;

        }

        var source = model.Data;

        model.Bind(cmd);

        var boundMaterial = -1;
        var boundPipeline = -1;
        var bound = 0;

        for (var i = 0; i < placement.Locals.Length; i++) {

            var world = placement.Locals[i] * entity;
            var before = placement.Locals[i] * previousEntity;

            var push = new MeshPush {

                Model = world,
                Previous0 = new float4(before.X.X, before.Y.X, before.Z.X, before.W.X),
                Previous1 = new float4(before.X.Y, before.Y.Y, before.Z.Y, before.W.Y),
                Previous2 = new float4(before.X.Z, before.Y.Z, before.Z.Z, before.W.Z),

                View = new int4(cascade, skin.X, skin.Y, skin.Z),

            };

            var range = model.MeshParts[source.Instances[i].Mesh];
            var scale = placement.Scales[i];

            var pushed = false;
            var runMaterial = -1;
            var runFirst = 0;
            var runCount = 0;

            // One turn past the end draws the last run.
            for (var p = range.First; p <= range.First + range.Count; p++) {

                var material = -1;
                var level = default(PartLevel);

                if (p < range.First + range.Count) {

                    var sphere = placement.Parts[bound++];
                    var center = float3.Transform(new float3(sphere.X, sphere.Y, sphere.Z), entity);

                    if (!frustum.Intersects(center, sphere.W)) {

                        continue;

                    }

                    var allowance = detail.Allowance(center, sphere.W);

                    if (sphere.W * 2 < allowance) {

                        continue;

                    }

                    ref readonly var part = ref model.Parts[p];

                    level = model.Levels[part.FirstLevel];

                    for (var l = part.LevelCount - 1; l > 0; l--) {

                        if (model.Levels[part.FirstLevel + l].Error * scale <= allowance) {

                            level = model.Levels[part.FirstLevel + l];
                            break;

                        }

                    }

                    if (level.IndexCount == 0) {

                        continue;

                    }

                    material = part.Material;

                    // Neighbours at one level lie next to each other in the index buffer and draw together.
                    if (material == runMaterial && level.FirstIndex == runFirst + runCount) {

                        runCount += level.IndexCount;
                        continue;

                    }

                }

                if (runCount > 0) {

                    if (!pushed) {

                        cmd.PushConstants(layout, VkShaderStageFlags.VertexBit, ByteSize.Zero, push);
                        pushed = true;

                    }

                    var pipeline = depthOnly && source.Materials[runMaterial].AlphaMode == AlphaMode.Mask
                        ? 2 : model.DoubleSided[runMaterial] ? 1 : 0;

                    if (pipeline != boundPipeline) {

                        cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline == 2 ? cutout : pipeline == 1 ? both : single);
                        boundPipeline = pipeline;

                    }

                    if (runMaterial != boundMaterial && (!depthOnly || pipeline == 2)) {

                        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, layout, 1, model.Sets[runMaterial], []);
                        boundMaterial = runMaterial;

                    }

                    cmd.DrawIndexed(runCount, 1, runFirst, 0, 0);

                    DrawCalls++;
                    Triangles += runCount / 3;

                }

                (runMaterial, runFirst, runCount) = (material, level.FirstIndex, level.IndexCount);

            }

        }

    }

    public void Dispose() {

        foreach (var set in _cut.Values) {

            set.Vertices?.Dispose();
            set.Indices?.Dispose();

        }

        foreach (var model in _models.Values) {

            model.Dispose();

        }

        foreach (var shared in _textures.Values) {

            shared.Texture.Dispose();

        }

        _white.Dispose();
        _whiteSrgb.Dispose();
        _flatNormal.Dispose();

        _device.DestroyDescriptorSetLayout(MaterialLayout, null);
        _device.DestroySampler(_sampler, null);

    }

    // A texture and how many models draw with it.
    private sealed class SharedTexture(GpuTexture texture) {

        public GpuTexture Texture => texture;

        public int Users;

    }

    internal sealed class GpuModel : IDisposable {

        private readonly DeviceEx _device;
        private readonly BufferEx _vertices;
        private readonly BufferEx _indices;
        private readonly BufferEx _materials;
        private readonly VkDescriptorPool _pool;

        public GpuModel(DeviceEx device, CookedModel cooked, BufferEx vertices, BufferEx indices, BufferEx materials, VkDescriptorPool pool, VkDescriptorSet[] sets, bool[] doubleSided) {

            Cooked = cooked;
            Data = cooked.Model;
            Parts = cooked.Parts;
            Levels = cooked.Levels;
            MeshParts = cooked.MeshParts;
            Sets = sets;
            DoubleSided = doubleSided;

            _device = device;
            _vertices = vertices;
            _indices = indices;
            _materials = materials;
            _pool = pool;

        }

        public CookedModel Cooked { get; }

        public ModelData Data { get; }

        public MeshPart[] Parts { get; }
        public PartLevel[] Levels { get; }
        public PartRange[] MeshParts { get; }

        public VkDescriptorSet[] Sets { get; }

        public bool[] DoubleSided { get; }

        public void Bind(CommandBuffer cmd) {

            cmd.BindVertexBuffer(0, _vertices.VkBuffer);
            cmd.BindIndexBuffer(_indices.VkBuffer, ByteSize.Zero, VkIndexType.UInt32);

        }

        public void Dispose() {

            _vertices.Dispose();
            _indices.Dispose();
            _materials.Dispose();
            _device.DestroyDescriptorPool(_pool, null);

        }

    }

    // Per-instance model-space matrices with the definition's orientation and fit baked in.
    internal readonly struct Placement {

        public GpuModel? Model { get; init; }

        public readonly float3 Min;
        public readonly float3 Max;
        public readonly float3 Center;
        public readonly float Radius;

        public readonly float4x4[] Locals;

        // The most each instance's matrix stretches a length.
        public readonly float[] Scales;

        // Bounding sphere of each instance's parts, in draw order.
        public readonly float4[] Parts;

        private Placement(float4x4[] locals, float[] scales, float4[] parts, float3 min, float3 max) {

            Min = min;
            Max = max;
            Center = (min + max) * 0.5f;
            Radius = (max - min).Length() * 0.5f;
            Locals = locals;
            Scales = scales;
            Parts = parts;

        }

        public static Placement Create(CookedModel cooked, ModelDefinition definition) {

            var model = cooked.Model;
            var radians = definition.RotationDeg * (Math.PI / 180);
            var rotation = float4x4.CreateRotationX((float)radians.X) * float4x4.CreateRotationY((float)radians.Y) * float4x4.CreateRotationZ((float)radians.Z);

            var min = new float3(float.MaxValue);
            var max = new float3(float.MinValue);

            foreach (var instance in model.Instances) {

                var transform = instance.Transform * rotation;
                var mesh = model.Meshes[instance.Mesh];

                for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                    var primitive = model.Primitives[p];

                    for (var i = primitive.FirstIndex; i < primitive.FirstIndex + primitive.IndexCount; i++) {

                        var position = float3.Transform(model.Vertices[model.Indices[i]].Position, transform);

                        min = float3.Min(min, position);
                        max = float3.Max(max, position);

                    }

                }

            }

            var placement = FitMatrix(definition, min, max) * float4x4.CreateScale(SpaceMath.ToFloat(definition.Scale)) * float4x4.CreateTranslation(SpaceMath.ToFloat(definition.Offset));
            var fit = rotation * placement;
            var locals = new float4x4[model.Instances.Length];
            var scales = new float[model.Instances.Length];
            var parts = new List<float4>();

            for (var i = 0; i < locals.Length; i++) {

                var local = model.Instances[i].Transform * fit;
                var range = cooked.MeshParts[model.Instances[i].Mesh];

                locals[i] = local;
                scales[i] = MathF.Max(Stretch(float3.UnitX, local), MathF.Max(Stretch(float3.UnitY, local), Stretch(float3.UnitZ, local)));

                foreach (var part in cooked.Parts.AsSpan(range.First, range.Count)) {

                    parts.Add(new float4(float3.Transform(part.Center, local), part.Radius * scales[i]));

                }

            }

            return new Placement(locals, scales, [.. parts], float3.Transform(min, placement), float3.Transform(max, placement));

        }

        private static float Stretch(float3 axis, in float4x4 matrix) => (float3.Transform(axis, matrix) - float3.Transform(float3.Zero, matrix)).Length();

        private static float4x4 FitMatrix(ModelDefinition definition, float3 min, float3 max) {

            if (definition.Fit == ModelFit.None) {

                return float4x4.Identity;

            }

            var size = float3.Max(max - min, new float3(1e-6f));
            var center = (min + max) * 0.5f;
            var target = SpaceMath.ToFloat(definition.FitSize);
            var ratio = target / size;

            var scale = definition.Fit switch {

                ModelFit.Stretch => ratio,
                ModelFit.Length => new float3(ratio.Y),
                _ => new float3(MathF.Min(ratio.X, MathF.Min(ratio.Y, ratio.Z))),

            };

            return float4x4.CreateTranslation(-center) * float4x4.CreateScale(scale);

        }

    }

}

[StructLayout(LayoutKind.Sequential)]
public struct MeshPush {

    public float4x4 Model;

    // Rows of last frame's model matrix, in last frame's render-local space.
    public float4 Previous0;
    public float4 Previous1;
    public float4 Previous2;

    // x: shadow cascade the depth-only shaders project into, yzw: the instance's skin.
    public int4 View;

}
