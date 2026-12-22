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

    // x alpha mask enabled, y double sided.
    public float4 Flags;

    // Authored finish over the material: x clear coat, y its roughness, z anisotropy, w soot.
    public float4 Layers;

    // x weathering, y frost.
    public float4 Wear;

}

// GPU copies of every model in a ModelCatalog, plus each definition's placement (orientation and fit).
public sealed class ModelLibrary : IDisposable {

    public const int MaterialTextureCount = 5;

    // Spec maximum for minUniformBufferOffsetAlignment, so offsets are valid on every device.
    private const int MaterialStride = 256;

    private static readonly LogCategory Log = LogCategory.Make("Models");

    private readonly DeviceEx _device;

    private readonly List<GpuModel> _models = [];
    private readonly List<GpuTexture> _textures = [];

    private readonly Placement[] _placements;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorPool _pool;
    private readonly BufferEx _materials;

    private readonly GpuTexture _white;
    private readonly GpuTexture _whiteSrgb;
    private readonly GpuTexture _flatNormal;

    public ModelLibrary(VulkanContext context, GpuUploader uploader, ModelCatalog catalog, string modelsRoot) {

        _device = context.Device;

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

        var files = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var data = new List<ModelData>();
        var names = new List<string>();
        var finishes = SurfaceFinishes.Load(Path.Combine(modelsRoot, "surfaces.json"));

        _placements = new Placement[catalog.Count];

        for (var i = 0; i < catalog.Count; i++) {

            var definition = catalog[i];

            if (!files.TryGetValue(definition.File, out var index)) {

                var model = GltfModelLoader.Load(Path.Combine(modelsRoot, definition.File));

                Log.Info($"Loaded {definition.File}: {model.TriangleCount} triangles, {model.Materials.Length} materials, {model.Textures.Length} textures");

                index = data.Count;
                files[definition.File] = index;
                data.Add(model);
                names.Add(definition.File.Replace('\\', '/'));

            }

            _placements[i] = Placement.Create(data[index], definition, index);

        }

        var materialCount = 0;

        foreach (var model in data) {

            materialCount += model.Materials.Length;

        }

        _pool = Descriptors.CreatePool(_device, Math.Max(1, materialCount), [

            new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = Math.Max(1, materialCount) },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = Math.Max(1, materialCount * MaterialTextureCount) },

        ]);

        _materials = _device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "Materials",
            BufferSize = new ByteSize((nuint)(Math.Max(1, materialCount) * MaterialStride)),
            BufferUsage = VkBufferUsageFlags.UniformBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        var materialBase = 0;

        using (var mapped = _materials.Map()) {

            var bytes = mapped.AsSpan<byte>();

            for (var i = 0; i < data.Count; i++) {

                _models.Add(Upload(uploader, data[i], finishes, names[i], bytes, ref materialBase));

            }

        }

        uploader.Flush();

    }

    public VkDescriptorSetLayout MaterialLayout { get; }

    public int ModelCount => _models.Count;

    public int DrawCalls { get; private set; }

    public void ResetStats() => DrawCalls = 0;

    // A single tapered frustum slice extracted from a stage model along its local Y axis.
    public readonly record struct HullSlice(float Y0, float R0, float Y1, float R1);

    // Returns the placed model-space bounding box of a registered catalog entry (e.g. flaps, grid fins, legs).
    public bool TryGetBounds(int catalogIndex, out float3 min, out float3 max) {

        if ((uint)catalogIndex >= (uint)_placements.Length) {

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

        if ((uint)catalogIndex >= (uint)_placements.Length) {

            return [];

        }

        ref readonly var placement = ref _placements[catalogIndex];
        var model = _models[placement.Model].Data;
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

    private GpuModel Upload(GpuUploader uploader, ModelData model, SurfaceFinishes finishes, string file, Span<byte> materialBytes, ref int materialBase) {

        var textures = new GpuTexture[model.Textures.Length];

        for (var i = 0; i < textures.Length; i++) {

            var texture = model.Textures[i];

            textures[i] = new GpuTexture(uploader, texture.Name, texture.Pixels, texture.Width, texture.Height, texture.Srgb);
            _textures.Add(textures[i]);

        }

        var sets = new VkDescriptorSet[model.Materials.Length];
        var doubleSided = new bool[model.Materials.Length];

        for (var i = 0; i < model.Materials.Length; i++) {

            var material = model.Materials[i];
            var offset = (materialBase + i) * MaterialStride;
            var (layers, wear) = finishes.For(file, material.Name);

            MemoryMarshal.Write(materialBytes[offset..], new MaterialUniforms {

                BaseColor = material.BaseColor,
                Emissive = new float4(material.Emissive, material.NormalScale),
                Params = new float4(material.Metallic, material.Roughness, material.OcclusionStrength, material.AlphaCutoff),
                Flags = new float4(material.AlphaMode == AlphaMode.Mask ? 1 : 0, material.DoubleSided ? 1 : 0, 0, 0),
                Layers = layers,
                Wear = wear,

            });

            var set = Descriptors.Allocate(_device, _pool, MaterialLayout);

            WriteMaterialBuffer(set, offset);

            Descriptors.WriteImage(_device, set, 1, Pick(textures, material.BaseColorTexture, _whiteSrgb), _sampler);
            Descriptors.WriteImage(_device, set, 2, Pick(textures, material.MetallicRoughnessTexture, _white), _sampler);
            Descriptors.WriteImage(_device, set, 3, Pick(textures, material.NormalTexture, _flatNormal), _sampler);
            Descriptors.WriteImage(_device, set, 4, Pick(textures, material.OcclusionTexture, _white), _sampler);
            Descriptors.WriteImage(_device, set, 5, Pick(textures, material.EmissiveTexture, _whiteSrgb), _sampler);

            sets[i] = set;
            doubleSided[i] = material.DoubleSided;

        }

        materialBase += model.Materials.Length;

        var vertices = uploader.CreateDeviceBuffer(model.Name + ".Vertices", model.Vertices.AsSpan(), VkBufferUsageFlags.VertexBufferBit);
        var indices = uploader.CreateDeviceBuffer(model.Name + ".Indices", model.Indices.AsSpan(), VkBufferUsageFlags.IndexBufferBit);

        return new GpuModel(model, vertices, indices, sets, doubleSided);

    }

    private static VkImageView Pick(GpuTexture[] textures, int index, GpuTexture fallback) => index >= 0 ? textures[index].View : fallback.View;

    private unsafe void WriteMaterialBuffer(VkDescriptorSet set, int offset) {

        var info = new VkDescriptorBufferInfo { Buffer = _materials.VkBuffer, Offset = new ByteSize64((ulong)offset), Range = ByteSize.Of<MaterialUniforms>() };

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

        ref readonly var placement = ref _placements[definition];

        return frustum.Intersects(float3.Transform(placement.Center, entity), placement.Radius);

    }

    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, VkPipeline single, VkPipeline both, VkPipeline cutout, int definition, int3 skin, in float4x4 entity, in float4x4 previousEntity, in Frustum frustum, bool depthOnly, int cascade) {

        ref readonly var placement = ref _placements[definition];

        if (!frustum.Intersects(float3.Transform(placement.Center, entity), placement.Radius)) {

            return;

        }

        var model = _models[placement.Model];
        var source = model.Data;

        model.Bind(cmd);

        var boundMaterial = -1;
        var boundPipeline = -1;
        var part = 0;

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

            var mesh = source.Meshes[source.Instances[i].Mesh];
            var pushed = false;

            for (var p = mesh.FirstPrimitive; p < mesh.FirstPrimitive + mesh.PrimitiveCount; p++) {

                var bounds = placement.Parts[part++];

                if (!frustum.Intersects(float3.Transform(new float3(bounds.X, bounds.Y, bounds.Z), entity), bounds.W)) {

                    continue;

                }

                if (!pushed) {

                    cmd.PushConstants(layout, VkShaderStageFlags.VertexBit, ByteSize.Zero, push);
                    pushed = true;

                }

                var primitive = source.Primitives[p];

                var pipeline = depthOnly && source.Materials[primitive.Material].AlphaMode == AlphaMode.Mask
                    ? 2 : model.DoubleSided[primitive.Material] ? 1 : 0;

                if (pipeline != boundPipeline) {

                    cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline == 2 ? cutout : pipeline == 1 ? both : single);
                    boundPipeline = pipeline;

                }

                if (primitive.Material != boundMaterial) {

                    cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, layout, 1, model.Sets[primitive.Material], []);
                    boundMaterial = primitive.Material;

                }

                cmd.DrawIndexed(primitive.IndexCount, 1, primitive.FirstIndex, 0, 0);
                DrawCalls++;

            }

        }

    }

    public void Dispose() {

        foreach (var model in _models) {

            model.Dispose();

        }

        foreach (var texture in _textures) {

            texture.Dispose();

        }

        _white.Dispose();
        _whiteSrgb.Dispose();
        _flatNormal.Dispose();
        _materials.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(MaterialLayout, null);
        _device.DestroySampler(_sampler, null);

    }

    private sealed class GpuModel : IDisposable {

        private readonly BufferEx _vertices;
        private readonly BufferEx _indices;

        public GpuModel(ModelData data, BufferEx vertices, BufferEx indices, VkDescriptorSet[] sets, bool[] doubleSided) {

            Data = data;
            Sets = sets;
            DoubleSided = doubleSided;

            _vertices = vertices;
            _indices = indices;

        }

        public ModelData Data { get; }

        public VkDescriptorSet[] Sets { get; }

        public bool[] DoubleSided { get; }

        public void Bind(CommandBuffer cmd) {

            cmd.BindVertexBuffer(0, _vertices.VkBuffer);
            cmd.BindIndexBuffer(_indices.VkBuffer, ByteSize.Zero, VkIndexType.UInt32);

        }

        public void Dispose() {

            _vertices.Dispose();
            _indices.Dispose();

        }

    }

    // Per-instance model-space matrices with the definition's orientation and fit baked in.
    private readonly struct Placement {

        public readonly int Model;
        public readonly float3 Min;
        public readonly float3 Max;
        public readonly float3 Center;
        public readonly float Radius;

        public readonly float4x4[] Locals;
        public readonly float4x4[] Normals;

        // Bounding sphere of each instance's primitives, in draw order.
        public readonly float4[] Parts;

        private Placement(int model, float4x4[] locals, float4x4[] normals, float4[] parts, float3 min, float3 max) {

            Model = model;
            Min = min;
            Max = max;
            Center = (min + max) * 0.5f;
            Radius = (max - min).Length() * 0.5f;
            Locals = locals;
            Normals = normals;
            Parts = parts;

        }

        public static Placement Create(ModelData model, ModelDefinition definition, int index) {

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

            var placement = FitMatrix(definition, min, max) * float4x4.CreateTranslation(SpaceMath.ToFloat(definition.Offset));
            var fit = rotation * placement;
            var locals = new float4x4[model.Instances.Length];
            var normals = new float4x4[model.Instances.Length];

            for (var i = 0; i < locals.Length; i++) {

                locals[i] = model.Instances[i].Transform * fit;

                float4x4.Invert(locals[i], out var inverse);

                normals[i] = float4x4.Transpose(inverse);

            }

            return new Placement(index, locals, normals, BoundParts(model, locals), float3.Transform(min, placement), float3.Transform(max, placement));

        }

        private static float4[] BoundParts(ModelData model, float4x4[] locals) {

            var parts = new List<float4>();

            for (var i = 0; i < locals.Length; i++) {

                var mesh = model.Meshes[model.Instances[i].Mesh];

                foreach (var primitive in model.Primitives.AsSpan(mesh.FirstPrimitive, mesh.PrimitiveCount)) {

                    var min = new float3(float.MaxValue);
                    var max = new float3(float.MinValue);

                    foreach (var index in model.Indices.AsSpan(primitive.FirstIndex, primitive.IndexCount)) {

                        var position = float3.Transform(model.Vertices[index].Position, locals[i]);

                        min = float3.Min(min, position);
                        max = float3.Max(max, position);

                    }

                    parts.Add(new float4((min + max) * 0.5f, (max - min).Length() * 0.5f));

                }

            }

            return [.. parts];

        }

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
