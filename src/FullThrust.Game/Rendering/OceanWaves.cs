using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Rendering;

namespace FullThrust.Game.Rendering;

// Mirrors WavePush in Shaders/ocean_fft.glsl.
[StructLayout(LayoutKind.Sequential)]
public struct WavePush {

    public int4 Mode;
    public float4 Patches;
    public float4 Variances;

}

// A wind sea as three nested FFT cascades (Tessendorf 2001), advanced every frame and sampled by the water's shading through GlobalBindings.OceanWaves.
public sealed class OceanWaves : IRenderPass {

    // Must match WaveSize, WaveCascades and WaveFields in ocean_fft.glsl, and WavePatches and ReferenceWind in ocean.glsl.
    public const int Size = 256;
    public const int Cascades = 3;
    private const int Fields = 3;

    public const double ReferenceWind = 10;

    // Share of the Cox-Munk slope variance the cascades carry; ripples shorter than OceanSpectrum.ShortestWave hold the rest as roughness.
    public const double ResolvedShare = 0.75;

    // Patch sides whose ratios are far from whole numbers, so the cascades never repeat together.
    public static ReadOnlySpan<double> Patches => [287.3, 41.71, 6.317];

    private const int Choppiness = 1200;
    private const int Seed = 7741;

    // Float4s in FrameUniforms.Waves; must match waves in common.glsl.
    public const int FrameVectors = 6;

    // The second lookup of each cascade turns this far off the first, so the two never share a period; must match WaveCopyTurn in ocean.glsl.
    public const double CopyTurn = 0.55;

    // Prevailing winds in the body frame and the regions each rules, so the swell comes from a different quarter on each coast.
    private static readonly double3[] Winds = [new(0.80, 0.31, 0.52), new(-0.45, 0.62, -0.64), new(-0.28, -0.74, 0.61)];
    private static readonly double3[] WindRegions = [new(0.3, 0.9, -0.3), new(-0.8, -0.1, 0.6), new(0.5, -0.6, -0.6)];

    // The wave frame about a body-fixed anchor: its east and north, the floating origin's plane coordinates, downwind, and each cascade's lookups at the origin wrapped to one patch in doubles, so pixels need only small offsets in floats.
    public static void Frame(ref WaveVectors waves, double3 anchor, double3 origin, int slot) {

        var up = double3.Normalize(anchor);
        var cross = double3.Cross(double3.UnitY, up);
        var east = cross.LengthSquared() > 1e-12 ? double3.Normalize(cross) : double3.UnitX;
        var north = double3.Cross(up, east);
        var offset = origin - anchor;
        var plane = new double2(double3.Dot(offset, east), double3.Dot(offset, north));
        var downwind = double3.Zero;

        for (var i = 0; i < Winds.Length; i++) {

            downwind += Winds[i] * Math.Exp(3 * double3.Dot(up, double3.Normalize(WindRegions[i])));

        }

        var heading = Math.Atan2(double3.Dot(downwind, north), double3.Dot(downwind, east));

        waves[0] = new float4((float)east.X, (float)east.Y, (float)east.Z, (float)plane.X);
        waves[1] = new float4((float)north.X, (float)north.Y, (float)north.Z, (float)plane.Y);
        waves[2] = new float4((float)Math.Cos(heading), (float)Math.Sin(heading), slot, 1);

        for (var c = 0; c < Cascades; c++) {

            var a = Lookup(plane, heading, Patches[c], 0);
            var b = Lookup(plane, heading + CopyTurn, Patches[c], 0.5);

            waves[3 + c] = new float4((float)a.X, (float)a.Y, (float)b.X, (float)b.Y);

        }

    }

    // Patch coordinates of a plane point with the spectrum's +x turned downwind, wrapped to [0, 1).
    private static double2 Lookup(double2 plane, double heading, double patch, double shift) {

        var cos = Math.Cos(heading);
        var sin = Math.Sin(heading);
        var u = (cos * plane.X + sin * plane.Y) / patch + shift;
        var v = (-sin * plane.X + cos * plane.Y) / patch + shift * 0.6;

        return new double2(u - Math.Floor(u), v - Math.Floor(v));

    }

    private readonly DeviceEx _device;
    private readonly BufferEx _spectrum;
    private readonly BufferEx _fields;
    private readonly ImageEx _image;
    private readonly ImageViewEx _sampled;
    private readonly ImageViewEx _written;
    private readonly VkSampler _sampler;
    private bool _ready;
    private readonly VkDescriptorSetLayout _layout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly ComputeKernel _evolve;
    private readonly ComputeKernel _transform;
    private readonly ComputeKernel _assemble;

    private readonly WavePush _push;

    // Levels down to one texel; must match WaveLevels in ocean.glsl.
    public const int Levels = 9;

    // Slopes for each cascade, then its heights; must match WaveCascades in ocean.glsl.
    private const int Layers = 2 * Cascades;

    public OceanWaves(DeviceEx device, GpuUploader uploader, ShaderLibrary shaders, FrameResources frames, float anisotropy) {

        _device = device;

        var cascades = OceanSpectrum.Cascades(Patches);
        var amplitudes = new float4[Size * Size * Cascades];
        Span<double> variances = stackalloc double[Cascades];

        OceanSpectrum.Generate(Size, cascades, ReferenceWind, ResolvedShare, Seed, amplitudes, variances);

        _push = new WavePush {

            Mode = new int4(0, Choppiness, 0, 0),
            Patches = new float4((float)Patches[0], (float)Patches[1], (float)Patches[2], 0),
            Variances = new float4((float)variances[0], (float)variances[1], (float)variances[2], 0),

        };

        _spectrum = uploader.CreateDeviceBuffer<float4>("OceanSpectrum", amplitudes, VkBufferUsageFlags.StorageBufferBit);
        uploader.Flush();

        _fields = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "OceanFields",
            BufferSize = ByteSize.Of<float2>(Size * Size * Cascades * Fields),
            BufferUsage = VkBufferUsageFlags.StorageBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        // A mip chain per cascade, so a pixel spanning many waves reads their mean slope and, from the mean square, the variance it hides.
        _image = device.CreateImage(new ImageEx.CreateInfo {

            Name = "OceanWaves",
            ImageType = VkImageType._2D,
            ImageFormat = VkFormat.R16G16B16A16SFloat,
            ImageExtent = new VkExtent3D { Width = Size, Height = Size, Depth = 1 },
            ImageMipLevels = Levels,
            ImageArrayLayers = Layers,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.StorageBit | VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _sampled = _image.CreateImageView(VkImageViewType._2DArray, _image.GetFullRange(VkImageAspectFlags.ColorBit), null);
        _written = _image.CreateImageView(VkImageViewType._2DArray, Range(0, 1), null);

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.Repeat,
            AddressModeW = VkSamplerAddressMode.Repeat,
            AnisotropyEnable = anisotropy > 1,
            MaxAnisotropy = Math.Min(anisotropy, 8.0f),
            MaxLod = Levels,

        }, null);

        _layout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.StorageBuffer, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageBuffer, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 2 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 },

        ]);

        _set = Descriptors.Allocate(device, _pool, _layout);

        Descriptors.WriteStorageBuffer(device, _set, 0, _spectrum.VkBuffer, ByteSize.Of<float4>(amplitudes.Length));
        Descriptors.WriteStorageBuffer(device, _set, 1, _fields.VkBuffer, ByteSize.Of<float2>(Size * Size * Cascades * Fields));
        Descriptors.WriteStorageImage(device, _set, 2, _written.VkImageView);

        frames.WriteImage(GlobalBindings.OceanWaves, _sampled.VkImageView, _sampler, VkImageLayout.General);

        _evolve = new ComputeKernel(device, shaders, "ocean_spectrum.comp", frames.SetLayout, _layout, ByteSize.Of<WavePush>());
        _transform = new ComputeKernel(device, shaders, "ocean_fft.comp", frames.SetLayout, _layout, ByteSize.Of<WavePush>());
        _assemble = new ComputeKernel(device, shaders, "ocean_assemble.comp", frames.SetLayout, _layout, ByteSize.Of<WavePush>());

    }

    public string Name => "Ocean waves";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;
        var push = _push;
        var image = _image.VkImage;

        if (!_ready) {

            Barrier(cmd, Range(0, Levels), VkImageLayout.Undefined, VkAccessFlags.None, VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit, VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.ComputeShaderBit);

            _ready = true;

        }

        Barriers.ShadersToCompute(cmd);

        _evolve.Dispatch(cmd, frame.FrameSet, _set, push, Size / 16, Size / 16, Cascades);
        Barriers.ComputeToShaders(cmd);

        _transform.Dispatch(cmd, frame.FrameSet, _set, push, Size, Cascades * Fields, 1);
        Barriers.ComputeToShaders(cmd);

        push.Mode.X = 1;

        _transform.Dispatch(cmd, frame.FrameSet, _set, push, Size, Cascades * Fields, 1);
        Barriers.ComputeToShaders(cmd);

        _assemble.Dispatch(cmd, frame.FrameSet, _set, push, Size / 8, Size / 8, Cascades);

        // The assembled level feeds the blits, and last frame's reads of the smaller levels finish before they are overwritten.
        Barrier(cmd, Range(0, 1), VkImageLayout.General, VkAccessFlags.ShaderWriteBit, VkAccessFlags.TransferReadBit, VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit);
        Barrier(cmd, Range(1, Levels - 1), VkImageLayout.General, VkAccessFlags.None, VkAccessFlags.TransferWriteBit, VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit);

        for (var level = 1; level < Levels; level++) {

            var source = Size >> (level - 1);
            var blit = new VkImageBlit {

                SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level - 1, LayerCount = Layers },
                DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, LayerCount = Layers },

            };

            blit.SrcOffsets[1] = new VkOffset3D { X = source, Y = source, Z = 1 };
            blit.DstOffsets[1] = new VkOffset3D { X = source / 2, Y = source / 2, Z = 1 };

            cmd.BlitImage(image, VkImageLayout.General, image, VkImageLayout.General, [blit], VkFilter.Linear);
            Barrier(cmd, Range(level, 1), VkImageLayout.General, VkAccessFlags.TransferWriteBit, VkAccessFlags.TransferReadBit, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit);

        }

        Barrier(cmd, Range(0, Levels), VkImageLayout.General, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit);

    }

    private static VkImageSubresourceRange Range(int level, int levels) => new() { AspectMask = VkImageAspectFlags.ColorBit, BaseMipLevel = level, LevelCount = levels, LayerCount = Layers };

    private void Barrier(CommandBuffer cmd, VkImageSubresourceRange range, VkImageLayout from, VkAccessFlags srcAccess, VkAccessFlags dstAccess, VkPipelineStageFlags srcStage, VkPipelineStageFlags dstStage) {

        cmd.PipelineBarrier(srcStage, dstStage, VkDependencyFlags.None, [], [], [

            new VkImageMemoryBarrier {

                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
                OldLayout = from,
                NewLayout = VkImageLayout.General,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = _image.VkImage,
                SubresourceRange = range,

            },

        ]);

    }

    public void Dispose() {

        _evolve.Dispose();
        _transform.Dispose();
        _assemble.Dispose();
        _written.Dispose();
        _sampled.Dispose();
        _image.Dispose();
        _fields.Dispose();
        _spectrum.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);
        _device.DestroySampler(_sampler, null);

    }

}
