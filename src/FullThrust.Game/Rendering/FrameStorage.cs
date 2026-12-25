using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

// A storage buffer for each frame in flight that the CPU fills anew every frame.
public sealed class FrameStorage : IDisposable {

    private readonly DeviceEx _device;
    private readonly ByteSize _size;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];

    public FrameStorage(DeviceEx device, string name, int bytes) {

        _device = device;
        _size = new ByteSize((nuint)bytes);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = $"{name}{i}",
                BufferSize = _size,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();

        }

    }

    public Span<T> AsSpan<T>(int frame) where T : unmanaged => _mapped[frame].AsSpan<T>();

    public void Bind(int frame, VkDescriptorSet set, int binding) => Descriptors.WriteStorageBuffer(_device, set, binding, _buffers[frame].VkBuffer, _size);

    public void Dispose() {

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();

        }

    }

}
