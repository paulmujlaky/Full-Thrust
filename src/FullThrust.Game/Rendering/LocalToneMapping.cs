using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

// Builds a bilateral grid of the exposed image's log luminance, which tonemapping uses to pull shadows and highlights towards the metered key while keeping their detail: a photograph's range rather than the scene's.
public sealed class LocalToneMapping : IRenderPass, IResizeListener {

    public const int Bins = 16;

    private const int GroupSize = 16;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly ExposureController _exposure;

    private readonly VkSampler _pointSampler;
    private readonly VkSampler _linearSampler;

    private readonly VkDescriptorSetLayout _gridLayout;
    private readonly VkDescriptorSetLayout _blurLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _gridSet;
    private readonly VkDescriptorSet _blurSet;

    private readonly ComputeKernel _grid;
    private readonly ComputeKernel _blur;

    private readonly RenderTexture _raw;
    private readonly RenderTexture _blurred;

    private int _step;

    public LocalToneMapping(DeviceEx device, ShaderLibrary shaders, HdrTarget target, ExposureController exposure) {

        _device = device;
        _target = target;
        _exposure = exposure;

        _pointSampler = CreateSampler(device, VkFilter.Nearest);
        _linearSampler = CreateSampler(device, VkFilter.Linear);

        _gridLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _blurLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, 2, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 2 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 2 },

        ]);

        _gridSet = Descriptors.Allocate(device, _pool, _gridLayout);
        _blurSet = Descriptors.Allocate(device, _pool, _blurLayout);

        _grid = new ComputeKernel(device, shaders, "local_tone_grid.comp", _gridLayout, ByteSize.Of<float4>());
        _blur = new ComputeKernel(device, shaders, "local_tone_blur.comp", _blurLayout, ByteSize.Zero);

        var cells = Cells(target.OutputExtent, out _step);

        _raw = new RenderTexture(device, "LocalToneGrid", VkFormat.R16G16B16A16SFloat, cells.X, cells.Y, Bins);
        _blurred = new RenderTexture(device, "LocalToneGridBlurred", VkFormat.R16G16B16A16SFloat, cells.X, cells.Y, Bins);

        WriteDescriptors();

    }

    public string Name => "Local tone mapping";

    public RenderStage Stage => RenderStage.PostProcess;

    // Off, tonemapping skips the operator.
    public bool Enabled { get; set; } = true;

    // Share of each stop between a region's level and the key that is kept: 1 leaves the image as metered, lower pulls dark regions up and bright ones down.
    public float ShadowContrast { get; set; } = 0.7f;

    public float HighlightContrast { get; set; } = 0.8f;

    // Most a region is brightened or darkened, in stops.
    public float MaximumLift { get; set; } = 2.0f;

    public float MaximumCut { get; set; } = 2.0f;

    // Range of log2 exposed luminance the grid's bins cover.
    public float LowestLevel => -14.0f;

    public float LevelSpan => 20.0f;

    public float Key => _exposure.Key;

    public VkImageView View => _blurred.View;

    public VkSampler Sampler => _linearSampler;

    // Pixel-to-grid scale: the grid's cells may reach a little past the image edge.
    public float2 Scale { get; private set; }

    // One tile per group of 16x16 threads, each taking step x step pixels, so the grid keeps about 22 rows at any resolution.
    private static (int X, int Y) Cells(VkExtent2D extent, out int step) {

        step = Math.Max(2, (int)Math.Round(extent.Height / 360.0));

        var tile = GroupSize * step;

        return (ComputeKernel.Groups(extent.Width, tile), ComputeKernel.Groups(extent.Height, tile));

    }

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

        var cells = Cells(_target.OutputExtent, out _step);

        _raw.Resize(cells.X, cells.Y, Bins);
        _blurred.Resize(cells.X, cells.Y, Bins);

        WriteDescriptors();

    }

    private void WriteDescriptors() {

        var tile = GroupSize * _step;

        Scale = new float2(_target.OutputExtent.Width / (float)(tile * _raw.Width), _target.OutputExtent.Height / (float)(tile * _raw.Height));

        Descriptors.WriteImage(_device, _gridSet, 0, _target.PostView, _pointSampler, _target.PostLayout);
        Descriptors.WriteStorageImage(_device, _gridSet, 1, _raw.View);

        Descriptors.WriteImage(_device, _blurSet, 0, _raw.View, _pointSampler, VkImageLayout.General);
        Descriptors.WriteStorageImage(_device, _blurSet, 1, _blurred.View);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _raw.Prepare(cmd);
        _blurred.Prepare(cmd);

        Barriers.ShadersToCompute(cmd);
        _grid.Dispatch(cmd, default, _gridSet, new float4(LowestLevel, LevelSpan, _step, 0), _raw.Width, _raw.Height, 1);
        Barriers.ComputeToShaders(cmd);
        _blur.Dispatch(cmd, default, _blurSet, ComputeKernel.Groups(_blurred.Width, 4), ComputeKernel.Groups(_blurred.Height, 4), ComputeKernel.Groups(Bins, 4));
        Barriers.ComputeToShaders(cmd);

    }

    public void Dispose() {

        _grid.Dispose();
        _blur.Dispose();
        _raw.Dispose();
        _blurred.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_gridLayout, null);
        _device.DestroyDescriptorSetLayout(_blurLayout, null);
        _device.DestroySampler(_pointSampler, null);
        _device.DestroySampler(_linearSampler, null);

    }

}
