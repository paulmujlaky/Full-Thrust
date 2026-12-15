using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;

namespace FullThrust.Game.Rendering.Weather;

public sealed class ClimateAtlas : IDisposable {

    public const int Width = 1024;
    public const int Height = 512;
    public const int Layers = SurfaceClimateMap.Layers;

    private const int TexelBytes = 8;

    private readonly DeviceEx _device;
    private readonly ImageEx _image;
    private readonly ImageViewEx _view;
    private readonly BufferEx _staging;
    private readonly MappedMemory _stagingMapped;

    private CelestialBody? _body;
    private Task<Half[]>? _building;

    public ClimateAtlas(GpuUploader uploader, CelestialSystem system) {

        _device = uploader.Device;

        _image = _device.CreateImage(new ImageEx.CreateInfo {

            Name = "ClimateAtlas",
            ImageType = VkImageType._2D,
            ImageFormat = VkFormat.R16G16B16A16SFloat,
            ImageExtent = new VkExtent3D { Width = Width, Height = Height, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = Layers,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _view = _image.CreateImageView(VkImageViewType._2DArray, _image.GetFullRange(VkImageAspectFlags.ColorBit), null);

        _staging = _device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "ClimateAtlasStaging",
            BufferSize = new ByteSize((nuint)(Width * Height * Layers * TexelBytes)),
            BufferUsage = VkBufferUsageFlags.TransferSrcBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        _stagingMapped = _staging.Map();

        foreach (var body in system.Bodies) {

            if (body.Clouds is not null) {

                _body = body;
                break;

            }

        }

        Bake(_body).AsSpan().CopyTo(_stagingMapped.AsSpan<Half>());

        var cmd = uploader.Commands;

        Transition(cmd, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, VkAccessFlags.None, VkAccessFlags.TransferWriteBit, VkPipelineStageFlags.TopOfPipeBit);
        Copy(cmd);
        Transition(cmd, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit, VkPipelineStageFlags.TransferBit);

        uploader.Flush();

    }

    public VkImageView View => _view.VkImageView;

    public void Update(CelestialBody? body) {

        if (body is null || body == _body || _building is not null) {

            return;

        }

        _body = body;
        _building = Task.Run(() => Bake(body));

    }

    public void Upload(CommandBuffer cmd) {

        if (_building is not { IsCompleted: true } building) {

            return;

        }

        _building = null;

        if (!building.IsCompletedSuccessfully) {

            return;

        }

        building.Result.AsSpan().CopyTo(_stagingMapped.AsSpan<Half>());

        Transition(cmd, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.TransferDstOptimal, VkAccessFlags.ShaderReadBit, VkAccessFlags.TransferWriteBit, VkPipelineStageFlags.AllCommandsBit);
        Copy(cmd);
        Transition(cmd, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit, VkPipelineStageFlags.TransferBit);

    }

    private static Half[] Bake(CelestialBody? body) {

        var total = Width * Height * SurfaceClimateMap.ChannelsPerLayer * Layers;
        var texels = new Half[total];

        if (body?.Terrain is not PlanetTerrain terrain || body.Clouds is not { } clouds) {

            return texels;

        }

        var map = SurfaceClimateMap.Build(terrain.Landmass, terrain.Climate, body.Radius, Width, Height, clouds.WeatherLongitudeDeg * Math.PI / 180);

        for (var i = 0; i < texels.Length; i++) {

            texels[i] = (Half)map[i];

        }

        return texels;

    }

    private void Copy(CommandBuffer cmd) {

        var layerBytes = (ulong)(Width * Height * TexelBytes);

        Span<VkBufferImageCopy> regions = stackalloc VkBufferImageCopy[Layers];

        for (var layer = 0; layer < Layers; layer++) {

            regions[layer] = new VkBufferImageCopy {

                BufferOffset = new ByteSize64((ulong)layer * layerBytes),
                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = 0, BaseArrayLayer = layer, LayerCount = 1 },
                ImageExtent = new VkExtent3D { Width = Width, Height = Height, Depth = 1 },

            };

        }

        cmd.CopyBufferToImage(_staging.VkBuffer, _image.VkImage, VkImageLayout.TransferDstOptimal, regions);

    }

    private void Transition(CommandBuffer cmd, VkImageLayout from, VkImageLayout to, VkAccessFlags srcAccess, VkAccessFlags dstAccess, VkPipelineStageFlags srcStage) {

        var dstStage = to == VkImageLayout.TransferDstOptimal ? VkPipelineStageFlags.TransferBit : VkPipelineStageFlags.AllCommandsBit;

        cmd.PipelineBarrier(srcStage, dstStage, VkDependencyFlags.None, [], [], [

            new VkImageMemoryBarrier {

                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
                OldLayout = from,
                NewLayout = to,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = _image.VkImage,
                SubresourceRange = _image.GetFullRange(VkImageAspectFlags.ColorBit),

            },

        ]);

    }

    public void Dispose() {

        _building?.Wait();
        _stagingMapped.Dispose();
        _staging.Dispose();
        _view.Dispose();
        _image.Dispose();

    }

}
