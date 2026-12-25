using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Exhaust;

namespace FullThrust.Game.Rendering.Exhaust;

// Renders every active engine plume, merged cluster column, and pad wall-jet inside Hdr.TransparentPass, the wide soft ones from half size,
// using instanced back-face bounding frustums raymarched against full-res reverse-Z scene depth.
public sealed class PlumeRenderer : IRenderPass, IFrameUploader, IResizeListener, IFrameUniformsWriter {

    private const int FrustumSides = 16;
    private const int HeaderBytes = 16;

    private static readonly int VolumeBytes = Marshal.SizeOf<GpuPlumeVolume>();
    private static readonly int CurrentBytes = Marshal.SizeOf<GpuPlumeCurrent>();
    private static readonly int VolumeStart = HeaderBytes + ExhaustSystem.MaxCurrents * CurrentBytes;
    private static readonly int LayerBytes = Marshal.SizeOf<GpuEffectLayer>();
    private static readonly int HullBytes = Marshal.SizeOf<GpuHullSdf>();

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly ExhaustSystem _exhaust;

    private readonly BufferEx _vertexBuffer;
    private readonly BufferEx _indexBuffer;
    private readonly int _indexCount;

    private readonly BufferEx[] _volumeBuffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _volumeMapped = new MappedMemory[Renderer.FramesInFlight];

    private readonly BufferEx[] _layerBuffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _layerMapped = new MappedMemory[Renderer.FramesInFlight];

    private readonly BufferEx[] _hullBuffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _hullMapped = new MappedMemory[Renderer.FramesInFlight];

    private readonly int[] _volumeCounts = new int[Renderer.FramesInFlight];

    private readonly VkSampler _pointSampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private readonly VkPipeline _broadPipeline;
    private readonly VkPipeline _compositePipeline;

    // Wide, soft volumes fill the screen, so they are marched at half size and spread over the scene after.
    private readonly VkRenderPass _broadPass;
    private readonly int[] _broadCounts = new int[Renderer.FramesInFlight];

    private VkExtent2D _broadExtent;
    private ImageEx? _broad;
    private ImageViewEx _broadView;
    private VkFramebuffer _broadFramebuffer;

    private float _seconds;

    public unsafe PlumeRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, ExhaustSystem exhaust) {

        _device = device;
        _target = target;
        _exhaust = exhaust;

        (_vertexBuffer, _indexBuffer, _indexCount) = CreateFrustumMesh(device);

        _pointSampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Nearest,
            MinFilter = VkFilter.Nearest,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.StorageBuffer, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.StorageBuffer, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(3, VkDescriptorType.StorageBuffer, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 2 * Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 3 * Renderer.FramesInFlight },

        ]);

        var volumeBufferSize = new ByteSize((nuint)(VolumeStart + ExhaustSystem.MaxVolumes * VolumeBytes));
        var layerBufferSize = new ByteSize((nuint)(ExhaustSystem.MaxLayers * LayerBytes));
        var hullBufferSize = new ByteSize((nuint)(HeaderBytes + ExhaustSystem.MaxHulls * HullBytes + ExhaustSystem.MaxHullIndices * sizeof(int)));

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _volumeBuffers[i] = CreateStorageBuffer(device, $"PlumeVolumes{i}", volumeBufferSize);
            _volumeMapped[i] = _volumeBuffers[i].Map();

            _layerBuffers[i] = CreateStorageBuffer(device, $"PlumeLayers{i}", layerBufferSize);
            _layerMapped[i] = _layerBuffers[i].Map();

            _hullBuffers[i] = CreateStorageBuffer(device, $"PlumeHulls{i}", hullBufferSize);
            _hullMapped[i] = _hullBuffers[i].Map();

            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);

            Descriptors.WriteStorageBuffer(device, _sets[i], 1, _volumeBuffers[i].VkBuffer, volumeBufferSize);
            Descriptors.WriteStorageBuffer(device, _sets[i], 2, _layerBuffers[i].VkBuffer, layerBufferSize);
            Descriptors.WriteStorageBuffer(device, _sets[i], 3, _hullBuffers[i].VkBuffer, hullBufferSize);

        }

        _broadPass = RenderPasses.Create(device, new AttachmentDesc {

            Format = HdrTarget.ColorFormat,
            Load = VkAttachmentLoadOp.Clear,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.Undefined,
            Subpass = VkImageLayout.ColorAttachmentOptimal,
            Final = VkImageLayout.ShaderReadOnlyOptimal,

        }, null);

        CreateBroad(target.Extent);
        WriteImageDescriptors();

        _layout = device.CreatePipelineLayout([frames.SetLayout, _setLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<PlumePush>() },

        ], null);

        var vertexInput = new VertexInput(1, 1)
            .AddBinding<float3>(0, VkVertexInputRate.Vertex)
            .AddAttribute(0, 0, VkFormat.R32G32B32SFloat, ByteSize.Zero);

        // Alpha holds how much of the scene still shows through, by which anti-aliasing and motion blur know the exhaust.
        var attachment = new VkPipelineColorBlendAttachmentState {

            BlendEnable = true,
            SrcColorBlendFactor = VkBlendFactor.One,
            DstColorBlendFactor = VkBlendFactor.SrcAlpha,
            ColorBlendOp = VkBlendOp.Add,
            SrcAlphaBlendFactor = VkBlendFactor.Zero,
            DstAlphaBlendFactor = VkBlendFactor.SrcAlpha,
            AlphaBlendOp = VkBlendOp.Add,
            ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit,

        };

        var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &attachment };

        // Back-face rasterization guarantees coverage even when the camera flies inside a plume volume;
        // scene occlusion is handled cleanly per pixel via full-res reverse-Z sceneDepth.
        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,
            VertexShader = "plume.vert",
            FragmentShader = "plume.frag",
            VertexInput = vertexInput,
            Cull = VkCullModeFlags.FrontBit,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        var composite = new PipelineDesc {

            RenderPass = target.TransparentPass,
            Layout = _layout,
            VertexShader = "fullscreen.vert",
            FragmentShader = "plume_composite.frag",
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        };

        _compositePipeline = Pipelines.Create(device, shaders, composite);

        _broadPipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = _broadPass,
            Layout = _layout,
            VertexShader = "plume.vert",
            FragmentShader = "plume.frag",
            VertexInput = vertexInput,
            Cull = VkCullModeFlags.FrontBit,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        BroadPass = new BroadPlumes(this);

    }

    // Add it to the renderer too: it draws the half-size volumes ahead of the transparent stage.
    public IRenderPass BroadPass { get; }

    public string Name => "Exhaust plumes";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public double Seconds {

        get => _seconds;
        set => _seconds = (float)(value % 3600.0);

    }

    public void OnResize(VkExtent2D extent) {

        DestroyBroad();
        CreateBroad(extent);
        WriteImageDescriptors();

    }

    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        var columns = _exhaust.Motions.Columns;

        for (var i = 0; i < columns.Length; i++) {

            uniforms.Plumes[i] = columns[i];

        }

        uniforms.PlumeCount = new float4(enabled ? _exhaust.Motions.Count : 0, 0.0f, 0.0f, 0.0f);

    }

    public void Upload(in FrameContext frame) {

        var volumes = _exhaust.Volumes;
        var count = volumes.Length;

        _volumeCounts[frame.FrameIndex] = count;
        _broadCounts[frame.FrameIndex] = 0;

        if (count == 0) {

            return;

        }

        var volBytes = _volumeMapped[frame.FrameIndex].AsSpan<byte>();

        MemoryMarshal.Write(volBytes, new int4(count, 0, 0, 0));
        _exhaust.Currents.CopyTo(MemoryMarshal.Cast<byte, GpuPlumeCurrent>(volBytes[HeaderBytes..VolumeStart]));

        // The broad volumes go last, so each kind is one run of instances.
        var records = MemoryMarshal.Cast<byte, GpuPlumeVolume>(volBytes[VolumeStart..]);
        var sharp = 0;
        var broad = 0;

        foreach (ref readonly var volume in volumes) {

            if (volume.Bounds.Z > 0.5f) {

                records[count - ++broad] = volume;

            } else {

                records[sharp++] = volume;

            }

        }

        _broadCounts[frame.FrameIndex] = broad;

        var layers = _exhaust.Layers;

        if (layers.Length > 0) {

            layers.CopyTo(_layerMapped[frame.FrameIndex].AsSpan<GpuEffectLayer>());

        }

        var hulls = _exhaust.Hulls;
        var hullIndices = _exhaust.HullIndices;
        var hullSpan = _hullMapped[frame.FrameIndex].AsSpan<byte>();
        var hullTableBytes = ExhaustSystem.MaxHulls * HullBytes;

        MemoryMarshal.Write(hullSpan, new int4(hulls.Length, hullIndices.Length, 0, 0));

        if (hulls.Length > 0) {

            hulls.CopyTo(MemoryMarshal.Cast<byte, GpuHullSdf>(hullSpan.Slice(HeaderBytes, hullTableBytes)));

        }

        if (hullIndices.Length > 0) {

            hullIndices.CopyTo(MemoryMarshal.Cast<byte, int>(hullSpan[(HeaderBytes + hullTableBytes)..]));

        }

    }

    public void Record(in FrameContext frame) {

        var broad = _broadCounts[frame.FrameIndex];

        if (broad > 0) {

            Bind(frame, _compositePipeline, 1.0f);
            frame.CommandBuffer.Draw(3, 1, 0, 0);

        }

        Draw(frame, _pipeline, 0, _volumeCounts[frame.FrameIndex] - broad, 1.0f);

    }

    private unsafe void RecordBroad(in FrameContext frame) {

        var broad = _broadCounts[frame.FrameIndex];

        if (broad == 0) {

            return;

        }

        var cmd = frame.CommandBuffer;

        var clear = new VkClearValue { Color = new VkClearColorValue { Float32 = new float4(0, 0, 0, 1) } };

        cmd.BeginRenderPass(new VkRenderPassBeginInfo {

            RenderPass = _broadPass,
            Framebuffer = _broadFramebuffer,
            RenderArea = new VkRect2D(_broadExtent),
            ClearValueCount = 1,
            ClearValues = &clear,

        }, VkSubpassContents.Inline);

        // Pixel n lies over the scene's pixel 2n.
        cmd.SetViewport(0, [new VkViewport { X = 0.25f, Y = 0.25f, Width = frame.Extent.Width * 0.5f, Height = frame.Extent.Height * 0.5f, MinDepth = 0, MaxDepth = 1 }]);
        cmd.SetScissor(0, [new VkRect2D(_broadExtent)]);

        Draw(frame, _broadPipeline, _volumeCounts[frame.FrameIndex] - broad, broad, 2.0f);

        cmd.EndRenderPass();

    }

    private void Bind(in FrameContext frame, VkPipeline pipeline, float pixelSize) {

        var cmd = frame.CommandBuffer;
        var push = new PlumePush {

            Params = new float4(0.0f, _seconds, _exhaust.Debug.RadianceScale, pixelSize),
            Tuning = new float4(1.0f, _exhaust.Debug.DiamondBoost, _exhaust.Debug.TurbulenceBoost, 0.0f),

        };

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _sets[frame.FrameIndex], []);
        cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, push);

    }

    private void Draw(in FrameContext frame, VkPipeline pipeline, int first, int count, float pixelSize) {

        if (count == 0) {

            return;

        }

        var cmd = frame.CommandBuffer;

        Bind(frame, pipeline, pixelSize);
        cmd.BindVertexBuffer(0, _vertexBuffer.VkBuffer);
        cmd.BindIndexBuffer(_indexBuffer.VkBuffer, ByteSize.Zero, VkIndexType.UInt32);
        cmd.DrawIndexed(_indexCount, count, 0, 0, first);

    }

    private unsafe void CreateBroad(VkExtent2D extent) {

        _broadExtent = new VkExtent2D { Width = (extent.Width + 1) / 2, Height = (extent.Height + 1) / 2 };

        var image = _device.CreateImage(new ImageEx.CreateInfo {

            Name = "BroadPlumes",
            ImageType = VkImageType._2D,
            ImageFormat = HdrTarget.ColorFormat,
            ImageExtent = new VkExtent3D { Width = _broadExtent.Width, Height = _broadExtent.Height, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _broad = image;
        _broadView = image.CreateImageView(VkImageViewType._2D, image.GetFullRange(VkImageAspectFlags.ColorBit), null);

        var view = _broadView.VkImageView;

        _broadFramebuffer = _device.CreateFramebuffer(new VkFramebufferCreateInfo {

            RenderPass = _broadPass,
            AttachmentCount = 1,
            Attachments = &view,
            Width = _broadExtent.Width,
            Height = _broadExtent.Height,
            Layers = 1,

        }, null);

    }

    private void DestroyBroad() {

        if (_broad is null) {

            return;

        }

        _device.DestroyFramebuffer(_broadFramebuffer, null);
        _broadView.Dispose();
        _broad?.Dispose();
        _broad = null;

    }

    private void WriteImageDescriptors() {

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            Descriptors.WriteImage(_device, _sets[i], 0, _target.DepthView, _pointSampler, VkImageLayout.DepthStencilReadOnlyOptimal);
            Descriptors.WriteImage(_device, _sets[i], 4, _broadView.VkImageView, _pointSampler, VkImageLayout.ShaderReadOnlyOptimal);

        }

    }

    private static BufferEx CreateStorageBuffer(DeviceEx device, string name, ByteSize size) {

        return device.CreateBuffer(new BufferEx.CreateInfo {

            Name = name,
            BufferSize = size,
            BufferUsage = VkBufferUsageFlags.StorageBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

    }

    // Builds a unit closed cylinder (xy on unit circle, z in [0, 1]) with outward CCW winding.
    private static (BufferEx Vertex, BufferEx Index, int IndexCount) CreateFrustumMesh(DeviceEx device) {

        var vertexCount = FrustumSides * 2 + 2;
        var indexCount = FrustumSides * 12;

        var vb = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "PlumeFrustumVertices",
            BufferSize = ByteSize.Of<float3>(vertexCount),
            BufferUsage = VkBufferUsageFlags.VertexBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        var ib = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "PlumeFrustumIndices",
            BufferSize = ByteSize.Of<uint>(indexCount),
            BufferUsage = VkBufferUsageFlags.IndexBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        using (var vm = vb.Map()) {

            var verts = vm.AsSpan<float3>();

            // Inflate unit circle slightly by 1/cos(pi/N) so the inscribed polygon strictly contains the unit circle.
            var circum = 1.0f / MathF.Cos(MathF.PI / FrustumSides);

            for (var i = 0; i < FrustumSides; i++) {

                var angle = MathF.Tau * i / FrustumSides;
                var x = MathF.Cos(angle) * circum;
                var y = MathF.Sin(angle) * circum;

                verts[i] = new float3(x, y, 0.0f);
                verts[FrustumSides + i] = new float3(x, y, 1.0f);

            }

            verts[FrustumSides * 2] = new float3(0.0f, 0.0f, 0.0f);
            verts[FrustumSides * 2 + 1] = new float3(0.0f, 0.0f, 1.0f);

        }

        using (var im = ib.Map()) {

            var idx = im.AsSpan<uint>();
            var bottomCenter = (uint)(FrustumSides * 2);
            var topCenter = (uint)(FrustumSides * 2 + 1);
            var w = 0;

            for (var i = 0; i < FrustumSides; i++) {

                var next = (i + 1) % FrustumSides;
                var b0 = (uint)i;
                var b1 = (uint)next;
                var t0 = (uint)(FrustumSides + i);
                var t1 = (uint)(FrustumSides + next);

                // Side quad (outward CCW).
                idx[w++] = b0;
                idx[w++] = b1;
                idx[w++] = t1;
                idx[w++] = b0;
                idx[w++] = t1;
                idx[w++] = t0;

                // Bottom cap at z = 0 (outward -Z).
                idx[w++] = bottomCenter;
                idx[w++] = b1;
                idx[w++] = b0;

                // Top cap at z = 1 (outward +Z).
                idx[w++] = topCenter;
                idx[w++] = t0;
                idx[w++] = t1;

            }

        }

        return (vb, ib, indexCount);

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipeline(_broadPipeline, null);
        _device.DestroyPipeline(_compositePipeline, null);

        DestroyBroad();
        _device.DestroyRenderPass(_broadPass, null);
        _device.DestroyPipelineLayout(_layout, null);
        _vertexBuffer.Dispose();
        _indexBuffer.Dispose();

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _volumeMapped[i].Dispose();
            _volumeBuffers[i].Dispose();
            _layerMapped[i].Dispose();
            _layerBuffers[i].Dispose();
            _hullMapped[i].Dispose();
            _hullBuffers[i].Dispose();

        }

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_pointSampler, null);

    }

    private sealed class BroadPlumes(PlumeRenderer renderer) : IRenderPass {

        public string Name => "Broad plumes";

        public RenderStage Stage => RenderStage.AfterOpaque;

        public bool Enabled {

            get => renderer.Enabled;
            set => renderer.Enabled = value;

        }

        public void Record(in FrameContext frame) => renderer.RecordBroad(frame);

        public void Dispose() { }

    }

}
