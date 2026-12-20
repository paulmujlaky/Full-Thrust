using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering.Lighting;

namespace FullThrust.Game.Rendering.Volumetrics;

// Tileable 3D noise every volume samples: large Perlin-Worley shapes and fine Worley detail, generated once on the GPU with full mip chains, so a lookup spanning many texels reads their mean instead of aliasing.
public sealed class VolumeNoise : IDisposable {

    // Mirrored by ShapeNoiseSize and DetailNoiseSize in volumetric.glsl, which pick the mip a footprint needs.
    private const int ShapeSize = 128;
    private const int DetailSize = 64;
    private const int GroupSize = 4;

    private readonly DeviceEx _device;

    private readonly MipTexture _shape;
    private readonly MipTexture _detail;

    private readonly ComputeKernel _shapeKernel;
    private readonly ComputeKernel _detailKernel;
    private readonly ComputeKernel _downsampleKernel;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorSetLayout _downsampleLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _shapeSet;
    private readonly VkDescriptorSet _detailSet;

    // One set per level below the top of each volume, reading the level above it.
    private readonly VkDescriptorSet[] _shapeLevels;
    private readonly VkDescriptorSet[] _detailLevels;

    private bool _generated;

    public VolumeNoise(DeviceEx device, ShaderLibrary shaders, VkDescriptorSetLayout frameLayout) {

        _device = device;

        _shape = new MipTexture(device, "VolumeShapeNoise", VkFormat.R8G8B8A8UNorm, ShapeSize, ShapeSize, depth: ShapeSize);
        _detail = new MipTexture(device, "VolumeDetailNoise", VkFormat.R8G8B8A8UNorm, DetailSize, DetailSize, depth: DetailSize);

        var downsamples = _shape.Levels - 1 + _detail.Levels - 1;

        _setLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit)]);
        _downsampleLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit), Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit)]);
        _pool = Descriptors.CreatePool(device, 2 + downsamples, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 2 + 2 * downsamples }]);

        _shapeSet = Descriptors.Allocate(device, _pool, _setLayout);
        _detailSet = Descriptors.Allocate(device, _pool, _setLayout);

        Descriptors.WriteStorageImage(device, _shapeSet, 0, _shape.Level(0));
        Descriptors.WriteStorageImage(device, _detailSet, 0, _detail.Level(0));

        _shapeLevels = LevelSets(_shape);
        _detailLevels = LevelSets(_detail);

        _shapeKernel = new ComputeKernel(device, shaders, "volume_shape_noise.comp", frameLayout, _setLayout, ByteSize.Zero);
        _detailKernel = new ComputeKernel(device, shaders, "volume_detail_noise.comp", frameLayout, _setLayout, ByteSize.Zero);
        _downsampleKernel = new ComputeKernel(device, shaders, "volume_downsample.comp", frameLayout, _downsampleLayout, ByteSize.Zero);

        Sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.Repeat,
            AddressModeW = VkSamplerAddressMode.Repeat,
            MaxLod = VK.LOD_CLAMP_NONE,

        }, null);

    }

    public VkImageView Shape => _shape.View;

    public VkImageView Detail => _detail.View;

    public VkSampler Sampler { get; }

    // Records the one-off generation the first time it is called; whichever pass samples the noise first calls it.
    public void Prepare(CommandBuffer cmd, VkDescriptorSet frameSet) {

        _shape.Prepare(cmd);
        _detail.Prepare(cmd);

        if (_generated) {

            return;

        }

        var shapeGroups = ComputeKernel.Groups(ShapeSize, GroupSize);
        var detailGroups = ComputeKernel.Groups(DetailSize, GroupSize);

        _shapeKernel.Dispatch(cmd, frameSet, _shapeSet, shapeGroups, shapeGroups, shapeGroups);
        _detailKernel.Dispatch(cmd, frameSet, _detailSet, detailGroups, detailGroups, detailGroups);
        Barriers.ComputeToShaders(cmd);

        // Both chains step down together, one barrier per level.
        for (var level = 1; level < Math.Max(_shape.Levels, _detail.Levels); level++) {

            Downsample(cmd, frameSet, _shape, _shapeLevels, level);
            Downsample(cmd, frameSet, _detail, _detailLevels, level);
            Barriers.ComputeToShaders(cmd);

        }

        _generated = true;

    }

    private VkDescriptorSet[] LevelSets(MipTexture texture) {

        var sets = new VkDescriptorSet[texture.Levels - 1];

        for (var level = 1; level < texture.Levels; level++) {

            var set = Descriptors.Allocate(_device, _pool, _downsampleLayout);

            Descriptors.WriteStorageImage(_device, set, 0, texture.Level(level - 1));
            Descriptors.WriteStorageImage(_device, set, 1, texture.Level(level));

            sets[level - 1] = set;

        }

        return sets;

    }

    private void Downsample(CommandBuffer cmd, VkDescriptorSet frameSet, MipTexture texture, VkDescriptorSet[] sets, int level) {

        if (level >= texture.Levels) {

            return;

        }

        var groups = ComputeKernel.Groups(MipTexture.LevelSize(texture.Width, level), GroupSize);

        _downsampleKernel.Dispatch(cmd, frameSet, sets[level - 1], groups, groups, groups);

    }

    public void Dispose() {

        _shapeKernel.Dispose();
        _detailKernel.Dispose();
        _downsampleKernel.Dispose();
        _shape.Dispose();
        _detail.Dispose();

        _device.DestroySampler(Sampler, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroyDescriptorSetLayout(_downsampleLayout, null);

    }

}
