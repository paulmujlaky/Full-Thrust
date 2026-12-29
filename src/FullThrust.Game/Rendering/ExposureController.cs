using System.Diagnostics;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Rendering;

namespace FullThrust.Game.Rendering;

// Meters the HDR image on the GPU and adapts the camera's EV100 towards it, like the eye or an auto-exposing camera.
public sealed class ExposureController : IRenderPass, IResizeListener {

    private const int GroupPixels = 64;

    // Metres up between which the ground's light gives way to space.
    private const double SpaceNears = 20_000;
    private const double SpaceBegins = 100_000;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly SceneLighting _lighting;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    // Whether each frame in flight wrote a histogram that has not been read yet.
    private readonly bool[] _written = new bool[Renderer.FramesInFlight];

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly ComputeKernel _kernel;

    private long _last;

    public ExposureController(DeviceEx device, ShaderLibrary shaders, HdrTarget target, SceneLighting lighting) {

        _device = device;
        _target = target;
        _lighting = lighting;

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Nearest,
            MinFilter = VkFilter.Nearest,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.StorageBuffer, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 2 * Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight },

        ]);

        var size = ByteSize.Of<uint>(2 * ExposureMeter.Bins);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "LuminanceHistogram",
                BufferSize = size,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();
            _mapped[i].AsSpan<uint>()[..(2 * ExposureMeter.Bins)].Clear();
            _sets[i] = Descriptors.Allocate(device, _pool, _setLayout);

            Descriptors.WriteStorageBuffer(device, _sets[i], 2, _buffers[i].VkBuffer, size);

        }

        _kernel = new ComputeKernel(device, shaders, "luminance.comp", _setLayout, ByteSize.Of<float4>());

        OnResize(target.Extent);

    }

    public string Name => "Auto exposure";

    public RenderStage Stage => RenderStage.PostProcess;

    public bool Enabled { get; set; } = true;

    // Off pins SceneLighting.Ev100 where it is.
    public bool Automatic { get; set; } = true;

    // Positive brightens the image, in stops.
    public float Compensation { get; set; }

    // Seconds to close most of the gap to a brighter scene, and to a darker one: glare is shut out at once, while eyes open to the dark slowly.
    public float BrightAdaptationTime { get; set; } = 0.2f;

    public float DarkAdaptationTime { get; set; } = 1.6f;

    // Adapts at once, while nothing is to be seen.
    public bool Settling { get; set; }

    // Eyes and cameras stop adapting well before night looks like day: a full moon still lands a stop or so below middle grey.
    public float MinimumEv { get; set; } = -4.5f;

    public float MaximumEv { get; set; } = 18.0f;

    // Weight of open sky against the ground in the meter.
    public float SkyWeight { get; set; } = 0.35f;

    public ExposureMeter Meter { get; set; } = new();

    // Average scene luminance last measured, in cd/m2.
    public float MeasuredLuminance { get; private set; }

    // Log2 of the exposed level the metered scene is placed at; local tone mapping compresses towards it.
    public float Key { get; private set; } = (float)Math.Log2(ExposureMeter.MeterConstant / 120);

    public void OnResize(VkExtent2D extent) {

        foreach (var set in _sets) {

            Descriptors.WriteImage(_device, set, 0, _target.PostView, _sampler, _target.PostLayout);
            Descriptors.WriteImage(_device, set, 1, _target.DepthView, _sampler, VkImageLayout.DepthStencilReadOnlyOptimal);

        }

    }

    public void Record(in FrameContext frame) {

        var index = frame.FrameIndex;

        // The exposure this frame's image was rendered with, before adapting changes it.
        var exposure = _lighting.Exposure;

        // This frame's fence has been waited on, so the histogram written the last time this slot was used is ready.
        Adapt(index);

        var groupsX = ComputeKernel.Groups(frame.OutputExtent.Width, GroupPixels);
        var groupsY = ComputeKernel.Groups(frame.OutputExtent.Height, GroupPixels);

        _kernel.Dispatch(frame.CommandBuffer, default, _sets[index], new float4(frame.OutputExtent.Width, frame.OutputExtent.Height, 1.0f / MathF.Max(exposure, 1e-12f), SkyWeight), groupsX, groupsY, 1);
        _written[index] = true;

    }

    private void Adapt(int index) {

        var now = Stopwatch.GetTimestamp();
        var seconds = _last == 0 ? 0 : Stopwatch.GetElapsedTime(_last, now).TotalSeconds;

        _last = now;

        if (!_written[index]) {

            return;

        }

        Meter.Aloft = AirPhysics.SmoothStep(SpaceNears, SpaceBegins, _lighting.CameraAltitude);

        var bins = _mapped[index].AsSpan<uint>()[..(2 * ExposureMeter.Bins)];
        var luminance = Meter.Meter(bins[..ExposureMeter.Bins], bins[ExposureMeter.Bins..]);

        bins.Clear();
        _written[index] = false;

        // A non-finite reading would stick in Ev100 for good, since adaptation only ever blends from it.
        if (!double.IsFinite(luminance)) {

            return;

        }

        MeasuredLuminance = (float)luminance;

        if (!Automatic) {

            Key = (float)Math.Log2(ExposureMeter.MeterConstant / 120);

            return;

        }

        var target = Math.Clamp(Meter.TargetEv(luminance) - Compensation, MinimumEv, MaximumEv);

        // Where the metered scene lands once adapted, so a clamped exposure leaves a dark scene dark.
        Key = (float)(Math.Log2(Math.Max(luminance, 1e-12) / 1.2) - target);

        var time = Settling ? 0 : target > _lighting.Ev100 ? BrightAdaptationTime : DarkAdaptationTime;
        var blend = 1 - Math.Exp(-Math.Min(seconds, 0.25) / Math.Max(time, 0.01));

        _lighting.Ev100 = (float)(_lighting.Ev100 + (target - _lighting.Ev100) * blend);

    }

    public void Dispose() {

        _kernel.Dispose();

        for (var i = 0; i < _buffers.Length; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();

        }

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

}
