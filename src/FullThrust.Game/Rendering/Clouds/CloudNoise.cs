using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering.Lighting;

namespace FullThrust.Game.Rendering.Clouds;

// Tileable 3D noise, made once on the GPU with a full mip chain, so a lookup spanning many texels reads their mean: the noise that clouds, smoke and exhaust sample, and the shapes of whole clouds made of it.
public sealed class CloudNoise : IDisposable {

    private const int Size = 128;
    private const int GroupSize = 4;

    private readonly DeviceEx _device;
    private readonly MipTexture _texture;

    private readonly ComputeKernel _kernel;
    private readonly ComputeKernel _downsample;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;

    // The first writes the top level, each later one a level from the one above it.
    private readonly VkDescriptorSet[] _sets;

    private bool _generated;

    public CloudNoise(DeviceEx device, ShaderLibrary shaders, string name, string shader) {

        _device = device;
        _texture = new MipTexture(device, name, VkFormat.R8G8B8A8UNorm, Size, Size, depth: Size);

        _setLayout = Descriptors.CreateLayout(device, [
            Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
        ]);

        _pool = Descriptors.CreatePool(device, _texture.Levels, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 2 * _texture.Levels }]);
        _sets = new VkDescriptorSet[_texture.Levels];

        for (var level = 0; level < _texture.Levels; level++) {

            _sets[level] = Descriptors.Allocate(device, _pool, _setLayout);

            Descriptors.WriteStorageImage(device, _sets[level], 0, _texture.Level(Math.Max(level - 1, 0)));
            Descriptors.WriteStorageImage(device, _sets[level], 1, _texture.Level(level));

        }

        _kernel = new ComputeKernel(device, shaders, shader, _setLayout, ByteSize.Zero);
        _downsample = new ComputeKernel(device, shaders, "noise_downsample.comp", _setLayout, ByteSize.Zero);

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

    public MipTexture Texture => _texture;
    public VkImageView View => _texture.View;
    public VkSampler Sampler { get; }

    // Records the one-off generation the first time it is called.
    public void Prepare(CommandBuffer cmd) {

        if (_generated) {

            return;

        }

        _texture.Prepare(cmd);

        for (var level = 0; level < _texture.Levels; level++) {

            var groups = ComputeKernel.Groups(MipTexture.LevelSize(Size, level), GroupSize);

            (level == 0 ? _kernel : _downsample).Dispatch(cmd, default, _sets[level], groups, groups, groups);
            Barriers.ComputeToShaders(cmd);

        }

        _generated = true;

    }

    public void Dispose() {

        _kernel.Dispose();
        _downsample.Dispose();
        _texture.Dispose();

        _device.DestroySampler(Sampler, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);

    }

}
