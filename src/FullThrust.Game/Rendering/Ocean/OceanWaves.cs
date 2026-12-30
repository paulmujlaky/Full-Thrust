using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering.Weather;
using FullThrust.Game.Terrain;

namespace FullThrust.Game.Rendering.Ocean;

// Mirrors WavePush in Shaders/ocean_fft.glsl.
[StructLayout(LayoutKind.Sequential)]
public struct WavePush {

    public int4 Mode;
    public float4 Patches;

    // x choppiness, y share of the foam kept since the last update, z the Jacobian below which crests break, w one over how far below it they are white all over.
    public float4 Shape;

}

// A wind sea as four nested choppy FFT cascades (Tessendorf 2001), from swell kilometres long to centimetre ripples, advanced every frame for the ocean surface and the lakes through GlobalBindings.OceanWaves.
public sealed class OceanWaves : IRenderPass, IFrameUploader, IFrameUniformsWriter {

    // Must match WaveSize, WaveCascades and WaveFields in ocean_fft.glsl, and WavePatches in ocean.glsl.
    public const int Size = 256;
    public const int Cascades = 4;
    private const int Fields = 4;

    // Share of the Cox-Munk slope variance the cascades carry; ripples shorter than OceanSpectrum.ShortestWave hold the rest as roughness. Must match ResolvedShare in ocean.glsl.
    public const double ResolvedShare = 0.85;

    // Patch sides whose ratios are far from whole numbers, so the cascades never repeat together.
    public static ReadOnlySpan<double> Patches => [5471.0, 389.3, 27.83, 1.987];

    private const int Seed = 7741;

    // Float4s in FrameUniforms.Waves; must match waves in common.glsl.
    public const int FrameVectors = 14;

    // Where OceanSurface puts the windows of the near and far bed maps.
    public const int BedVector = 10;

    // Where the ends of the nearest trench below the sea go.
    private const int PitVector = 12;

    // Levels down to one texel; must match WaveLevels in ocean.glsl.
    public const int Levels = 9;

    // Per cascade: the surface, its displacement, then last frame's displacement for motion vectors; must match ocean.glsl. The web of foam lies behind them, in this image only to spare a binding; must match foam_web.glsl.
    private const int Computed = 2 * Cascades;
    private const int WebLayer = 3 * Cascades;
    private const int Layers = WebLayer + 1;

    // Wind changes smaller than this keep the spectrum; larger ones rebuild it off the render thread.
    private const double WindTolerance = 0.12;
    private const double HeadingTolerance = 0.45;

    // Camera height in metres above which the spectrum stops following the wind.
    private const double RetuneCeiling = 20_000;

    // The weather gives the mean flow, near calm where trades and westerlies part; the sea still feels the breezes that average out of it.
    private const double Breeze = 6;

    private const double CalmWind = 1.5;
    private const double GaleWind = 30;

    private readonly DeviceEx _device;
    private readonly TerrainRenderer _terrain;
    private readonly WeatherSystem _weather;

    private readonly BufferEx _spectrum;
    private readonly BufferEx _staging;
    private readonly MappedMemory _stagingMapped;
    private readonly BufferEx _fields;
    private readonly ImageEx _image;
    private readonly ImageViewEx _sampled;
    private readonly ImageViewEx _written;
    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _layout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly ComputeKernel _evolve;
    private readonly ComputeKernel _transform;
    private readonly ComputeKernel _assemble;

    private bool _ready;
    private bool _placed;
    private bool _tuned;

    private double _wind = 7;
    private double _heading;
    private float2 _breaking;
    private double _lastSeconds = double.NaN;
    private float _step;

    private Task<(float4[] Amplitudes, float2 Breaking)>? _building;
    private double _buildingWind;

    public OceanWaves(DeviceEx device, GpuUploader uploader, ShaderLibrary shaders, FrameResources frames, float anisotropy, TerrainRenderer terrain, WeatherSystem weather) {

        _device = device;
        _terrain = terrain;
        _weather = weather;

        var web = Task.Run(() => FoamWeb.Bake(Size));

        (var amplitudes, _breaking) = Generate(_wind);

        _spectrum = uploader.CreateDeviceBuffer<float4>("OceanSpectrum", amplitudes, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit);
        uploader.Flush();

        _staging = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "OceanSpectrumStaging",
            BufferSize = ByteSize.Of<float4>(amplitudes.Length),
            BufferUsage = VkBufferUsageFlags.TransferSrcBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        _stagingMapped = _staging.Map();

        _fields = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "OceanFields",
            BufferSize = ByteSize.Of<float2>(Size * Size * Cascades * Fields),
            BufferUsage = VkBufferUsageFlags.StorageBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        // A mip chain per layer, so a pixel or vertex spanning many waves reads their mean, and from the mean square slope the variance it hides.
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
        _written = _image.CreateImageView(VkImageViewType._2DArray, Range(0, 1, 0, Layers), null);

        FillWeb(uploader, web.Result);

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

    // Wind at ten metres the spectrum was built for, in m/s.
    public double Wind => _wind;

    // Crests sharpen as the sea grows (Scatterer's 0.9 to 2.3).
    public static double Choppiness(double wind) => Math.Clamp(0.65 + 0.075 * wind, 0.9, 2.15);

    // Open coasts nearly always carry some swell from weather far off, building significantly in rough seas.
    public static OceanSwell Swell(double wind) => new(Math.Clamp(0.6 + 0.075 * wind, 0.7, 2.8), 110, 0.45);

    private static (float4[] Amplitudes, float2 Breaking) Generate(double wind) {

        var cascades = OceanSpectrum.Cascades(Patches);
        var amplitudes = new float4[Size * Size * Cascades];
        var variances = new double[Cascades];

        OceanSpectrum.Generate(Size, cascades, wind, ResolvedShare, Seed, amplitudes, variances, Swell(wind));

        var breaking = Whitecaps.Breaking(Size, Patches[Whitecaps.Cascade], amplitudes.AsSpan(Whitecaps.Cascade * Size * Size, Size * Size), Choppiness(wind), wind);

        return (amplitudes, new float2((float)breaking.X, (float)breaking.Y));

    }

    // Clears the waves and lays the foam's web into its layer.
    private void FillWeb(GpuUploader uploader, float4[][] levels) {

        var texels = new Half[4 * levels.Sum(level => level.Length)];
        var copies = new VkBufferImageCopy[levels.Length];
        var start = 0;

        for (var level = 0; level < levels.Length; level++) {

            copies[level] = new VkBufferImageCopy {

                BufferOffset = new ByteSize64((ulong)(start * sizeof(ushort))),
                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = WebLayer, LayerCount = 1 },
                ImageExtent = new VkExtent3D { Width = Size >> level, Height = Size >> level, Depth = 1 },

            };

            foreach (var texel in levels[level]) {

                texels[start++] = (Half)texel.X;
                texels[start++] = (Half)texel.Y;
                texels[start++] = (Half)texel.Z;
                texels[start++] = (Half)texel.W;

            }

        }

        var staging = uploader.Stage<Half>(texels);
        var cmd = uploader.Commands;

        Barrier(cmd, Range(0, Levels, 0, Layers), VkImageLayout.Undefined, VkAccessFlags.None, VkAccessFlags.TransferWriteBit, VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.TransferBit);

        unsafe {

            var clear = new VkClearColorValue();

            cmd.ClearColorImage(_image.VkImage, VkImageLayout.General, &clear, [Range(0, Levels, 0, WebLayer)]);

        }

        cmd.CopyBufferToImage(staging.VkBuffer, _image.VkImage, VkImageLayout.General, copies);
        MemoryBarrier(cmd, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.AllCommandsBit, VkAccessFlags.TransferWriteBit, VkAccessFlags.MemoryReadBit | VkAccessFlags.MemoryWriteBit);
        uploader.Flush();

    }

    // The wave frame about the sea's anchor in render-local axes, the floating origin's place in it, downwind, the origin's place in each cascade's patches wrapped in doubles so pixels need only small offsets in floats, and the camera above the sea.
    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        var seconds = (double)uniforms.Exposure.W;
        var step = double.IsNaN(_lastSeconds) ? 0 : seconds - _lastSeconds;

        _step = (float)(step < 0 ? step + 3600 : step);
        _lastSeconds = seconds;
        uniforms.Waves = default;

        _placed = false;

        if (!enabled || !_terrain.TryPlaceOcean(out var placement)) {

            return;

        }

        _placed = true;

        var wind = new double3(_weather.Wind.X, _weather.Wind.Y, _weather.Wind.Z);
        var speed = Math.Clamp(Math.Sqrt(wind.LengthSquared() + Breeze * Breeze), CalmWind, GaleWind);
        var heading = wind.LengthSquared() > 0.25 ? Math.Atan2(double3.Dot(wind, placement.NorthWorld), double3.Dot(wind, placement.EastWorld)) : _heading;

        // From high up no wave is resolved and the wind under the camera changes by the second, so the sea keeps the spectrum it has instead of rebuilding it again and again.
        if (placement.CameraAltitude < RetuneCeiling || !_tuned) {

            Retune(speed, heading);

        }

        var waves = uniforms.Waves;

        waves[0] = new float4(SpaceMath.ToFloat(placement.EastWorld), (float)placement.OriginPlane.X);
        waves[1] = new float4(SpaceMath.ToFloat(placement.NorthWorld), (float)placement.OriginPlane.Y);
        waves[2] = new float4((float)Math.Cos(_heading), (float)Math.Sin(_heading), placement.Body.Slot, 1);

        for (var c = 0; c < Cascades; c++) {

            var place = SeaPatches.Place(placement.OriginPlane, _heading, Patches[c]);

            waves[3 + c] = new float4((float)place.X, (float)place.Y, (float)place.Z, (float)place.W);

        }

        waves[7] = new float4(SpaceMath.ToFloat(placement.UpWorld), (float)placement.CameraAltitude);
        waves[8] = new float4((float)placement.Radius, (float)_wind, (float)Choppiness(_wind), 0);

        var toBody = doubleQuat.Conjugate(placement.Rotation);

        waves[9] = new float4((float)toBody.X, (float)toBody.Y, (float)toBody.Z, (float)toBody.W);
        waves[PitVector] = placement.PitFrom;
        waves[PitVector + 1] = new float4(placement.PitTo, 0);
        uniforms.Waves = waves;

    }

    // A spectrum for a wind that has changed enough starts building off the render thread; the heading turns with it, so the sea never swings on its own.
    private void Retune(double speed, double heading) {

        if (_building is not null) {

            return;

        }

        var turned = Math.Abs(Math.IEEERemainder(heading - _heading, Math.Tau)) > HeadingTolerance;

        if (Math.Abs(speed - _wind) <= _wind * WindTolerance && !turned && _tuned) {

            return;

        }

        _buildingWind = speed;
        _heading = turned || !_tuned ? heading : _heading;
        _tuned = true;
        _building = Task.Run(() => Generate(speed));

    }

    public void Upload(in FrameContext frame) {

        if (_building is not { IsCompleted: true } building) {

            return;

        }

        _building = null;

        if (!building.IsCompletedSuccessfully) {

            return;

        }

        (var amplitudes, _breaking) = building.Result;

        var cmd = frame.CommandBuffer;
        var size = ByteSize.Of<float4>(amplitudes.Length);

        amplitudes.AsSpan().CopyTo(_stagingMapped.AsSpan<float4>());
        _wind = _buildingWind;

        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [], [], []);
        cmd.CopyBuffer(_staging.VkBuffer, _spectrum.VkBuffer, [new VkBufferCopy { Size = new ByteSize64((ulong)size.Value) }]);

        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit },

        ], [], []);

    }

    public void Record(in FrameContext frame) {

        if (!_placed) {

            return;

        }

        var cmd = frame.CommandBuffer;
        var image = _image.VkImage;
        var push = new WavePush {

            Patches = new float4((float)Patches[0], (float)Patches[1], (float)Patches[2], (float)Patches[3]),
            Shape = new float4((float)Choppiness(_wind), (float)Whitecaps.Kept(_ready ? _step : 0), _breaking.X, _breaking.Y),

        };

        _ready = true;

        // Last frame's displacement moves aside for motion vectors, once every read of it has finished.
        MemoryBarrier(cmd, VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.TransferWriteBit, VkAccessFlags.TransferReadBit | VkAccessFlags.TransferWriteBit);

        Span<VkImageCopy> copies = stackalloc VkImageCopy[Levels];

        for (var level = 0; level < Levels; level++) {

            var side = Size >> level;

            copies[level] = new VkImageCopy {

                SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = Cascades, LayerCount = Cascades },
                DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = Computed, LayerCount = Cascades },
                Extent = new VkExtent3D { Width = side, Height = side, Depth = 1 },

            };

        }

        cmd.CopyImage(image, VkImageLayout.General, image, VkImageLayout.General, copies);
        MemoryBarrier(cmd, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit);

        _evolve.Dispatch(cmd, frame.FrameSet, _set, push, Size / 16, Size / 16, Cascades);
        Barriers.ComputeToShaders(cmd);

        _transform.Dispatch(cmd, frame.FrameSet, _set, push, Size, Cascades * Fields, 1);
        Barriers.ComputeToShaders(cmd);

        push.Mode.X = 1;

        _transform.Dispatch(cmd, frame.FrameSet, _set, push, Size, Cascades * Fields, 1);
        Barriers.ComputeToShaders(cmd);

        _assemble.Dispatch(cmd, frame.FrameSet, _set, push, Size / 8, Size / 8, Cascades);
        MemoryBarrier(cmd, VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.ShaderWriteBit, VkAccessFlags.TransferReadBit | VkAccessFlags.TransferWriteBit);

        for (var level = 1; level < Levels; level++) {

            var source = Size >> (level - 1);
            var blit = new VkImageBlit {

                SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level - 1, LayerCount = Computed },
                DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, LayerCount = Computed },

            };

            blit.SrcOffsets[1] = new VkOffset3D { X = source, Y = source, Z = 1 };
            blit.DstOffsets[1] = new VkOffset3D { X = source / 2, Y = source / 2, Z = 1 };

            cmd.BlitImage(image, VkImageLayout.General, image, VkImageLayout.General, [blit], VkFilter.Linear);
            MemoryBarrier(cmd, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.TransferWriteBit, VkAccessFlags.TransferReadBit);

        }

        MemoryBarrier(cmd, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit);

    }

    private static VkImageSubresourceRange Range(int level, int levels, int layer, int layers) => new() { AspectMask = VkImageAspectFlags.ColorBit, BaseMipLevel = level, LevelCount = levels, BaseArrayLayer = layer, LayerCount = layers };

    private static void MemoryBarrier(CommandBuffer cmd, VkPipelineStageFlags srcStage, VkPipelineStageFlags dstStage, VkAccessFlags srcAccess, VkAccessFlags dstAccess) {

        cmd.PipelineBarrier(srcStage, dstStage, VkDependencyFlags.None, [new VkMemoryBarrier { SrcAccessMask = srcAccess, DstAccessMask = dstAccess }], [], []);

    }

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

        _building?.Wait();
        _evolve.Dispose();
        _transform.Dispose();
        _assemble.Dispose();
        _written.Dispose();
        _sampled.Dispose();
        _image.Dispose();
        _fields.Dispose();
        _stagingMapped.Dispose();
        _staging.Dispose();
        _spectrum.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);
        _device.DestroySampler(_sampler, null);

    }

}
