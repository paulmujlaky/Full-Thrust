using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Flight;
using FullThrust.Core.Scatter;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Game.Rendering;
using FullThrust.Game.Rendering.Weather;
using FullThrust.Game.Terrain;

namespace FullThrust.Game.Scatter;

// Plants, rocks and other ground clutter, laid out on the GPU per terrain chunk, culled per view and drawn indirectly.
public sealed class ScatterRenderer : IRenderPass, IFrameUploader, IDepthCaster {

    // Same as MaxBuckets in Shaders/scatter_common.glsl.
    public const int MaxBuckets = 4096;

    public const int PoolOrder = 22;

    public const int VisibleCapacity = 1 << 22;

    private const int SetBindings = 22;
    private const int TextureBinding = 18;
    private const int SharpBinding = 21;
    private const int CullGroup = 256;
    private const int CommandStride = 20;

    // Texels a side of an impostor every plant always has, and of those lent to the plants in view.
    private const int PlainFrame = 32;
    private const int SharpFrame = 128;
    private const int SharpLayers = 24;

    private readonly DeviceEx _device;
    private readonly TerrainRenderer _terrain;
    private readonly FloatingOrigin _origin;
    private readonly Camera _camera;
    private readonly ShadowMaps _shadows;

    private readonly ScatterLibrary _library;
    private readonly ImpostorBaker _plain;
    private readonly ImpostorBaker _sharp;
    private readonly ImpostorPool _sharpPool;
    private readonly ScatterPlanner _planner;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkSampler _linear;

    private readonly BufferEx _instances;
    private readonly BufferEx _visible;
    private readonly BufferEx _blockCounts;
    private readonly BufferEx _visibility;
    private readonly BufferEx _buckets;
    private readonly BufferEx _commands;

    private readonly FrameBuffers[] _frames = new FrameBuffers[Renderer.FramesInFlight];

    // What each set was last told of every texture.
    private readonly VkImageView[][] _bound = new VkImageView[Renderer.FramesInFlight][];

    private readonly ComputeKernel _generate;
    private readonly ComputeKernel _cull;
    private readonly ComputeKernel _prefix;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline[] _opaque = new VkPipeline[ScatterLibrary.ClassCount];
    private readonly VkPipeline[] _depth = new VkPipeline[ScatterLibrary.ClassCount];
    private readonly VkPipeline[] _shadow = new VkPipeline[ScatterLibrary.ClassCount];

    private readonly ScatterChunk[] _chunks;
    private readonly float[] _bodyHeight;
    private readonly Capsule[][] _clearings;

    private long _frame;
    private int _frameIndex;
    private int _blockCount;
    private int _viewCount;
    private bool _ready;
    private bool _enabled = true;
    private double _previousSeconds;

    // Metres across the smallest gusts.
    private const double LeastGust = 12;

    private readonly GroundWind _wind = new();
    private readonly ScatterWindData _still = new() { Speed = 0 };

    private double _windSeconds;

    public unsafe ScatterRenderer(VulkanContext context, GpuUploader uploader, ShaderLibrary shaders, Renderer renderer, TerrainRenderer terrain, ScatterCatalog catalog, FloatingOrigin origin, Camera camera, string modelsRoot) {

        _device = context.Device;
        _terrain = terrain;
        _origin = origin;
        _camera = camera;
        _shadows = renderer.Shadows;

        var device = _device;

        _library = new ScatterLibrary(context, uploader, catalog, modelsRoot);
        _planner = new ScatterPlanner(catalog, TerrainRenderer.SlotCount, PoolOrder, Renderer.FramesInFlight);
        _chunks = new ScatterChunk[TerrainRenderer.SlotCount];

        var maxBody = catalog.Bodies.Count == 0 ? 0 : catalog.Bodies.Max(b => b.Body) + 1;

        _bodyHeight = new float[maxBody];
        _clearings = new Capsule[maxBody][];

        foreach (var body in catalog.Bodies) {

            for (var l = body.FirstLayer; l < body.FirstLayer + body.LayerCount; l++) {

                _bodyHeight[body.Body] = MathF.Max(_bodyHeight[body.Body], catalog.Layers[l].MaxHeight);

            }

        }

        foreach (var body in terrain.Bodies) {

            if (body.Body.Index < maxBody) {

                _clearings[body.Body.Index] = Clearings(body);

            }

        }

        var all = VkShaderStageFlags.ComputeBit | VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;
        var bindings = new List<VkDescriptorSetLayoutBinding>();

        for (var i = 0; i < SetBindings; i++) {

            var sampled = i is 15 or 16 or TextureBinding or 19 or 20;

            bindings.Add(Descriptors.Binding(i, sampled ? VkDescriptorType.CombinedImageSampler : VkDescriptorType.StorageBuffer, all, i == TextureBinding ? ScatterLibrary.MaxTextures : 1));

        }

        _setLayout = Descriptors.CreateLayout(device, bindings.ToArray());

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 17 * Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = (4 + ScatterLibrary.MaxTextures) * Renderer.FramesInFlight },

        ]);

        _linear = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            MaxLod = 32,

        }, null);

        var poolCapacity = 1 << PoolOrder;
        var storage = VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit;

        _instances = DeviceBuffer("Scatter.Instances", poolCapacity * 32L, storage);
        _visibility = DeviceBuffer("Scatter.Visibility", poolCapacity * 4L, storage);
        _visible = DeviceBuffer("Scatter.Visible", VisibleCapacity * 8L, storage);
        _blockCounts = DeviceBuffer("Scatter.BlockCounts", TerrainRenderer.SlotCount * ScatterCatalog.MaxLayersPerBody * 4L, storage);
        _buckets = DeviceBuffer("Scatter.Buckets", MaxBuckets * 3 * 4L, storage | VkBufferUsageFlags.TransferSrcBit);
        _commands = DeviceBuffer("Scatter.Commands", Math.Max(1, _library.TemplateCount * ScatterViews.Count) * (long)CommandStride, storage | VkBufferUsageFlags.IndirectBufferBit);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _frames[i] = new FrameBuffers(device, i);
            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);

        }

        _plain = new ImpostorBaker(device, uploader, shaders, renderer.Frames.SetLayout, _setLayout, "Impostor", PlainFrame, _library.ImpostorCount);
        _sharp = new ImpostorBaker(device, uploader, shaders, renderer.Frames.SetLayout, _setLayout, "SharpImpostor", SharpFrame, SharpLayers);
        _sharpPool = new ImpostorPool(catalog.Prototypes.Count, SharpLayers);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            WriteShared(_sets[i]);
            BindTextures(i);
            WriteFrame(_sets[i], _frames[i]);

        }

        for (var p = 0; p < _library.ImpostorLayer.Length; p++) {

            if (_library.ImpostorLayer[p] >= 0) {

                _plain.Bake(uploader.Commands, _sets[0], _library, p, _library.ImpostorLayer[p]);

            }

        }

        uploader.Flush();

        var frameLayout = renderer.Frames.SetLayout;

        _generate = new ComputeKernel(device, shaders, "scatter_generate.comp", frameLayout, _setLayout, ByteSize.Of<int4>());
        _cull = new ComputeKernel(device, shaders, "scatter_cull.comp", frameLayout, _setLayout, ByteSize.Of<int4>());
        _prefix = new ComputeKernel(device, shaders, "scatter_prefix.comp", frameLayout, _setLayout, ByteSize.Of<int4>());

        _layout = device.CreatePipelineLayout([frameLayout, _setLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<ScatterDrawPush>() },

        ], null);

        CreatePipelines(shaders, renderer.SceneRenderPass, renderer.DepthRenderPass, renderer.ShadowRenderPass, renderer.AdaptiveShading);
        ShadeCanopy();

    }

    // Hands the terrain the reach of each body's trees, so forest beyond it is shaded as canopy.
    private void ShadeCanopy() {

        foreach (var body in _terrain.Bodies) {

            body.CanopyReach = 0;

        }

        if (!_enabled) {

            return;

        }

        var catalog = _library.Catalog;

        foreach (var entry in catalog.Bodies) {

            var reach = 0.0;

            for (var l = entry.FirstLayer; l < entry.FirstLayer + entry.LayerCount; l++) {

                var layer = catalog.Layers[l];

                if (layer.Start > 0) {

                    continue;

                }

                for (var r = layer.FirstRule; r < layer.FirstRule + layer.RuleCount; r++) {

                    if (catalog.Species[catalog.Rules[r].Species].Kind is ScatterKind.Tree or ScatterKind.Palm) {

                        reach = Math.Max(reach, layer.Range);

                    }

                }

            }

            foreach (var body in _terrain.Bodies) {

                if (body.Body.Index == entry.Body) {

                    body.CanopyReach = (float)reach;

                }

            }

        }

    }

    // Every terrain body that names a scatter file, relative to root.
    public static ScatterCatalog LoadCatalog(TerrainRenderer terrain, string root) {

        var sources = new List<(int Body, double Radius, ScatterFile File)>();

        foreach (var body in terrain.Bodies) {

            if (!string.IsNullOrWhiteSpace(body.Data.Scatter)) {

                sources.Add((body.Body.Index, body.Body.Radius, ScatterCatalog.LoadFile(Path.Combine(root, body.Data.Scatter))));

            }

        }

        return ScatterCatalog.Build(sources);

    }

    public string Name => "Scatter";

    public RenderStage Stage => RenderStage.Opaque;

    public bool Enabled {

        get => _enabled;

        set {

            _enabled = value;
            ShadeCanopy();

        }

    }

    public bool CastsDepth => Enabled && _ready;

    // Fraction of instances kept, from 0 to 1.
    public float DensityScale { get; set; } = 1;

    // Quality: grass and small plants cast into the first shadow cascade within SmallShadowDistance metres.
    public bool SmallPlantShadows { get; set; } = true;

    public float SmallShadowDistance { get; set; } = 30;

    // Multiplies every mesh level's switch distance.
    public float LodScale { get; set; } = 1;

    // Wall-clock seconds for wind, so animation stays calm under time warp.
    public double Seconds { get; set; }

    public WeatherSystem? Weather { get; set; }

    // Every plant in view is as sharp as it gets.
    public bool PlantsSettled { get; private set; }

    public ScatterLibrary Library => _library;

    public ScatterPlanner Planner => _planner;

    public int ActiveBlocks => _blockCount;

    public int Generations { get; private set; }

    public long CullThreads { get; private set; }

    private BufferEx DeviceBuffer(string name, long bytes, VkBufferUsageFlags usage) {

        return _device.CreateBuffer(new BufferEx.CreateInfo {

            Name = name,
            BufferSize = new ByteSize((nuint)bytes),
            BufferUsage = usage,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

    }

    private void WriteShared(VkDescriptorSet set) {

        Storage(set, 0, _instances);
        Storage(set, 1, _visible);
        Storage(set, 2, _blockCounts);
        Storage(set, 3, _library.PrototypeBuffer);
        Storage(set, 4, _library.RuleBuffer);
        Storage(set, 5, _library.LayerBuffer);
        Storage(set, 10, _buckets);
        Storage(set, 11, _commands);
        Storage(set, 12, _library.Templates);
        Storage(set, 13, _visibility);
        Storage(set, 17, _library.Materials);

        Descriptors.WriteStorageBuffer(_device, set, 14, _terrain.VertexBuffer, new ByteSize((nuint)((long)TerrainRenderer.SlotCount * TerrainChunkBuilder.VertexCount * TerrainRenderer.VertexStride)));

        Descriptors.WriteImage(_device, set, 15, _sharp.AlbedoView, _linear);
        Descriptors.WriteImage(_device, set, 16, _sharp.NormalView, _linear);
        Descriptors.WriteImage(_device, set, 19, _plain.AlbedoView, _linear);
        Descriptors.WriteImage(_device, set, 20, _plain.NormalView, _linear);

    }

    // Points a frame's set at the textures there are now; the frame that used it last is done.
    private unsafe void BindTextures(int frame) {

        var bound = _bound[frame] ??= new VkImageView[ScatterLibrary.MaxTextures];
        var infos = stackalloc VkDescriptorImageInfo[ScatterLibrary.MaxTextures];
        var changed = false;

        for (var i = 0; i < ScatterLibrary.MaxTextures; i++) {

            var view = _library.Textures.View(i);

            infos[i] = new VkDescriptorImageInfo { ImageView = view, Sampler = _library.Sampler, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
            changed |= !view.Equals(bound[i]);
            bound[i] = view;

        }

        if (!changed) {

            return;

        }

        _device.UpdateDescriptorSets([

            new VkWriteDescriptorSet {

                DstSet = _sets[frame],
                DstBinding = TextureBinding,
                DescriptorCount = ScatterLibrary.MaxTextures,
                DescriptorType = VkDescriptorType.CombinedImageSampler,
                ImageInfo = infos,

            },

        ], []);


    }

    private void WriteFrame(VkDescriptorSet set, FrameBuffers buffers) {

        Storage(set, 6, buffers.Chunks);
        Storage(set, 7, buffers.Blocks);
        Storage(set, 8, buffers.Generations);
        Storage(set, 9, buffers.Views);
        Storage(set, SharpBinding, buffers.Sharp);

    }

    private void Storage(VkDescriptorSet set, int binding, BufferEx buffer) {

        Descriptors.WriteStorageBuffer(_device, set, binding, buffer.VkBuffer, buffer.BufferSize);

    }

    private void CreatePipelines(ShaderLibrary shaders, VkRenderPass scene, VkRenderPass depth, VkRenderPass shadow, bool adaptive) {

        var desc = new PipelineDesc {

            RenderPass = scene,
            Layout = _layout,
            Adaptive = adaptive,
            VertexShader = "scatter.vert",
            FragmentShader = "scatter.frag",
            VertexInput = VertexInput.For<ScatterVertex>(),
            Cull = VkCullModeFlags.BackBit,
            Depth = DepthMode.Equal,

        };

        _opaque[0] = Pipelines.Create(_device, shaders, desc);
        desc.Cull = VkCullModeFlags.None;
        _opaque[1] = Pipelines.Create(_device, shaders, desc);
        desc.VertexShader = "impostor.vert";
        desc.FragmentShader = "impostor.frag";
        _opaque[2] = Pipelines.Create(_device, shaders, desc);

        desc.Adaptive = false;
        desc.RenderPass = depth;
        desc.Depth = DepthMode.TestWrite;
        desc.Prepass = true;
        desc.VertexShader = "scatter.vert";
        desc.FragmentShader = "scatter_depth.frag";
        desc.Cull = VkCullModeFlags.BackBit;
        _depth[0] = Pipelines.Create(_device, shaders, desc);
        desc.Cull = VkCullModeFlags.None;
        _depth[1] = Pipelines.Create(_device, shaders, desc);
        desc.VertexShader = "impostor.vert";
        desc.FragmentShader = "impostor_depth.frag";
        _depth[2] = Pipelines.Create(_device, shaders, desc);

        desc.RenderPass = shadow;
        desc.Prepass = false;
        desc.DepthOnly = true;
        desc.ShadowCaster = true;
        desc.VertexShader = "scatter.vert";
        desc.FragmentShader = null;
        desc.Cull = VkCullModeFlags.None;
        _shadow[0] = Pipelines.Create(_device, shaders, desc);
        desc.FragmentShader = "scatter_depth.frag";
        _shadow[1] = Pipelines.Create(_device, shaders, desc);
        desc.VertexShader = "impostor.vert";
        desc.FragmentShader = "impostor_depth.frag";
        _shadow[2] = Pipelines.Create(_device, shaders, desc);

    }

    // Metres of short grass beside a runway.
    private const double RunwayVerge = 60;

    // Site clearings as capsules in the body-fixed frame.
    private static Capsule[] Clearings(TerrainRenderer.BodyTerrain body) {

        var capsules = new List<Capsule>();
        var sites = body.Terrain.Sites;
        var data = body.Data.Sites;

        for (var s = 0; s < Math.Min(sites.Count, data.Count); s++) {

            var site = sites[s];
            var frame = site.Frame;
            var center = site.Direction * (body.Body.Radius + site.Height);

            // Nothing grows on a runway or close beside it.
            if (data[s].Runway is { } strip) {

                var runway = new Runway(body.Body, site, strip, false);

                capsules.Add(new Capsule {

                    A = runway.At(-strip.Overrun, 0, 0),
                    B = runway.At(strip.Length + strip.Overrun, 0, 0),
                    Radius = (float)(strip.Width / 2 + strip.Shoulder + RunwayVerge),
                    Blend = 20,

                });

            }

            foreach (var clearing in data[s].Clearings) {

                var points = clearing.Points;

                // A single point is a round clearing; more make a path of segments.
                for (var p = 0; p < Math.Max(1, points.Count - 1); p++) {

                    var a = points[p];
                    var b = points[Math.Min(p + 1, points.Count - 1)];

                    capsules.Add(new Capsule {

                        A = center + frame * new double3(a[0], 0, a[1]),
                        B = center + frame * new double3(b[0], 0, b[1]),
                        Radius = (float)clearing.Radius,
                        Blend = (float)(clearing.Trees ? -clearing.Blend : clearing.Blend),

                    });

                }

            }

        }

        return capsules.ToArray();

    }

    public void Upload(in FrameContext frame) {

        _ready = false;
        _frame++;

        // Depth passes carry only the frame set, so they use the frame this upload prepared.
        _frameIndex = frame.FrameIndex;

        Attend(frame);

        var records = _terrain.Chunks;

        if (_library.Catalog.Bodies.Count == 0 || records.Length == 0 || !_terrain.Enabled) {

            return;

        }

        var cameraLocal = _origin.ToLocal(_camera.Position);
        var cameraFrustum = Frustum.FromMatrix(frame.View * frame.Projection);
        var cascades = _shadows.ActiveCascades;

        _viewCount = 1 + cascades;

        Span<Frustum> frusta = stackalloc Frustum[ScatterViews.Count];

        frusta[0] = cameraFrustum;

        for (var c = 0; c < cascades; c++) {

            frusta[c + 1] = Frustum.FromMatrix(_shadows.ViewProjection(c), includeNear: false);

        }

        var buffers = _frames[frame.FrameIndex];
        var chunks = buffers.ChunkSpan;
        var nearest = 0;

        for (var i = 0; i < records.Length; i++) {

            ref readonly var record = ref records[i];
            var reach = record.Radius + ((uint)record.Body < (uint)_bodyHeight.Length ? _bodyHeight[record.Body] : 0);
            var visible = false;

            for (var v = 0; v < _viewCount && !visible; v++) {

                visible = frusta[v].Intersects(record.LocalCenter, reach);

            }

            _chunks[i] = new ScatterChunk {

                Slot = record.Slot,
                Version = record.Version,
                Body = record.Body,
                Node = record.Node,
                Distance = record.Distance,
                Visible = visible,
                Ready = true,

            };

            chunks[i] = new GpuScatterChunk { Model = record.Model, Morph = new float4(record.MorphStart, record.MorphEnd, record.BodySlot, 0) };

            if (record.Distance < records[nearest].Distance) {

                nearest = i;

            }

        }

        _planner.Plan(_chunks.AsSpan(0, records.Length), _frame);

        var active = _planner.Active;
        var blocks = buffers.BlockSpan;
        long threads = 0;

        _blockCount = active.Length;

        for (var i = 0; i < active.Length; i++) {

            ref readonly var block = ref active[i];

            blocks[i] = new GpuScatterBlock {

                Info = new int4(block.Offset, block.Capacity, block.Chunk, block.Block),
                Threads = new int4((int)threads, block.Layer, 0, 0),

            };

            threads += block.Capacity;

        }

        CullThreads = threads;

        var generations = _planner.Generations;

        Generations = generations.Length;

        for (var i = 0; i < generations.Length; i++) {

            WriteGeneration(ref buffers.GenerationSpan[i], generations[i], records[generations[i].Chunk]);

        }

        WriteViews(ref buffers.ViewsRef, frusta, cameraLocal, records[nearest]);

        Record(frame, generations, (int)Math.Min(threads, int.MaxValue));

        _ready = true;

    }

    // What the camera saw when this frame's buffers were last used says what is worth keeping: whole textures for plants drawn from their nearest mesh, sharp impostors for those that filled the most of the view.
    private void Attend(in FrameContext frame) {

        var buffers = _frames[frame.FrameIndex];
        var cmd = frame.CommandBuffer;

        if (buffers.HasSeen) {

            var seen = buffers.SeenSpan;

            for (var p = 0; p < _library.Prototypes.Length; p++) {

                ref readonly var prototype = ref _library.Prototypes[p];

                if (seen[prototype.Info.Z] > 0) {

                    foreach (var slot in _library.Worn(p)) {

                        _library.Textures.See(slot, _frame);

                    }

                }

                if (prototype.Info.Y >= 0) {

                    _sharpPool.See(p, seen[prototype.Info.Z + prototype.Info.X] * prototype.Bounds.W * prototype.Bounds.W, _frame);

                }

            }

        }

        buffers.HasSeen = false;

        _library.Textures.Update(cmd, _frame);
        BindTextures(frame.FrameIndex);

        var lent = _sharpPool.TryLend(_frame, out var next, out var layer);

        if (lent) {

            _sharp.Bake(cmd, _sets[frame.FrameIndex], _library, next, layer);

        }

        _sharpPool.Layers.CopyTo(buffers.SharpSpan);

        PlantsSettled = !lent && _library.Textures.Settled;

    }

    private void WriteGeneration(ref GpuScatterGeneration gpu, in ScatterGeneration generation, in TerrainChunkRecord record) {

        var cells = generation.CellsPerSide;
        var radius = BodyRadius(record.Body);

        gpu.A = new int4(record.Slot * TerrainChunkBuilder.VertexCount, cells, generation.Layer, generation.Offset);
        gpu.B = new int4(generation.Block, record.Node.Face, record.Node.X * cells, record.Node.Y * cells);
        var data = BodyData(record.Body);

        gpu.Body = new float4((float)radius, 0, 0, 0);
        gpu.Center = new float4(SpaceMath.ToFloat(record.Center / radius), data?.Ocean == true ? 1 : 0);

        var count = 0;

        if (_clearings[record.Body] is { } capsules) {

            foreach (var capsule in capsules) {

                if (count >= ClearingCapsules.MaxClearings) {

                    break;

                }

                var reach = record.Radius + capsule.Radius + MathF.Abs(capsule.Blend);

                if (SegmentDistance(record.Center, capsule.A, capsule.B) > reach) {

                    continue;

                }

                gpu.Clearings[count * 2] = new float4(SpaceMath.ToFloat(capsule.A - record.Center), capsule.Radius);
                gpu.Clearings[count * 2 + 1] = new float4(SpaceMath.ToFloat(capsule.B - record.Center), capsule.Blend);
                count++;

            }

        }

        gpu.Counts = new int4(count, 0, 0, 0);

    }

    private double BodyRadius(int body) {

        foreach (var entry in _terrain.Bodies) {

            if (entry.Body.Index == body) {

                return entry.Body.Radius;

            }

        }

        return 1;

    }

    private TerrainData? BodyData(int body) {

        foreach (var entry in _terrain.Bodies) {

            if (entry.Body.Index == body) {

                return entry.Data;

            }

        }

        return null;

    }

    private static double SegmentDistance(double3 p, double3 a, double3 b) {

        var ab = b - a;
        var t = Math.Clamp(double3.Dot(p - a, ab) / Math.Max(double3.Dot(ab, ab), 1e-9), 0, 1);

        return (p - (a + ab * t)).Length();

    }

    private void WriteViews(ref ScatterViews views, ReadOnlySpan<Frustum> frusta, float3 camera, in TerrainChunkRecord nearest) {

        for (var v = 0; v < _viewCount; v++) {

            frusta[v].CopyTo(views.Planes[(v * 6)..(v * 6 + 6)]);

            // A shadow map kept as it is needs no plants: nothing passes this plane.
            if (v > 0 && !_shadows.Renders(v - 1)) {

                views.Planes[v * 6] = new float4(0, 0, 0, -1e30f);

            }

        }

        var seconds = Seconds % 3600.0;

        if (_previousSeconds > seconds) {

            _previousSeconds = seconds;

        }

        Blow(nearest, camera);

        var cells = (float)(1 / _wind.Size);
        var (strength, before) = (_wind.Strength, _wind.StrengthBefore);
        var (gusts, gustsBefore) = (_wind.Gusts, _wind.GustsBefore);

        views.Camera = new float4(camera, LodScale);
        views.Counts = new int4(_viewCount, _blockCount, _library.BucketsPerView, VisibleCapacity);
        views.Time = new float4((float)seconds, (float)_previousSeconds, (float)strength.X, (float)strength.Y);
        views.Wind = new float4(ToLocal(_wind.Direction, nearest.Model), Math.Clamp(DensityScale, 0, 1));
        views.Shadows = new float4(SmallPlantShadows ? SmallShadowDistance : 0, _shadows.Resolution, 0, 0);
        views.WindBefore = new float4(ToLocal(_wind.DirectionBefore, nearest.Model), 0);
        views.GustX = new float4(ToLocal(_wind.AxisX, nearest.Model) * cells, (float)before.X);
        views.GustZ = new float4(ToLocal(_wind.AxisZ, nearest.Model) * cells, (float)before.Y);
        views.Gusts = new float4((float)gusts.X, (float)gusts.Y, (float)gusts.Z, (float)gusts.W);
        views.GustsBefore = new float4((float)gustsBefore.X, (float)gustsBefore.Y, (float)gustsBefore.Z, (float)gustsBefore.W);

        _previousSeconds = seconds;

    }

    // The weather's wind where it is known, else the catalogue's steady one.
    private void Blow(in TerrainChunkRecord nearest, float3 camera) {

        var data = _library.Catalog.BodyFor(nearest.Body)?.Wind ?? _still;
        var place = nearest.Center + ToBody(camera - nearest.LocalCenter, nearest.Model);
        var size = Math.Max(data.Speed * data.GustPeriod, LeastGust);
        var elapsed = Seconds - _windSeconds;

        _windSeconds = Seconds;

        if (Weather is { StormsKnown: true } weather && weather.Body?.Index == nearest.Body) {

            _wind.Advance(nearest.Body, place, ToBody(weather.Wind, nearest.Model), weather.Gustiness, size, elapsed);

            return;

        }

        // Its bearing is measured from north.
        var up = double3.Normalize(place);
        var east = double3.NormalizeOrZero(double3.Cross(double3.UnitY, up));
        var (sin, cos) = Math.SinCos(data.DirectionDeg * Math.PI / 180);

        _wind.Advance(nearest.Body, place, (east * sin + double3.Cross(up, east) * cos) * data.Speed, 0.3, size, elapsed);

    }

    private static float3 ToLocal(double3 direction, in float4x4 model) => float3.TransformNormal(SpaceMath.ToFloat(direction), model);

    private static double3 ToBody(float3 v, in float4x4 model) {

        return new double3(float3.Dot(v, float3.TransformNormal(float3.UnitX, model)), float3.Dot(v, float3.TransformNormal(float3.UnitY, model)), float3.Dot(v, float3.TransformNormal(float3.UnitZ, model)));

    }

    private void Record(in FrameContext frame, ReadOnlySpan<ScatterGeneration> generations, int threads) {

        var cmd = frame.CommandBuffer;
        var set = _sets[frame.FrameIndex];

        // Last frame's draws read what this frame's compute rewrites.
        cmd.PipelineBarrier(VkPipelineStageFlags.DrawIndirectBit | VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [], [], []);

        foreach (var generation in generations) {

            cmd.FillBuffer(_blockCounts.VkBuffer, new ByteSize64((ulong)generation.Block * 4), new ByteSize64(4), 0);

        }

        cmd.FillBuffer(_buckets.VkBuffer, new ByteSize64(0), new ByteSize64(MaxBuckets * 4), 0);

        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit },

        ], [], []);

        for (var i = 0; i < generations.Length; i++) {

            var groups = ComputeKernel.Groups(generations[i].CellsPerSide, 8);

            _generate.Dispatch(cmd, frame.FrameSet, set, new int4(i, 0, 0, 0), groups, groups, 1);

        }

        ComputeBarrier(cmd);

        var cullGroups = ComputeKernel.Groups(threads, CullGroup);

        if (cullGroups > 0) {

            _cull.Dispatch(cmd, frame.FrameSet, set, new int4(0, threads, 0, 0), cullGroups, 1, 1);

        }

        ComputeBarrier(cmd);

        _prefix.Dispatch(cmd, frame.FrameSet, set, new int4(_library.BucketsPerView * _viewCount, _library.TemplateCount, 0, 0), 1, 1, 1);

        ComputeBarrier(cmd);

        if (cullGroups > 0) {

            _cull.Dispatch(cmd, frame.FrameSet, set, new int4(1, threads, 0, 0), cullGroups, 1, 1);

        }

        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.DrawIndirectBit | VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.IndirectCommandReadBit | VkAccessFlags.ShaderReadBit },

        ], [], []);

        var buffers = _frames[frame.FrameIndex];

        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.TransferReadBit },

        ], [], []);

        // The camera's counts come first.
        cmd.CopyBuffer(_buckets.VkBuffer, buffers.Seen.VkBuffer, [new VkBufferCopy { Size = ByteSize.Of<uint>(_library.BucketsPerView) }]);

        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.HostBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.HostReadBit },

        ], [], []);

        buffers.HasSeen = true;

    }

    private static void ComputeBarrier(CommandBuffer cmd) {

        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit },

        ], [], []);

    }

    public void Record(in FrameContext frame) {

        if (!_ready) {

            return;

        }

        Draw(frame.CommandBuffer, frame.FrameSet, frame.FrameIndex, _opaque, 0, -1);

    }

    public DepthState State(in Frustum frustum) {

        var records = _terrain.Chunks;
        var stamp = DepthState.Mix((ulong)HashCode.Combine(DensityScale, LodScale, SmallPlantShadows, SmallShadowDistance));
        var swayed = 0.0;
        var chunk = -1;
        var inside = false;

        foreach (ref readonly var block in _planner.Active) {

            if (block.Chunk != chunk) {

                chunk = block.Chunk;
                inside = chunk < records.Length && frustum.Intersects(records[chunk].LocalCenter, records[chunk].Radius);

            }

            if (!inside || !_library.Catalog.Layers[block.Layer].CastShadows) {

                continue;

            }

            stamp += DepthState.Mix((ulong)block.Offset << 32 | (uint)block.Block);

            swayed = _wind.Swayed;

        }

        return new DepthState(stamp, swayed);

    }

    public void RecordDepth(in DepthContext context) {

        if (!_ready || context.Casters == DepthCasters.Moving) {

            return;

        }

        switch (context.View) {

            case DepthView.Camera:

                Draw(context.CommandBuffer, context.FrameSet, _frameIndex, _depth, 0, -1);

                break;

            case DepthView.Shadow when context.Cascade + 1 < _viewCount:

                Draw(context.CommandBuffer, context.FrameSet, _frameIndex, _shadow, context.Cascade + 1, context.Cascade);

                break;

        }

    }

    private void Draw(CommandBuffer cmd, VkDescriptorSet frameSet, int frameIndex, VkPipeline[] pipelines, int view, int cascade) {

        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _sets[frameIndex], []);
        cmd.BindVertexBuffer(0, _library.Vertices.VkBuffer);
        cmd.BindIndexBuffer(_library.Indices.VkBuffer, ByteSize.Zero, VkIndexType.UInt32);
        cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, new ScatterDrawPush { View = new int4(view, cascade, 0, 0) });

        for (var c = 0; c < ScatterLibrary.ClassCount; c++) {

            var count = _library.ClassTemplates(c);

            if (count == 0) {

                continue;

            }

            var first = view * _library.TemplateCount + _library.ClassStart(c);

            cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipelines[c]);
            cmd.DrawIndexedIndirect(_commands.VkBuffer, new ByteSize64((ulong)first * CommandStride), count, new ByteSize32(CommandStride));

        }

    }

    public void Dispose() {

        foreach (var pipeline in _opaque.Concat(_depth).Concat(_shadow)) {

            _device.DestroyPipeline(pipeline, null);

        }

        _device.DestroyPipelineLayout(_layout, null);
        _generate.Dispose();
        _cull.Dispose();
        _prefix.Dispose();

        foreach (var frame in _frames) {

            frame.Dispose();

        }

        _instances.Dispose();
        _visible.Dispose();
        _blockCounts.Dispose();
        _visibility.Dispose();
        _buckets.Dispose();
        _commands.Dispose();

        _plain.Dispose();
        _sharp.Dispose();
        _library.Dispose();

        _device.DestroySampler(_linear, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);

    }

    private struct Capsule {

        public double3 A;
        public double3 B;
        public float Radius;

        // Less than zero where only trees are cleared.
        public float Blend;

    }

    // Host-visible tables rewritten every frame, one set per frame in flight.
    private sealed class FrameBuffers : IDisposable {

        private readonly BufferEx _chunks;
        private readonly BufferEx _blocks;
        private readonly BufferEx _generations;
        private readonly BufferEx _views;
        private readonly BufferEx _sharp;
        private readonly BufferEx _seen;

        private readonly MappedMemory _chunksMapped;
        private readonly MappedMemory _blocksMapped;
        private readonly MappedMemory _generationsMapped;
        private readonly MappedMemory _viewsMapped;
        private readonly MappedMemory _sharpMapped;
        private readonly MappedMemory _seenMapped;

        public FrameBuffers(DeviceEx device, int index) {

            _chunks = Create(device, $"Scatter.Chunks{index}", ByteSize.Of<GpuScatterChunk>(TerrainRenderer.SlotCount));
            _blocks = Create(device, $"Scatter.Blocks{index}", ByteSize.Of<GpuScatterBlock>(TerrainRenderer.SlotCount * ScatterCatalog.MaxLayersPerBody));
            _generations = Create(device, $"Scatter.Generations{index}", ByteSize.Of<GpuScatterGeneration>(ScatterPlanner.MaxGenerations));
            _views = Create(device, $"Scatter.Views{index}", ByteSize.Of<ScatterViews>());
            _sharp = Create(device, $"Scatter.Sharp{index}", ByteSize.Of<int>(ScatterLibrary.MaxPrototypes));
            _seen = Create(device, $"Scatter.Seen{index}", ByteSize.Of<uint>(MaxBuckets));

            _chunksMapped = _chunks.Map();
            _blocksMapped = _blocks.Map();
            _generationsMapped = _generations.Map();
            _viewsMapped = _views.Map();
            _sharpMapped = _sharp.Map();
            _seenMapped = _seen.Map();

        }

        public BufferEx Chunks => _chunks;

        public BufferEx Blocks => _blocks;

        public BufferEx Generations => _generations;

        public BufferEx Views => _views;

        // The sharp impostor layer of each prototype.
        public BufferEx Sharp => _sharp;

        // How many of each prototype's levels the camera saw.
        public BufferEx Seen => _seen;

        public bool HasSeen { get; set; }

        public Span<int> SharpSpan => _sharpMapped.AsSpan<int>();

        public ReadOnlySpan<uint> SeenSpan => _seenMapped.AsSpan<uint>();

        public Span<GpuScatterChunk> ChunkSpan => _chunksMapped.AsSpan<GpuScatterChunk>();

        public Span<GpuScatterBlock> BlockSpan => _blocksMapped.AsSpan<GpuScatterBlock>();

        public Span<GpuScatterGeneration> GenerationSpan => _generationsMapped.AsSpan<GpuScatterGeneration>();

        public ref ScatterViews ViewsRef => ref _viewsMapped.AsSpan<ScatterViews>()[0];

        private static BufferEx Create(DeviceEx device, string name, ByteSize size) {

            return device.CreateBuffer(new BufferEx.CreateInfo {

                Name = name,
                BufferSize = size,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

        }

        public void Dispose() {

            _chunksMapped.Dispose();
            _blocksMapped.Dispose();
            _generationsMapped.Dispose();
            _viewsMapped.Dispose();
            _sharpMapped.Dispose();
            _seenMapped.Dispose();
            _chunks.Dispose();
            _blocks.Dispose();
            _generations.Dispose();
            _views.Dispose();
            _sharp.Dispose();
            _seen.Dispose();

        }

    }

}
