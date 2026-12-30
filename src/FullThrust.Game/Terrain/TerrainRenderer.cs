using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Game.Rendering;
using FullThrust.Game.Rendering.Ocean;

namespace FullThrust.Game.Terrain;

[StructLayout(LayoutKind.Sequential)]
public struct TerrainPush {

    // Rotation and translation only, so its upper 3x3 also transforms normals.
    public float4x4 Model;

    // xyz: chunk centre modulo the near detail period, so procedural detail is continuous across chunks.
    public float4 Detail;

    // xyz: chunk centre in the body-fixed frame; w: shadow cascade for the shadow vertex shader.
    public float4 Center;

    // x: the body's slot in TerrainMaterials, with the chunk centre's near-period page within the detail period in bits 8-19 and its cube face in bits 20-22; y: the chunk's place among those drawn; z: its first vertex; w: the chunk centre's metres above the reference sphere, as a float's bits.
    public int4 Body;

    // x, y: camera distances between which the chunk's vertices slide onto the parent level's surface; z: the body's radius in metres; w: metres between the chunk's vertices.
    public float4 Morph;

}

// A chunk selected for drawing this frame, placed in render-local space; ground scatter reads these too.
public struct TerrainChunkRecord {

    public int Slot;

    // Changes when the slot takes another chunk.
    public long Version;

    // The body's index in the system and its slot in the terrain uniforms.
    public int Body;
    public int BodySlot;

    public TerrainNode Node;

    // Rotation and translation of the chunk's vertices into render-local space.
    public float4x4 Model;

    // Chunk centre in the body-fixed frame, and its bounds in render-local space.
    public double3 Center;
    public float3 LocalCenter;
    public float Radius;

    public double Distance;

    public float MorphStart;
    public float MorphEnd;

}

// Quadtree LOD terrain: chunks built on worker threads live in fixed slots of one vertex buffer, recycled LRU first.
public sealed class TerrainRenderer : IRenderPass, IFrameUploader, IDepthCaster, IFrameUniformsWriter, IResizeListener {

    public const double DetailPeriod = 65536;

    // Detail textures read coordinates wrapped this much tighter, where a float still resolves fractions of a millimetre.
    public const double NearDetailPeriod = 4096;

    private const float FullSplitDistance = 2.2f;
    private const int FullHeight = 1440;

    public const int SlotCount = 2048;
    private const int JobCount = 96;
    private const int UploadsPerFrame = 24;

    private static readonly int VertexBytes = Marshal.SizeOf<TerrainVertex>();
    private static readonly int ChunkBytes = TerrainChunkBuilder.VertexCount * VertexBytes;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly CelestialSystem _system;
    private readonly FloatingOrigin _origin;

    private readonly BodyTerrain[] _bodies;
    private readonly TerrainWorkers _workers;
    private readonly TerrainMaterials _materials;
    private readonly TerrainMaps _maps;

    // The body drawn from measured maps, if one is, in a pass of its own.
    private readonly GroundMaps? _ground;
    private readonly VkPipelineLayout _groundLayout;
    private readonly VkPipeline _groundPipeline;

    private readonly Dictionary<ulong, int> _slotOf = new(SlotCount + JobCount * 2);
    private readonly Slot[] _slots = new Slot[SlotCount];
    private readonly int[] _freeSlots = new int[SlotCount];
    private readonly TerrainChunkRecord[] _records = new TerrainChunkRecord[SlotCount];

    // The slots this frame's uploads went to.
    private readonly int[] _uploaded = new int[UploadsPerFrame];

    private int _recordCount;
    private bool _plainInView;
    private bool _groundInView;
    private long _uploadCounter;

    private readonly BufferEx _vertices;
    private readonly BufferEx _indices;

    private readonly BufferEx[] _staging = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _stagingMapped = new MappedMemory[Renderer.FramesInFlight];

    // Every drawn chunk's push constants, for shading to look up by pixel.
    private readonly BufferEx[] _chunks = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _chunksMapped = new MappedMemory[Renderer.FramesInFlight];

    private readonly VkDescriptorSetLayout _surfaceSetLayout;
    private readonly VkDescriptorPool _surfacePool;
    private readonly VkDescriptorSet[] _surfaceSets = new VkDescriptorSet[Renderer.FramesInFlight];
    private readonly VkSampler _pointSampler;
    private readonly VkPipelineLayout _surfaceLayout;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private readonly VkPipeline _depthPipeline;
    private readonly VkPipeline _shadowPipeline;

    private int _freeCount;
    private int _clock;
    private long _frame;
    private double _time;
    private double3 _camera;

    private struct Slot {

        public ulong Key;
        public int Body;
        public long LastUsed;
        public TerrainBounds Bounds;

        // Unique per upload, so readers can tell a recycled slot from the chunk they saw before.
        public long Upload;

    }

    public TerrainRenderer(DeviceEx device, GpuUploader uploader, HdrTarget target, VkRenderPass shadowPass, VkDescriptorSetLayout frameLayout, ShaderLibrary shaders, CelestialSystem system, FloatingOrigin origin, float anisotropy, string texturesRoot, int threads) {

        _device = device;
        _target = target;
        _system = system;
        _origin = origin;

        var bodies = new List<BodyTerrain>();

        foreach (var body in system.Bodies) {

            if (body.Terrain is { } terrain && body.TerrainData is { } data) {

                bodies.Add(new BodyTerrain(this, body, terrain, data, new TerrainPalette(data), bodies.Count));

            }

        }

        _bodies = bodies.ToArray();
        _materials = new TerrainMaterials(device, uploader, anisotropy, texturesRoot, bodies.Select(b => (b.Data, b.Palette, b.Body.Radius, b.Terrain)).ToArray());

        if (bodies.Find(b => b.Data.Albedo.Length > 0 && b.Terrain is PlanetTerrain) is { } mapped) {

            var measured = (PlanetTerrain)mapped.Terrain;

            _ground = new GroundMaps(device, uploader, Path.Combine(texturesRoot, "..", mapped.Data.Albedo), measured, measured.Seed, mapped.Body.Radius, mapped.Slot, anisotropy);

        }

        _workers = new TerrainWorkers(JobCount, threads);

        for (var i = 0; i < SlotCount; i++) {

            _freeSlots[i] = SlotCount - 1 - i;

        }

        _freeCount = SlotCount;

        _vertices = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "TerrainVertices",
            BufferSize = new ByteSize((nuint)(SlotCount * TerrainChunkBuilder.VertexCount * VertexBytes)),
            BufferUsage = VkBufferUsageFlags.VertexBufferBit | VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _indices = uploader.CreateDeviceBuffer<ushort>("TerrainIndices", TerrainChunkBuilder.Indices, VkBufferUsageFlags.IndexBufferBit | VkBufferUsageFlags.StorageBufferBit);
        _maps = new TerrainMaps(device, uploader, SlotCount);
        uploader.Flush();

        for (var i = 0; i < _staging.Length; i++) {

            _staging[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "TerrainStaging",
                BufferSize = new ByteSize((nuint)(UploadsPerFrame * (ChunkBytes + TerrainMapBuilder.TotalBytes))),
                BufferUsage = VkBufferUsageFlags.TransferSrcBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _stagingMapped[i] = _staging[i].Map();

        }

        _pointSampler = device.CreateSampler(new VkSamplerCreateInfo { MagFilter = VkFilter.Nearest, MinFilter = VkFilter.Nearest, MipmapMode = VkSamplerMipmapMode.Nearest }, null);

        _surfaceSetLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.StorageBuffer, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.StorageBuffer, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(3, VkDescriptorType.StorageBuffer, VkShaderStageFlags.FragmentBit),
            .. Enumerable.Range(0, TerrainMaps.Count).Select(i => Descriptors.Binding(4 + i, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit)),

        ]);

        _surfacePool = Descriptors.CreatePool(device, _surfaceSets.Length, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = (1 + TerrainMaps.Count) * _surfaceSets.Length },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 3 * _surfaceSets.Length },

        ]);

        for (var i = 0; i < _surfaceSets.Length; i++) {

            _chunks[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "TerrainChunks",
                BufferSize = ByteSize.Of<TerrainPush>(SlotCount),
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _chunksMapped[i] = _chunks[i].Map();
            _surfaceSets[i] = Descriptors.Allocate(device, _surfacePool, _surfaceSetLayout);

            Descriptors.WriteStorageBuffer(device, _surfaceSets[i], 1, _vertices.VkBuffer, _vertices.BufferSize);
            Descriptors.WriteStorageBuffer(device, _surfaceSets[i], 2, _indices.VkBuffer, _indices.BufferSize);
            Descriptors.WriteStorageBuffer(device, _surfaceSets[i], 3, _chunks[i].VkBuffer, _chunks[i].BufferSize);

            for (var map = 0; map < TerrainMaps.Count; map++) {

                Descriptors.WriteImage(device, _surfaceSets[i], 4 + map, _maps.View(map), _maps.Sampler);

            }

        }

        OnResize(target.Extent);

        _surfaceLayout = device.CreatePipelineLayout([frameLayout, _materials.SetLayout, _surfaceSetLayout], [], null);

        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.GroundPass,
            Layout = _surfaceLayout,
            VertexShader = "fullscreen.vert",
            FragmentShader = "terrain.frag",
            Adaptive = target.RateTexel > 0,

        });

        if (_ground is not null) {

            _groundLayout = device.CreatePipelineLayout([frameLayout, _materials.SetLayout, _surfaceSetLayout, _ground.SetLayout], [], null);

            _groundPipeline = Pipelines.Create(device, shaders, new PipelineDesc {

                RenderPass = target.GroundPass,
                Layout = _groundLayout,
                VertexShader = "fullscreen.vert",
                FragmentShader = "terrain_regolith.frag",
                Adaptive = target.RateTexel > 0,

            });

        }

        _layout = device.CreatePipelineLayout([frameLayout, _materials.SetLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<TerrainPush>() },

        ], null);

        unsafe {

            var desc = new PipelineDesc {

                RenderPass = target.DepthPass,
                Prepass = true,
                Layout = _layout,
                VertexShader = "terrain.vert",
                FragmentShader = "terrain_id.frag",
                VertexInput = VertexInput.For<TerrainVertex>(),

                // Skirts face either way; the terrain itself never shows its back.
                Cull = VkCullModeFlags.None,
                Depth = DepthMode.TestWrite,

            };


            _depthPipeline = Pipelines.Create(device, shaders, desc);

            desc.RenderPass = shadowPass;
            desc.Prepass = false;
            desc.FragmentShader = null;
            desc.VertexShader = "terrain_shadow.vert";
            desc.ShadowCaster = true;

            _shadowPipeline = Pipelines.Create(device, shaders, desc);

        }

    }

    public string Name => "Terrain";

    public RenderStage Stage => RenderStage.Ground;

    public bool Enabled { get; set; } = true;

    public bool CastsDepth => Enabled;

    public int DrawCount { get; private set; }

    public int ResidentChunks => SlotCount - _freeCount;

    public int Uploads { get; private set; }

    public int JobsInFlight => _workers.InFlight;

    public IReadOnlyList<BodyTerrain> Bodies => _bodies;

    // The body's index in the terrain uniforms, or -1 when it has no terrain.
    public int SlotOf(CelestialBody body) {

        foreach (var terrain in _bodies) {

            if (terrain.Body == body) {

                return terrain.Slot;

            }

        }

        return -1;

    }

    public float SplitDistance {

        get => (float)(_bodies.Length > 0 ? _bodies[0].Quadtree.SplitDistance : FullSplitDistance);

        set {

            foreach (var body in _bodies) {

                body.Quadtree.SplitDistance = value;

            }

        }

    }

    // Sizes the mesh to the pixels that show it: finer, its triangles shrink to a few pixels and each still pays for whole quads. Below the floor a chunk would start to morph before it is clear of its finer neighbours.
    public void OnResize(VkExtent2D extent) {

        SplitDistance = Math.Clamp(FullSplitDistance * extent.Height / FullHeight, 1.67f, FullSplitDistance);

        foreach (var set in _surfaceSets) {

            Descriptors.WriteImage(_device, set, 0, _target.GroundView, _pointSampler);

        }

    }

    // Chooses the chunks to draw this frame and queues builds for missing ones.
    public void Prepare(double3 camera, double universalTime) {

        _frame++;
        _time = universalTime;
        _camera = camera;

        if (!Enabled) {

            return;

        }

        foreach (var body in _bodies) {

            var local = _system.WorldToBodyFixed(body.Body.Index, camera, universalTime);
            var height = local.Length() / body.Body.Radius - 1;
            var orbital = Math.Clamp((height - 0.02) / 0.28, 0, 1);
            var detail = double.Lerp(1, Math.Clamp(body.Data.OrbitalDetailScale, 1, 5), orbital);
            body.Quadtree.Update(local, body, detail);

        }

    }

    // Wave coordinates are planar about the anchor: within this range the sphere's curvature stretches them by well under a percent.
    private const double WaveAnchorRange = 150_000;

    // On the reference sphere under the camera, re-placed only once the camera strays beyond WaveAnchorRange.
    private double3 WaveAnchor(BodyTerrain body) {

        var local = _system.WorldToBodyFixed(body.Body.Index, _camera, _time);
        var below = double3.Normalize(local) * body.Body.Radius;

        if (!body.HasWaveAnchor || (below - body.WaveAnchor).LengthSquared() > WaveAnchorRange * WaveAnchorRange) {

            body.WaveAnchor = below;
            body.HasWaveAnchor = true;

        }

        return body.WaveAnchor;

    }

    // Where the nearest sea lies this frame: its wave frame about an anchor under the camera, and the camera above it.
    public bool TryPlaceOcean(out OceanPlacement placement) {

        placement = default;

        foreach (var body in _bodies) {

            if (!body.Data.Ocean || body.Slot >= TerrainMotions.MaxBodies) {

                continue;

            }

            var anchor = WaveAnchor(body);
            var up = double3.Normalize(anchor);
            var cross = double3.Cross(double3.UnitY, up);
            var east = cross.LengthSquared() > 1e-12 ? double3.Normalize(cross) : double3.UnitX;
            var north = double3.Cross(up, east);
            var rotation = body.Body.RotationAt(_time);
            var camera = _system.WorldToBodyFixed(body.Body.Index, _camera, _time);
            var origin = _system.WorldToBodyFixed(body.Body.Index, _origin.Origin, _time) - anchor;
            var offset = camera - anchor;

            placement = new OceanPlacement {

                Body = body,
                Radius = body.Body.Radius,
                Anchor = anchor,
                East = east,
                North = north,
                OriginPlane = new double2(double3.Dot(origin, east), double3.Dot(origin, north)),
                CameraPlane = new double2(double3.Dot(offset, east), double3.Dot(offset, north)),
                CameraAltitude = camera.Length() - body.Body.Radius,
                EastWorld = rotation * east,
                NorthWorld = rotation * north,
                UpWorld = rotation * double3.Normalize(camera),
                Rotation = rotation,

            };

            FindPit(body.Body, camera, rotation, ref placement);

            return true;

        }

        return false;

    }

    private void FindPit(CelestialBody body, double3 camera, doubleQuat rotation, ref OceanPlacement placement) {

        // Metres within which the sea through a trench could be seen, and past its walls that no sea is drawn.
        const double Sight = 20_000;
        const double Margin = 7;

        var sites = body.TerrainData!.Sites;
        var least = Sight;

        for (var i = 0; i < sites.Count; i++) {

            var site = body.Terrain!.Sites[i];
            var away = (site.Direction * body.Radius - camera).Length();

            if (sites[i].Pit is not { } pit || site.Height >= 0 || away > least) {

                continue;

            }

            var middle = _system.BodyFixedToWorld(body.Index, site.Direction * body.Radius, _time).Position;
            var along = rotation * site.Frame * double3.UnitZ;

            least = away;
            placement.PitFrom = new float4(_origin.ToLocal(middle + along * pit.Back), (float)(pit.HalfWidth + pit.Spread + Margin));
            placement.PitTo = _origin.ToLocal(middle + along * pit.Top);

        }

    }

    // Publishes how each body's ground moved in render-local space since the last frame, for motion vectors.
    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        var origin = _origin.Origin;

        foreach (var body in _bodies) {

            if (body.Slot >= TerrainMotions.MaxBodies) {

                continue;

            }

            var rotation = body.Body.RotationAt(_time);
            var center = _system.StateAt(body.Body.Index, _time).Position - origin;

            if (!body.HasPrevious) {

                body.PreviousRotation = rotation;
                body.PreviousCenter = center;
                body.HasPrevious = true;

            }

            // Doubles keep the difference of two nearly equal rotations and of two planet-sized offsets exact.
            var turn = body.PreviousRotation * doubleQuat.Conjugate(rotation);

            float4x4 motion;

            motion.X = new float4(SpaceMath.ToFloat(turn * double3.UnitX - double3.UnitX), 0);
            motion.Y = new float4(SpaceMath.ToFloat(turn * double3.UnitY - double3.UnitY), 0);
            motion.Z = new float4(SpaceMath.ToFloat(turn * double3.UnitZ - double3.UnitZ), 0);
            motion.W = new float4(SpaceMath.ToFloat(body.PreviousCenter - center), 1);

            uniforms.TerrainMotion[body.Slot] = motion;
            uniforms.TerrainCenter[body.Slot] = new float4(SpaceMath.ToFloat(center), 0);

            body.PreviousRotation = rotation;
            body.PreviousCenter = center;

        }

    }

    // Where an upload's textures lie in the staging buffer, past every upload's vertices.
    private static long MapOffset(int upload) => (long)UploadsPerFrame * ChunkBytes + (long)upload * TerrainMapBuilder.TotalBytes;

    public void Upload(in FrameContext frame) {

        var cmd = frame.CommandBuffer;
        var staging = _stagingMapped[frame.FrameIndex].AsSpan<byte>();
        var source = _staging[frame.FrameIndex].VkBuffer;
        var uploads = 0;

        while (uploads < UploadsPerFrame && _workers.TryTakeCompleted(out var index)) {

            var job = _workers.Job(index);
            var slot = AllocateSlot();

            if (slot < 0) {

                // Everything resident is in use; drop the chunk and let the quadtree ask again later.
                _slotOf.Remove(job.Key);
                _workers.Return(index);

                continue;

            }

            MemoryMarshal.AsBytes(job.Vertices.AsSpan()).CopyTo(staging[(uploads * ChunkBytes)..]);
            job.Maps.CopyTo(staging[(int)MapOffset(uploads)..]);

            cmd.CopyBuffer(source, _vertices.VkBuffer, [

                new VkBufferCopy { SrcOffset = new ByteSize64((ulong)uploads * (ulong)ChunkBytes), DstOffset = new ByteSize64((ulong)slot * (ulong)ChunkBytes), Size = new ByteSize64((ulong)ChunkBytes) },

            ]);

            _maps.Expect(slot);
            _uploaded[uploads] = slot;

            _slots[slot] = new Slot { Key = job.Key, Body = job.Body, LastUsed = _frame, Bounds = job.Bounds, Upload = ++_uploadCounter };
            _slotOf[job.Key] = slot;
            _workers.Return(index);

            uploads++;

        }

        Uploads = uploads;

        if (uploads > 0) {

            _maps.Begin(cmd);

            for (var i = 0; i < uploads; i++) {

                _maps.Copy(cmd, source, MapOffset(i), _uploaded[i]);

            }

            _maps.End(cmd);

            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.VertexInputBit | VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [

                new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.VertexAttributeReadBit | VkAccessFlags.ShaderReadBit },

            ], [], []);

        }

        CollectChunks(_chunksMapped[frame.FrameIndex].AsSpan<TerrainPush>());

    }

    // Places every selected, resident chunk once per frame for all the passes that draw it.
    private void CollectChunks(Span<TerrainPush> pushes) {

        _recordCount = 0;

        var origin = _origin.Origin;
        var camera = _camera - origin;

        foreach (var body in _bodies) {

            var rotation = body.Body.RotationAt(_time);
            var matrix = float4x4.CreateFromQuaternion(SpaceMath.ToFloat(rotation));
            var position = _system.StateAt(body.Body.Index, _time).Position - origin;
            var threshold = body.Quadtree.SplitThreshold;

            foreach (var node in body.Quadtree.Selected) {

                if (!_slotOf.TryGetValue(Combine(body.Body.Index, node.Key), out var slot) || slot < 0 || _recordCount >= _records.Length) {

                    continue;

                }

                ref var chunk = ref _slots[slot];

                chunk.LastUsed = _frame;

                var center = position + rotation * chunk.Bounds.Center;
                var local = SpaceMath.ToFloat(center);

                // A chunk borders finer ones no farther than the first distance and coarser ones no nearer than the second.
                var edge = CubeSphere.EdgeLength(node, body.Body.Radius);
                var morphEnd = 2 * threshold * edge;
                var morphStart = Math.Min((threshold + 1.5) * edge, morphEnd * 0.95);

                ref var record = ref _records[_recordCount++];

                record = new TerrainChunkRecord {

                    Slot = slot,
                    Version = chunk.Upload,
                    Body = body.Body.Index,
                    BodySlot = body.Slot,
                    Node = node,
                    Model = matrix * float4x4.CreateTranslation(local),
                    Center = chunk.Bounds.Center,
                    LocalCenter = local,
                    Radius = (float)chunk.Bounds.Radius,
                    Distance = Math.Max(0, (camera - center).Length() - chunk.Bounds.Radius),
                    MorphStart = (float)morphStart,
                    MorphEnd = (float)morphEnd,

                };

            }

        }

        var stamp = 0ul;

        for (var i = 0; i < _recordCount; i++) {

            pushes[i] = Describe(i, -1);

            if (_records[i].BodySlot == _ground?.Slot) {

                stamp = (stamp ^ _records[i].Node.Key) * 0x100000001B3ul + 1;

            }

        }

        GroundStamp = stamp;

    }

    // Tells one set of mapped ground's drawn chunks from another; 0 with none.
    public ulong GroundStamp { get; private set; }

    // This frame's drawn chunks, valid after Upload.
    public ReadOnlySpan<TerrainChunkRecord> Chunks => _records.AsSpan(0, _recordCount);

    public VkBuffer VertexBuffer => _vertices.VkBuffer;

    public static int VertexStride => VertexBytes;

    // Free slots first, then the oldest chunk not touched for long enough that no frame in flight can still read it.
    private int AllocateSlot() {

        if (_freeCount > 0) {

            return _freeSlots[--_freeCount];

        }

        for (var i = 0; i < SlotCount; i++) {

            var slot = _clock;

            _clock = (_clock + 1) % SlotCount;

            if (_slots[slot].LastUsed < _frame - Renderer.FramesInFlight - 1) {

                _slotOf.Remove(_slots[slot].Key);

                return slot;

            }

        }

        return -1;

    }

    // The prepass already found which triangle each pixel shows, so one triangle over the screen shades them all.
    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        if (_plainInView) {

            Shade(cmd, frame, _pipeline, _surfaceLayout);

        }

        if (_groundInView && _ground is not null) {

            cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _groundLayout, 3, _ground.Set, []);
            Shade(cmd, frame, _groundPipeline, _groundLayout);

        }

    }

    private void Shade(CommandBuffer cmd, in FrameContext frame, VkPipeline pipeline, VkPipelineLayout layout) {

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, layout, 1, _materials.Set, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, layout, 2, _surfaceSets[frame.FrameIndex], []);
        cmd.Draw(3, 1, 0, 0);

    }

    public DepthState State(in Frustum frustum) {

        var stamp = 0ul;

        for (var i = 0; i < _recordCount; i++) {

            ref readonly var record = ref _records[i];

            if (frustum.Intersects(record.LocalCenter, record.Radius)) {

                stamp += DepthState.Mix(record.Node.Key ^ (ulong)_slots[record.Slot].Upload << 32);

            }

        }

        return new DepthState(stamp, 0);

    }

    public void RecordDepth(in DepthContext context) {

        if (context.View == DepthView.Light || context.Casters == DepthCasters.Moving) {

            return;

        }

        var camera = context.View == DepthView.Camera;
        var draws = DrawChunks(context.CommandBuffer, camera ? _depthPipeline : _shadowPipeline, context.FrameSet, context.Frustum, context.Cascade);

        if (camera) {

            DrawCount = draws;
            FindShaded(context.Frustum);

        }

    }

    // Each kind of ground pays for its pass only while some of it may be on screen.
    private void FindShaded(in Frustum frustum) {

        _plainInView = false;
        _groundInView = false;

        for (var i = 0; i < _recordCount && !(_plainInView && _groundInView); i++) {

            ref readonly var record = ref _records[i];

            if (!frustum.Intersects(record.LocalCenter, record.Radius)) {

                continue;

            }

            if (record.BodySlot == _ground?.Slot) {

                _groundInView = true;

            } else {

                _plainInView = true;

            }

        }

    }

    private int DrawChunks(CommandBuffer cmd, VkPipeline pipeline, VkDescriptorSet frameSet, in Frustum frustum, int cascade) {

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _materials.Set, []);
        cmd.BindVertexBuffer(0, _vertices.VkBuffer);
        cmd.BindIndexBuffer(_indices.VkBuffer, ByteSize.Zero, VkIndexType.UInt16);

        var draws = 0;

        for (var i = 0; i < _recordCount; i++) {

            ref readonly var record = ref _records[i];

            if (!frustum.Intersects(record.LocalCenter, record.Radius)) {

                continue;

            }

            cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, Describe(i, cascade));
            cmd.DrawIndexed(cascade >= 0 ? TerrainChunkBuilder.GridIndexCount : TerrainChunkBuilder.Indices.Length, 1, 0, record.Slot * TerrainChunkBuilder.VertexCount, 0);

            draws++;

        }

        return draws;

    }

    private TerrainPush Describe(int index, int cascade) {

        ref readonly var record = ref _records[index];

        var body = _bodies[record.BodySlot];
        var c = record.Center;
        var detail = new double3(Wrap(c.X, NearDetailPeriod), Wrap(c.Y, NearDetailPeriod), Wrap(c.Z, NearDetailPeriod));
        var slot = record.BodySlot | Page(c.X) << 8 | Page(c.Y) << 12 | Page(c.Z) << 16 | record.Node.Face << 20;

        return new TerrainPush {

            Model = record.Model,
            Detail = new float4(SpaceMath.ToFloat(detail), -body.CanopyReach),
            Center = new float4(SpaceMath.ToFloat(c), cascade),
            Body = new int4(slot, index, record.Slot * TerrainChunkBuilder.VertexCount, BitConverter.SingleToInt32Bits((float)(c.Length() - body.Body.Radius))),
            Morph = new float4(record.MorphStart, record.MorphEnd, (float)body.Body.Radius, (float)(CubeSphere.EdgeLength(record.Node, body.Body.Radius) / TerrainChunkBuilder.Quads)),

        };

    }

    private static double Wrap(double value, double period) => value - period * Math.Floor(value / period);

    private static int Page(double value) => Math.Min((int)(Wrap(value, DetailPeriod) / NearDetailPeriod), 15);

    private static ulong Combine(int body, ulong key) => key | ((ulong)body << 61);

    public void Dispose() {

        _workers.Dispose();
        _materials.Dispose();

        if (_ground is not null) {

            _ground.Dispose();
            _device.DestroyPipeline(_groundPipeline, null);
            _device.DestroyPipelineLayout(_groundLayout, null);

        }

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipeline(_depthPipeline, null);
        _device.DestroyPipeline(_shadowPipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _device.DestroyPipelineLayout(_surfaceLayout, null);
        _device.DestroyDescriptorPool(_surfacePool, null);
        _device.DestroyDescriptorSetLayout(_surfaceSetLayout, null);
        _device.DestroySampler(_pointSampler, null);

        for (var i = 0; i < _staging.Length; i++) {

            _stagingMapped[i].Dispose();
            _staging[i].Dispose();
            _chunksMapped[i].Dispose();
            _chunks[i].Dispose();

        }

        _vertices.Dispose();
        _indices.Dispose();
        _maps.Dispose();

    }

    // Per-body quadtree; also the chunk source the quadtree asks for bounds and builds.
    public sealed class BodyTerrain : ITerrainChunkSource {

        private readonly TerrainRenderer _owner;

        public BodyTerrain(TerrainRenderer owner, CelestialBody body, ITerrain terrain, TerrainData data, TerrainPalette palette, int slot) {

            _owner = owner;

            Data = data;
            Slot = slot;

            Body = body;
            Terrain = terrain;
            Palette = palette;
            Quadtree = new TerrainQuadtree(terrain, body.Radius, TerrainChunkBuilder.Quads);

        }

        public CelestialBody Body { get; }

        public TerrainData Data { get; }

        public int Slot { get; }

        // Metres out to which ground scatter draws trees; forest cover beyond is shaded as canopy.
        public float CanopyReach { get; set; }

        public ITerrain Terrain { get; }

        public TerrainPalette Palette { get; }

        public TerrainQuadtree Quadtree { get; }

        // Last frame's rotation and centre in last frame's render-local space.
        public doubleQuat PreviousRotation;
        public double3 PreviousCenter;
        public bool HasPrevious;

        // Body-fixed point the sea's wave coordinates count from; kept until the camera strays far, since moving it shifts every wave.
        public double3 WaveAnchor;
        public bool HasWaveAnchor;

        public bool TryGetBounds(in TerrainNode node, out TerrainBounds bounds) {

            if (_owner._slotOf.TryGetValue(Combine(Body.Index, node.Key), out var slot) && slot >= 0) {

                ref var chunk = ref _owner._slots[slot];

                chunk.LastUsed = _owner._frame;
                bounds = chunk.Bounds;

                return true;

            }

            bounds = default;

            return false;

        }

        public bool Request(in TerrainNode node) {

            var key = Combine(Body.Index, node.Key);

            if (_owner._slotOf.ContainsKey(key) || !_owner._workers.TryRent(out var index)) {

                return false;

            }

            var job = _owner._workers.Job(index);

            job.Key = key;
            job.Body = Body.Index;
            job.Node = node;
            job.Terrain = Terrain;
            job.Palette = Palette;
            job.Radius = Body.Radius;

            _owner._slotOf[key] = -1;
            _owner._workers.Submit(index);

            return true;

        }

    }

}
