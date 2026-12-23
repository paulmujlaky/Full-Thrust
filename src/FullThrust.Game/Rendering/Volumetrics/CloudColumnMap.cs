using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering.Volumetrics;

// The cloud columns over the ground round the eye, described once a frame for the volumetric march to look up.
public sealed class CloudColumnMap : IDisposable {

    private const int GroupSize = 8;

    // Mirrors the tiles of cloudColumns in volumetric.glsl.
    private const int Tiles = 4;

    private readonly DeviceEx _device;
    private readonly RenderTexture _texture;
    private readonly VkDescriptorSetLayout _layout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly ComputeKernel _kernel;

    public CloudColumnMap(DeviceEx device, ShaderLibrary shaders, VkDescriptorSetLayout frameLayout, VolumeNoise noise, int size) {

        _device = device;
        _texture = new RenderTexture(device, "CloudColumns", VkFormat.R16G16B16A16SFloat, size * Tiles, size);

        // Bindings follow volumetric.glsl, whose column fields the kernel shares.
        _layout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(7, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 },

        ]);

        _set = Descriptors.Allocate(device, _pool, _layout);

        Descriptors.WriteImage(device, _set, 1, noise.Shape, noise.Sampler, VkImageLayout.General);
        Descriptors.WriteStorageImage(device, _set, 7, _texture.View);

        _kernel = new ComputeKernel(device, shaders, "cloud_columns.comp", frameLayout, _layout, ByteSize.Of<VolumePush>());

    }

    public VkImageView View => _texture.View;

    public void Prepare(CommandBuffer cmd) => _texture.Prepare(cmd);

    public void Update(in FrameContext frame, in VolumePrimitive layer) {

        var cmd = frame.CommandBuffer;
        var groups = ComputeKernel.Groups(_texture.Height, GroupSize);

        Barriers.ShadersToCompute(cmd);
        _kernel.Dispatch(cmd, frame.FrameSet, _set, layer.Push, groups, groups, 1);
        Barriers.ComputeToShaders(cmd);

    }

    public void Dispose() {

        _kernel.Dispose();
        _texture.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);

    }

}
