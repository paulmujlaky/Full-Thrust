using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Entry;

namespace FullThrust.Game.Rendering.Entry;

// The frame's HeatSkins on the GPU, as a descriptor set of its own for the mesh shader.
public sealed class HeatBuffer : IDisposable {

    private readonly DeviceEx _device;
    private readonly HeatSkins _skins;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkDescriptorPool _pool;

    public HeatBuffer(DeviceEx device, HeatSkins skins) {

        _device = device;
        _skins = skins;

        SetLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageBuffer, VkShaderStageFlags.FragmentBit)]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight }]);

        var size = new ByteSize((nuint)(HeatSkins.Capacity * Marshal.SizeOf<GpuHeat>()));

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = $"HeatSkins{i}",
                BufferSize = size,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();
            _sets[i] = Descriptors.Allocate(device, _pool, SetLayout);

            Descriptors.WriteStorageBuffer(device, _sets[i], 0, _buffers[i].VkBuffer, size);

        }

    }

    public VkDescriptorSetLayout SetLayout { get; }

    public VkDescriptorSet Set(int frameIndex) => _sets[frameIndex];

    public void Upload(int frameIndex) => _skins.Records.CopyTo(_mapped[frameIndex].AsSpan<GpuHeat>());

    public void Dispose() {

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();

        }

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(SetLayout, null);

    }

}
