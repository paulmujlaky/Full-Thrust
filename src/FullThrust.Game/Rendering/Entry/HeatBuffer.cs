using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Entry;

namespace FullThrust.Game.Rendering.Entry;

// The frame's HeatSkins on the GPU, as a descriptor set of its own for the mesh shader.
public sealed class HeatBuffer : IDisposable {

    private readonly DeviceEx _device;
    private readonly HeatSkins _skins;

    private readonly FrameStorage _records;
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly VkDescriptorPool _pool;

    public HeatBuffer(DeviceEx device, HeatSkins skins) {

        _device = device;
        _skins = skins;

        SetLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageBuffer, VkShaderStageFlags.FragmentBit)]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight }]);

        _records = new FrameStorage(device, "HeatSkins", HeatSkins.Capacity * Marshal.SizeOf<GpuHeat>());

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _sets[i] = Descriptors.Allocate(device, _pool, SetLayout);
            _records.Bind(i, _sets[i], 0);

        }

    }

    public VkDescriptorSetLayout SetLayout { get; }

    public VkDescriptorSet Set(int frameIndex) => _sets[frameIndex];

    public void Upload(int frameIndex) => _skins.Records.CopyTo(_records.AsSpan<GpuHeat>(frameIndex));

    public void Dispose() {

        _records.Dispose();
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(SetLayout, null);

    }

}
