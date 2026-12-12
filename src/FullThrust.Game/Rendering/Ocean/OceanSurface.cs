using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Terrain;
using FullThrust.Game.Terrain;

namespace FullThrust.Game.Rendering.Ocean;

public enum WaterQuality {

    Low,
    Medium,
    High,

}

// Mirrors OceanPush in Shaders/ocean_surface.glsl.
[StructLayout(LayoutKind.Sequential)]
public struct OceanPush {

    // x, y: grid vertices across and down; z: how far past the screen's edges the grid reaches, in NDC; w: quality, 0 low to 2 high.
    public float4 Grid;

    // Each bathymetry map: its centre relative to the floating origin in plane metres, its side, 1 when it holds data.
    public float4 NearMap;
    public float4 FarMap;

    // The body's deep and shallow water colours.
    public float4 DeepColor;
    public float4 ShallowColor;

    // The body's beach sand, which floors the shallows.
    public float4 Sand;

}

// The sea as its own surface (after Bruneton et al. 2010 and Scatterer): a grid of about one vertex per few pixels projected from the screen onto the sea-level sphere out to the horizon and displaced by every wave it can resolve, drawn over the opaque scene, whose sea floor it sees through and lights; then the lakes the terrain marked.
public sealed class OceanSurface : IRenderPass, IFrameUploader, IResizeListener {

    // Of the screen, the grid reaches this far past each edge, so waves displaced in from outside it are drawn.
    private const float Margin = 0.15f;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly TerrainRenderer _terrain;
    private readonly OceanBathymetry _bathymetry;

    private readonly RenderTexture _underlayColor;
    private readonly RenderTexture _underlayDepth;
    private readonly RenderTexture _underlayVelocity;

    private readonly VkSampler _pointSampler;
    private readonly VkSampler _linearSampler;

    private readonly VkDescriptorSetLayout _copyLayout;
    private readonly VkDescriptorSetLayout _drawLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _copySet;
    private readonly VkDescriptorSet _drawSet;

    private readonly ComputeKernel _copy;

    private readonly VkRenderPass _renderPass;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;
    private readonly VkPipeline _lakePipeline;

    private VkFramebuffer _framebuffer;

    // Two triangles per grid cell, sharing their corners with the neighbouring cells.
    private BufferEx _indices;
    private int _across;
    private int _down;

    private OceanPush _push;
    private bool _placed;

    public OceanSurface(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, TerrainRenderer terrain, WaterQuality quality) {

        _device = device;
        _target = target;
        _terrain = terrain;
        _bathymetry = new OceanBathymetry(device);

        Quality = quality;

        _underlayColor = new RenderTexture(device, "OceanUnderlayColor", HdrTarget.ColorFormat, target.Extent.Width, target.Extent.Height);
        _underlayDepth = new RenderTexture(device, "OceanUnderlayDepth", VkFormat.R32SFloat, target.Extent.Width, target.Extent.Height);
        _underlayVelocity = new RenderTexture(device, "OceanUnderlayVelocity", HdrTarget.VelocityFormat, target.Extent.Width, target.Extent.Height);

        _pointSampler = CreateSampler(device, VkFilter.Nearest);
        _linearSampler = CreateSampler(device, VkFilter.Linear);

        _copyLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(3, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(5, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _drawLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(3, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _pool = Descriptors.CreatePool(device, 2, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 7 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 3 },

        ]);

        _copySet = Descriptors.Allocate(device, _pool, _copyLayout);
        _drawSet = Descriptors.Allocate(device, _pool, _drawLayout);

        _copy = new ComputeKernel(device, shaders, "ocean_underlay.comp", _copyLayout, ByteSize.Zero);

        // Colour and depth carry on from the opaque pass, and the sea writes motion into the prepass's velocity.
        _renderPass = RenderPasses.CreateMulti(device, [

            new AttachmentDesc {

                Format = HdrTarget.ColorFormat,
                Load = VkAttachmentLoadOp.Load,
                Store = VkAttachmentStoreOp.Store,
                Initial = VkImageLayout.ShaderReadOnlyOptimal,
                Subpass = VkImageLayout.ColorAttachmentOptimal,
                Final = VkImageLayout.ShaderReadOnlyOptimal,

            },

            new AttachmentDesc {

                Format = HdrTarget.VelocityFormat,
                Load = VkAttachmentLoadOp.Load,
                Store = VkAttachmentStoreOp.Store,
                Initial = VkImageLayout.ShaderReadOnlyOptimal,
                Subpass = VkImageLayout.ColorAttachmentOptimal,
                Final = VkImageLayout.ShaderReadOnlyOptimal,

            },

        ], new AttachmentDesc {

            Format = HdrTarget.DepthFormat,
            Load = VkAttachmentLoadOp.Load,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.DepthStencilReadOnlyOptimal,
            Subpass = VkImageLayout.DepthStencilAttachmentOptimal,
            Final = VkImageLayout.DepthStencilReadOnlyOptimal,

        });

        _layout = device.CreatePipelineLayout([frames.SetLayout, _drawLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<OceanPush>() },

        ], null);

        unsafe {

            var attachments = stackalloc VkPipelineColorBlendAttachmentState[2];

            attachments[0] = new VkPipelineColorBlendAttachmentState { ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit };
            attachments[1] = new VkPipelineColorBlendAttachmentState { ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit };

            var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 2, Attachments = attachments };

            _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

                RenderPass = _renderPass,
                Layout = _layout,
                VertexShader = "ocean.vert",
                FragmentShader = "ocean.frag",
                Cull = VkCullModeFlags.None,
                Blend = &blend,
                Depth = DepthMode.TestWrite,

            });

            // Lakes keep the depth and motion the terrain wrote for them.
            attachments[1].ColorWriteMask = 0;

            _lakePipeline = Pipelines.Create(device, shaders, new PipelineDesc {

                RenderPass = _renderPass,
                Layout = _layout,
                VertexShader = "fullscreen.vert",
                FragmentShader = "lake.frag",
                Cull = VkCullModeFlags.None,
                Blend = &blend,
                Depth = DepthMode.Equal,

            });

        }

        CreateGrid(target.Extent);
        CreateFramebuffer();
        WriteDescriptors();

    }

    public string Name => "Ocean";

    public RenderStage Stage => RenderStage.Water;

    public bool Enabled { get; set; } = true;

    public WaterQuality Quality { get; }

    // Screen pixels between grid vertices: finer grids carry shorter waves into the geometry.
    private int CellPixels => Quality switch {

        WaterQuality.Low => 12,
        WaterQuality.Medium => 8,
        _ => 6,

    };

    private static VkSampler CreateSampler(DeviceEx device, VkFilter filter) {

        return device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = filter,
            MinFilter = filter,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

    }

    public void OnResize(VkExtent2D extent) {

        _underlayColor.Resize(extent.Width, extent.Height);
        _underlayDepth.Resize(extent.Width, extent.Height);
        _underlayVelocity.Resize(extent.Width, extent.Height);
        _device.DestroyFramebuffer(_framebuffer, null);
        _indices.Dispose();

        CreateGrid(extent);
        CreateFramebuffer();
        WriteDescriptors();

    }

    private void CreateGrid(VkExtent2D extent) {

        var cells = CellPixels;

        _across = (int)Math.Ceiling(extent.Width * (1 + Margin) / cells) + 1;
        _down = (int)Math.Ceiling(extent.Height * (1 + Margin) / cells) + 1;

        var count = (_across - 1) * (_down - 1) * 6;

        _indices = _device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "OceanGrid.Indices",
            BufferSize = ByteSize.Of<uint>(count),
            BufferUsage = VkBufferUsageFlags.IndexBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        using var mapped = _indices.Map();
        var indices = mapped.AsSpan<uint>();
        var i = 0;

        for (var y = 0; y < _down - 1; y++) {

            for (var x = 0; x < _across - 1; x++) {

                var corner = (uint)(y * _across + x);
                var below = corner + (uint)_across;

                indices[i++] = corner;
                indices[i++] = corner + 1;
                indices[i++] = below;
                indices[i++] = corner + 1;
                indices[i++] = below + 1;
                indices[i++] = below;

            }

        }

    }

    private unsafe void CreateFramebuffer() {

        var attachments = stackalloc VkImageView[3];

        attachments[0] = _target.ColorView;
        attachments[1] = _target.VelocityView;
        attachments[2] = _target.DepthView;

        _framebuffer = _device.CreateFramebuffer(new VkFramebufferCreateInfo {

            RenderPass = _renderPass,
            AttachmentCount = 3,
            Attachments = attachments,
            Width = _target.Extent.Width,
            Height = _target.Extent.Height,
            Layers = 1,

        }, null);

    }

    private void WriteDescriptors() {

        Descriptors.WriteImage(_device, _copySet, 0, _target.ColorView, _pointSampler);
        Descriptors.WriteImage(_device, _copySet, 1, _target.DepthView, _pointSampler, VkImageLayout.DepthStencilReadOnlyOptimal);
        Descriptors.WriteStorageImage(_device, _copySet, 2, _underlayColor.View);
        Descriptors.WriteStorageImage(_device, _copySet, 3, _underlayDepth.View);
        Descriptors.WriteImage(_device, _copySet, 4, _target.VelocityView, _pointSampler);
        Descriptors.WriteStorageImage(_device, _copySet, 5, _underlayVelocity.View);

        Descriptors.WriteImage(_device, _drawSet, 0, _underlayColor.View, _linearSampler, VkImageLayout.General);
        Descriptors.WriteImage(_device, _drawSet, 1, _underlayDepth.View, _pointSampler, VkImageLayout.General);
        Descriptors.WriteImage(_device, _drawSet, 2, _bathymetry.View, _linearSampler);
        Descriptors.WriteImage(_device, _drawSet, 3, _underlayVelocity.View, _linearSampler, VkImageLayout.General);

    }

    public void Upload(in FrameContext frame) {

        _bathymetry.Upload(frame.CommandBuffer);
        var placement = default(OceanPlacement);

        _placed = Enabled && _terrain.TryPlaceOcean(out placement);

        if (!_placed) {

            return;

        }

        _bathymetry.Update(placement);

        var palette = placement.Body.Palette;

        _push = new OceanPush {

            Grid = new float4(_across, _down, Margin, (float)Quality),
            NearMap = _bathymetry.Window(0, placement),
            FarMap = _bathymetry.Window(1, placement),
            DeepColor = new float4(palette.DeepWater, 0),
            ShallowColor = new float4(palette.ShallowWater, 0),
            Sand = new float4(palette.ChannelColor(TerrainChannel.Beach), 0),

        };

    }

    public void Record(in FrameContext frame) {

        if (!_placed) {

            return;

        }

        var cmd = frame.CommandBuffer;
        var extent = frame.Extent;

        _underlayColor.Prepare(cmd);
        _underlayDepth.Prepare(cmd);
        _underlayVelocity.Prepare(cmd);

        // The opaque scene as it stands, sea floor and all, for the water to look through.
        _copy.Dispatch(cmd, default, _copySet, ComputeKernel.Groups(extent.Width, 8), ComputeKernel.Groups(extent.Height, 8), 1);
        Barriers.ComputeToShaders(cmd);

        unsafe {

            cmd.BeginRenderPass(new VkRenderPassBeginInfo {

                RenderPass = _renderPass,
                Framebuffer = _framebuffer,
                RenderArea = new VkRect2D(extent),

            }, VkSubpassContents.Inline);

        }

        cmd.SetViewport(0, [new VkViewport { X = 0, Y = 0, Width = extent.Width, Height = extent.Height, MinDepth = 0, MaxDepth = 1 }]);
        cmd.SetScissor(0, [new VkRect2D(extent)]);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _drawSet, []);
        cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, _push);

        cmd.BindIndexBuffer(_indices.VkBuffer, ByteSize.Zero, VkIndexType.UInt32);
        cmd.DrawIndexed((_across - 1) * (_down - 1) * 6, 1, 0, 0, 0);

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _lakePipeline);
        cmd.Draw(3, 1, 0, 0);
        cmd.EndRenderPass();

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipeline(_lakePipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _device.DestroyRenderPass(_renderPass, null);
        _device.DestroyFramebuffer(_framebuffer, null);
        _indices.Dispose();
        _copy.Dispose();
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_copyLayout, null);
        _device.DestroyDescriptorSetLayout(_drawLayout, null);
        _device.DestroySampler(_pointSampler, null);
        _device.DestroySampler(_linearSampler, null);
        _underlayColor.Dispose();
        _underlayDepth.Dispose();
        _underlayVelocity.Dispose();
        _bathymetry.Dispose();

    }

}
