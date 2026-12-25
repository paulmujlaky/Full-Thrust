using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Effects;

namespace FullThrust.Game.Rendering;

// Camera effects on the resolved image: heat haze around flames and the bent light of shocks, then motion blur along each pixel's velocity.
public sealed class PostEffects : IRenderPass, IResizeListener {

    private const int GroupSize = 8;

    // Mirrors TileSize in post_effects.comp and motion_tiles.comp: no blur may reach further than one tile.
    private const int TileSize = 32;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly TemporalAntiAliasing _antiAliasing;

    private readonly VkSampler _linearSampler;
    private readonly VkSampler _pointSampler;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorSetLayout _tileLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];
    private readonly VkDescriptorSet _tileSet;

    private const int ShockHeader = 16;

    private static readonly int ShockBytes = Marshal.SizeOf<GpuShockLine>();

    private readonly BufferEx[] _shockBuffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _shockMapped = new MappedMemory[Renderer.FramesInFlight];

    private readonly ComputeKernel _kernel;
    private readonly ComputeKernel _tileKernel;
    private readonly RenderTexture _result;
    private readonly RenderTexture _tiles;

    public PostEffects(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, TemporalAntiAliasing antiAliasing) {

        _device = device;
        _target = target;
        _antiAliasing = antiAliasing;

        _linearSampler = CreateSampler(device, VkFilter.Linear);
        _pointSampler = CreateSampler(device, VkFilter.Nearest);

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(3, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(5, VkDescriptorType.StorageBuffer, VkShaderStageFlags.ComputeBit),

        ]);

        _tileLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight + 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 4 * Renderer.FramesInFlight + 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = Renderer.FramesInFlight + 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight },

        ]);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            var size = new ByteSize((nuint)(ShockHeader + ShockLines.Capacity * ShockBytes));

            _shockBuffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = $"Shocks{i}",
                BufferSize = size,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _shockMapped[i] = _shockBuffers[i].Map();
            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);

            Descriptors.WriteStorageBuffer(device, _sets[i], 5, _shockBuffers[i].VkBuffer, size);

        }

        _tileSet = Descriptors.Allocate(device, _pool, _tileLayout);
        _kernel = new ComputeKernel(device, shaders, "post_effects.comp", frames.SetLayout, _setLayout, ByteSize.Of<float4>());
        _tileKernel = new ComputeKernel(device, shaders, "motion_tiles.comp", _tileLayout, ByteSize.Zero);
        _result = new RenderTexture(device, "PostEffects", HdrTarget.ColorFormat, target.OutputExtent.Width, target.OutputExtent.Height);
        _tiles = new RenderTexture(device, "MotionTiles", HdrTarget.ColorFormat, Tiles(target.OutputExtent.Width), Tiles(target.OutputExtent.Height));

        WriteDescriptors();

    }

    public string Name => "Post effects";

    public RenderStage Stage => RenderStage.PostProcess;

    // Later passes read this pass's output, so it always runs; zero strengths pass the image through.
    public bool Enabled { get; set; } = true;

    // Share of the frame time the shutter stays open; a film camera's half is 0.5, and 0 turns motion blur off.
    public float Shutter { get; set; } = 0.5f;

    // Time warp moves everything many frames' worth at once, which would smear the whole view.
    public bool SuspendBlur { get; set; }

    // Longest streak in pixels at 1080p; it scales with resolution.
    public float MaxBlur { get; set; } = 28.0f;

    // How far, in pixels at 1080p, hot exhaust bends what lies behind it; 0 turns heat haze off.
    public float HeatHaze { get; set; } = 3.5f;

    // How far the shimmer reaches around a flame, in radii of its light.
    public float HazeReach { get; set; } = 2.6f;

    // Shocks off the vessels in view, which bend what lies behind them.
    public List<ShockFront>? Shocks { get; set; }

    private static int Tiles(int pixels) => (pixels + TileSize - 1) / TileSize;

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

        _result.Resize(_target.OutputExtent.Width, _target.OutputExtent.Height);
        _tiles.Resize(Tiles(_target.OutputExtent.Width), Tiles(_target.OutputExtent.Height));

        WriteDescriptors();

    }

    private void WriteDescriptors() {

        foreach (var set in _sets) {

            Descriptors.WriteImage(_device, set, 0, _target.PostView, _linearSampler, _target.PostLayout);
            Descriptors.WriteImage(_device, set, 1, _antiAliasing.MotionView, _pointSampler, VkImageLayout.General);
            Descriptors.WriteImage(_device, set, 2, _target.DepthView, _pointSampler, VkImageLayout.DepthStencilReadOnlyOptimal);
            Descriptors.WriteStorageImage(_device, set, 3, _result.View);
            Descriptors.WriteImage(_device, set, 4, _tiles.View, _pointSampler, VkImageLayout.General);

        }

        Descriptors.WriteImage(_device, _tileSet, 0, _antiAliasing.MotionView, _pointSampler, VkImageLayout.General);
        Descriptors.WriteStorageImage(_device, _tileSet, 1, _tiles.View);

        _target.SetPost(_result.View, VkImageLayout.General);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;
        var scale = _result.Height / 1080.0f;

        var shocks = _shockMapped[frame.FrameIndex].AsSpan<byte>();
        var count = Shocks is null ? 0 : ShockLines.Trace(Shocks, frame, MemoryMarshal.Cast<byte, GpuShockLine>(shocks[ShockHeader..]));

        MemoryMarshal.Write(shocks, new int4(count, 0, 0, 0));

        _result.Prepare(cmd);
        _tiles.Prepare(cmd);

        Barriers.ShadersToCompute(cmd);

        _tileKernel.Dispatch(cmd, default, _tileSet, ComputeKernel.Groups(_tiles.Width, GroupSize), ComputeKernel.Groups(_tiles.Height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);
        _kernel.Dispatch(cmd, frame.FrameSet, _sets[frame.FrameIndex], new float4(SuspendBlur ? 0 : Shutter, MathF.Min(MaxBlur * scale, 2 * TileSize), HeatHaze * scale, HazeReach), ComputeKernel.Groups(_result.Width, GroupSize), ComputeKernel.Groups(_result.Height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

    }

    public void Dispose() {

        _kernel.Dispose();
        _tileKernel.Dispose();
        _result.Dispose();
        _tiles.Dispose();

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _shockMapped[i].Dispose();
            _shockBuffers[i].Dispose();

        }

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroyDescriptorSetLayout(_tileLayout, null);
        _device.DestroySampler(_linearSampler, null);
        _device.DestroySampler(_pointSampler, null);

    }

}
