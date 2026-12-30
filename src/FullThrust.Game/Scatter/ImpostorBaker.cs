using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Scatter;

// Mirrors the push block in Shaders/impostor_bake.vert.
[StructLayout(LayoutKind.Sequential)]
public struct ImpostorBakePush {

    public float4x4 ViewProjection;

    // xyz towards the viewer, w the bounding radius.
    public float4 Axis;

    // xyz the bounding centre, w the model's height.
    public float4 Center;

    public int4 Kind;

}

// An atlas of plants seen from a hemisphere of directions, a layer each, rendered from their models whenever one is wanted.
public sealed class ImpostorBaker : IDisposable {

    public const int Grid = 8;

    // Texels a side of a frame's last mip: with fewer they bleed between neighbours, and every plant is a box.
    private const int LeastFrame = 8;

    private const VkFormat Format = VkFormat.R8G8B8A8UNorm;
    private const VkFormat DepthFormat = VkFormat.D32SFloat;

    private readonly DeviceEx _device;

    private readonly int _frameSize;
    private readonly int _resolution;
    private readonly int _mipLevels;

    private readonly ImageEx _albedo;
    private readonly ImageEx _normal;
    private readonly ImageEx _depth;
    private readonly ImageViewEx _albedoView;
    private readonly ImageViewEx _normalView;
    private readonly ImageViewEx _depthView;

    private readonly VkRenderPass _renderPass;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    private readonly List<ImageViewEx> _layerViews = [];
    private readonly VkFramebuffer[] _framebuffers;

    public unsafe ImpostorBaker(DeviceEx device, GpuUploader uploader, ShaderLibrary shaders, VkDescriptorSetLayout frameLayout, VkDescriptorSetLayout setLayout, string name, int frameSize, int layers) {

        _device = device;
        _frameSize = frameSize;
        _resolution = Grid * frameSize;
        _mipLevels = 1 + (int)Math.Log2(frameSize / LeastFrame);

        Layers = Math.Max(1, layers);

        _albedo = CreateAtlas(device, name + "Albedo", Layers);
        _normal = CreateAtlas(device, name + "Normal", Layers);
        _albedoView = _albedo.CreateImageView(VkImageViewType._2DArray, _albedo.GetFullRange(VkImageAspectFlags.ColorBit), null);
        _normalView = _normal.CreateImageView(VkImageViewType._2DArray, _normal.GetFullRange(VkImageAspectFlags.ColorBit), null);

        _depth = device.CreateImage(new ImageEx.CreateInfo {

            Name = name + "Depth",
            ImageType = VkImageType._2D,
            ImageFormat = DepthFormat,
            ImageExtent = new VkExtent3D { Width = _resolution, Height = _resolution, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.DepthStencilAttachmentBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _depthView = _depth.CreateImageView(VkImageViewType._2D, _depth.GetFullRange(VkImageAspectFlags.DepthBit), null);

        var color = new AttachmentDesc {

            Format = Format,
            Load = VkAttachmentLoadOp.Clear,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.Undefined,
            Subpass = VkImageLayout.ColorAttachmentOptimal,
            Final = VkImageLayout.TransferSrcOptimal,

        };

        _renderPass = RenderPasses.CreateMulti(device, [color, color], new AttachmentDesc {

            Format = DepthFormat,
            Load = VkAttachmentLoadOp.Clear,
            Store = VkAttachmentStoreOp.DontCare,
            Initial = VkImageLayout.Undefined,
            Subpass = VkImageLayout.DepthStencilAttachmentOptimal,
            Final = VkImageLayout.DepthStencilAttachmentOptimal,

        });

        _layout = device.CreatePipelineLayout([frameLayout, setLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<ImpostorBakePush>() },

        ], null);

        var attachments = stackalloc VkPipelineColorBlendAttachmentState[2];

        for (var i = 0; i < 2; i++) {

            attachments[i] = new VkPipelineColorBlendAttachmentState {

                ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit,

            };

        }

        var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 2, Attachments = attachments };

        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = _renderPass,
            Layout = _layout,
            VertexShader = "impostor_bake.vert",
            FragmentShader = "impostor_bake.frag",
            VertexInput = VertexInput.For<ScatterVertex>(),
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.TestWrite,
            Blend = &blend,

        });

        _framebuffers = new VkFramebuffer[Layers];

        var views = stackalloc VkImageView[3];

        for (var layer = 0; layer < Layers; layer++) {

            var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, BaseArrayLayer = layer, LayerCount = 1 };
            var albedoLayer = _albedo.CreateImageView(VkImageViewType._2D, range, null);
            var normalLayer = _normal.CreateImageView(VkImageViewType._2D, range, null);

            _layerViews.Add(albedoLayer);
            _layerViews.Add(normalLayer);

            views[0] = albedoLayer.VkImageView;
            views[1] = normalLayer.VkImageView;
            views[2] = _depthView.VkImageView;

            _framebuffers[layer] = device.CreateFramebuffer(new VkFramebufferCreateInfo {

                RenderPass = _renderPass,
                AttachmentCount = 3,
                Attachments = views,
                Width = _resolution,
                Height = _resolution,
                Layers = 1,

            }, null);

            // Bound whole before every layer is filled.
            foreach (var image in new[] { _albedo.VkImage, _normal.VkImage }) {

                Barrier(uploader.Commands, image, layer, 0, _mipLevels, VkImageLayout.Undefined, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.None, VkAccessFlags.ShaderReadBit);

            }

        }

    }

    // Renders a prototype into a layer nothing in this frame samples before.
    public unsafe void Bake(CommandBuffer cmd, VkDescriptorSet set, ScatterLibrary library, int prototype, int layer) {

        var clears = stackalloc VkClearValue[3];

        clears[0] = new VkClearValue { Color = new VkClearColorValue { Float32 = new float4(0, 0, 0, 0) } };
        clears[1] = new VkClearValue { Color = new VkClearColorValue { Float32 = new float4(0, 0, 0, 0) } };
        clears[2] = new VkClearValue { DepthStencil = new VkClearDepthStencilValue { Depth = 0.0f } };

        // Frames before this one may still be reading the layer.
        cmd.PipelineBarrier(VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.ColorAttachmentOutputBit, VkDependencyFlags.None, [], [], []);

        cmd.BeginRenderPass(new VkRenderPassBeginInfo {

            RenderPass = _renderPass,
            Framebuffer = _framebuffers[layer],
            RenderArea = new VkRect2D(new VkExtent2D { Width = _resolution, Height = _resolution }),
            ClearValueCount = 3,
            ClearValues = clears,

        }, VkSubpassContents.Inline);

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, set, []);
        cmd.BindVertexBuffer(0, library.Vertices.VkBuffer);
        cmd.BindIndexBuffer(library.Indices.VkBuffer, ByteSize.Zero, VkIndexType.UInt32);

        DrawFrames(cmd, library, prototype);

        cmd.EndRenderPass();

        GenerateMips(cmd, _albedo.VkImage, layer);
        GenerateMips(cmd, _normal.VkImage, layer);

    }

    public int Layers { get; }

    public VkImageView AlbedoView => _albedoView.VkImageView;

    public VkImageView NormalView => _normalView.VkImageView;

    private void DrawFrames(CommandBuffer cmd, ScatterLibrary library, int prototype) {

        var p = library.Prototypes[prototype];
        var center = new float3(p.Bounds.X, p.Bounds.Y, p.Bounds.Z);
        var radius = p.Bounds.W;
        var parts = library.Parts(prototype, 0);

        for (var fy = 0; fy < Grid; fy++) {

            for (var fx = 0; fx < Grid; fx++) {

                var d = FrameDirection(fx, fy);
                var (right, up) = FacingAxes(d);
                var inv = 1 / radius;

                // Orthographic onto the frame: y stays up to match the atlas, and nearer the viewer is deeper in reverse-Z.
                var viewProjection = new float4x4(
                    right.X * inv, up.X * inv, 0.5f * d.X * inv, 0,
                    right.Y * inv, up.Y * inv, 0.5f * d.Y * inv, 0,
                    right.Z * inv, up.Z * inv, 0.5f * d.Z * inv, 0,
                    -float3.Dot(center, right) * inv, -float3.Dot(center, up) * inv, 0.5f - 0.5f * float3.Dot(center, d) * inv, 1);

                var push = new ImpostorBakePush {

                    ViewProjection = viewProjection,
                    Axis = new float4(d, radius),
                    Center = new float4(center, p.Lods.W),
                    Kind = new int4(p.Info.W & 0xFF, 0, 0, 0),

                };

                cmd.SetViewport(0, [new VkViewport { X = fx * _frameSize, Y = fy * _frameSize, Width = _frameSize, Height = _frameSize, MinDepth = 0, MaxDepth = 1 }]);
                cmd.SetScissor(0, [new VkRect2D { Offset = new VkOffset2D { X = fx * _frameSize, Y = fy * _frameSize }, Extent = new VkExtent2D { Width = _frameSize, Height = _frameSize } }]);
                cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, push);

                foreach (var part in parts) {

                    cmd.DrawIndexed(part.IndexCount, 1, part.FirstIndex, part.VertexOffset, 0);

                }

            }

        }

    }

    // Same as FrameDirection and FacingAxes in Shaders/impostor_common.glsl.
    private static float3 FrameDirection(int fx, int fy) {

        var ox = fx / (Grid - 1f) * 2 - 1;
        var oy = fy / (Grid - 1f) * 2 - 1;
        var x = (ox + oy) * 0.5f;
        var z = (ox - oy) * 0.5f;

        return float3.Normalize(new float3(x, 1 - MathF.Abs(x) - MathF.Abs(z), z));

    }

    private static (float3 Right, float3 Up) FacingAxes(float3 d) {

        var r = float3.Cross(float3.UnitY, d);
        var right = float3.Dot(r, r) > 1e-6f ? float3.Normalize(r) : float3.UnitX;

        return (right, float3.Cross(d, right));

    }

    private ImageEx CreateAtlas(DeviceEx device, string name, int layers) {

        return device.CreateImage(new ImageEx.CreateInfo {

            Name = name,
            ImageType = VkImageType._2D,
            ImageFormat = Format,
            ImageExtent = new VkExtent3D { Width = _resolution, Height = _resolution, Depth = 1 },
            ImageMipLevels = _mipLevels,
            ImageArrayLayers = layers,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.SampledBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

    }

    // Premultiplied texels average correctly, so plain linear blits make the chain.
    private void GenerateMips(CommandBuffer cmd, VkImage image, int layer) {

        Barrier(cmd, image, layer, 1, _mipLevels - 1, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, VkAccessFlags.None, VkAccessFlags.TransferWriteBit);

        for (var level = 1; level < _mipLevels; level++) {

            var size = _resolution >> (level - 1);

            var blit = new VkImageBlit {

                SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level - 1, BaseArrayLayer = layer, LayerCount = 1 },
                DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = layer, LayerCount = 1 },

            };

            blit.SrcOffsets[1] = new VkOffset3D { X = size, Y = size, Z = 1 };
            blit.DstOffsets[1] = new VkOffset3D { X = size / 2, Y = size / 2, Z = 1 };

            cmd.BlitImage(image, VkImageLayout.TransferSrcOptimal, image, VkImageLayout.TransferDstOptimal, [blit], VkFilter.Linear);

            Barrier(cmd, image, layer, level - 1, 1, VkImageLayout.TransferSrcOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferReadBit, VkAccessFlags.ShaderReadBit);
            Barrier(cmd, image, layer, level, 1, VkImageLayout.TransferDstOptimal, VkImageLayout.TransferSrcOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.TransferReadBit);

        }

        Barrier(cmd, image, layer, _mipLevels - 1, 1, VkImageLayout.TransferSrcOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferReadBit, VkAccessFlags.ShaderReadBit);

    }

    private static void Barrier(CommandBuffer cmd, VkImage image, int layer, int baseLevel, int levels, VkImageLayout from, VkImageLayout to, VkAccessFlags srcAccess, VkAccessFlags dstAccess) {

        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit | VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.TransferBit | VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [], [], [

            new VkImageMemoryBarrier {

                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
                OldLayout = from,
                NewLayout = to,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = image,
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, BaseMipLevel = baseLevel, LevelCount = levels, BaseArrayLayer = layer, LayerCount = 1 },

            },

        ]);

    }

    public void Dispose() {

        foreach (var framebuffer in _framebuffers) {

            _device.DestroyFramebuffer(framebuffer, null);

        }

        foreach (var view in _layerViews) {

            view.Dispose();

        }

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _device.DestroyRenderPass(_renderPass, null);

        _depthView.Dispose();
        _depth.Dispose();
        _albedoView.Dispose();
        _normalView.Dispose();
        _albedo.Dispose();
        _normal.Dispose();

    }

}
