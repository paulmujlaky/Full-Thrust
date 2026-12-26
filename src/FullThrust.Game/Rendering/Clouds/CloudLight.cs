using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Bodies;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// How the light of the sun, the sky and the ground spreads through the clouds, worked out for boxes of air round the eye a strip at a time: cloud_light.glsl. The boxes lie along the grid of the columns, so their voxels float with the clouds.
public sealed class CloudLight : IRenderPass {

    // Mirrors cloud_light.glsl.
    private const int Boxes = 2;
    private const int Voxels = 160;
    private const int Slices = 40;
    private const double Spacing = 250;

    // Mirror the group sizes of cloud_extinction.comp and cloud_light.comp.
    private const int GroupSize = 8;
    private const int GroupSlices = 5;

    // Strips of a box.
    private const int Strips = Voxels / GroupSize;

    // Weather seconds in which the sun or the clouds move on by enough to show.
    private const double Fresh = 60;

    // Metres up from which all clouds are far enough off to be lit column by column.
    private const double Ceiling = 60_000;

    // Share of a box's width the eye may cross while it is refreshed once, within what cloud_maps.glsl leaves at its rim.
    private const double Slack = 0.05;

    private readonly DeviceEx _device;
    private readonly WeatherSystem _weather;
    private readonly CloudGrid _grid;

    private readonly RenderTexture _extinction;
    private readonly RenderTexture _light;
    private readonly RenderTexture _flow;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _extinctionLayout;
    private readonly VkDescriptorSetLayout _lightLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _extinctionSet;
    private readonly VkDescriptorSet _lightSet;

    private readonly ComputeKernel _extinctionKernel;
    private readonly ComputeKernel _lightKernel;

    // Both boxes go round in a couple of seconds, in which light within clouds changes by far less than shows.
    private readonly StripTurns _turns = new(1.0 / 3, [.. Enumerable.Repeat(Strips, Boxes)]);

    private CelestialBody? _body;
    private int _moves;
    private double2 _eye;

    public CloudLight(DeviceEx device, ShaderLibrary shaders, FrameResources frames, WeatherSystem weather, CloudGrid grid) {

        _device = device;
        _weather = weather;
        _grid = grid;

        _extinction = new RenderTexture(device, "CloudExtinction", VkFormat.R16G16SFloat, Voxels, Voxels, Boxes * Slices);
        _light = new RenderTexture(device, "CloudLight", VkFormat.R16G16B16A16SFloat, Voxels, Voxels, Boxes * Slices);
        _flow = new RenderTexture(device, "CloudFlow", VkFormat.R8G8B8A8UNorm, Voxels, Voxels, Boxes * Slices);

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,

            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.Repeat,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _extinctionLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit)]);

        _lightLayout = Descriptors.CreateLayout(device, [
            Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
        ]);

        _pool = Descriptors.CreatePool(device, 2, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 3 }]);
        _extinctionSet = Descriptors.Allocate(device, _pool, _extinctionLayout);
        _lightSet = Descriptors.Allocate(device, _pool, _lightLayout);

        Descriptors.WriteStorageImage(device, _extinctionSet, 0, _extinction.View);
        Descriptors.WriteStorageImage(device, _lightSet, 0, _light.View);
        Descriptors.WriteStorageImage(device, _lightSet, 1, _flow.View);

        frames.WriteImage(GlobalBindings.CloudExtinction, _extinction.View, _sampler, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudLight, _light.View, _sampler, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudFlow, _flow.View, _sampler, VkImageLayout.General);

        _extinctionKernel = new ComputeKernel(device, shaders, "cloud_extinction.comp", frames.SetLayout, _extinctionLayout, ByteSize.Of<int4>());
        _lightKernel = new ComputeKernel(device, shaders, "cloud_light.comp", frames.SetLayout, _lightLayout, ByteSize.Of<int4>());

    }

    public string Name => "Cloud light";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _extinction.Prepare(cmd);
        _light.Prepare(cmd);
        _flow.Prepare(cmd);

        if (_weather.Body is not { } body || _weather.Altitude > Ceiling) {

            _body = null;

            return;

        }

        var whole = body != _body || _grid.Moves != _moves;
        var moved = whole ? 0 : Math.Max(Math.Abs(_grid.Eye.X - _eye.X), Math.Abs(_grid.Eye.Y - _eye.Y));
        var elapsed = Math.Abs(_weather.Elapsed);

        Span<(int First, int Count)> strips = stackalloc (int, int)[Boxes];

        for (var box = 0; box < Boxes; box++) {

            var width = Voxels * Spacing * Math.Pow(3, box);

            strips[box] = _turns.Take(box, whole ? 1 : Math.Max(moved / (Slack * width), elapsed / Fresh));

        }

        Barriers.ShadersToCompute(cmd);
        Dispatch(frame, _extinctionKernel, _extinctionSet, strips, Slices / GroupSlices);
        Barriers.ComputeToShaders(cmd);

        // What shades a cloud is read from the light of the refresh before, so new ground takes two.
        for (var pass = whole ? 0 : 1; pass < 2; pass++) {

            Dispatch(frame, _lightKernel, _lightSet, strips, 1);
            Barriers.ComputeToShaders(cmd);

        }

        _body = body;
        _moves = _grid.Moves;
        _eye = _grid.Eye;

    }

    private void Dispatch(in FrameContext frame, ComputeKernel kernel, VkDescriptorSet set, ReadOnlySpan<(int First, int Count)> strips, int depth) {

        for (var box = 0; box < Boxes; box++) {

            for (var i = 0; i < strips[box].Count; i++) {

                kernel.Dispatch(frame.CommandBuffer, frame.FrameSet, set, new int4(box, (strips[box].First + i) % Strips * GroupSize, 0, 0), ComputeKernel.Groups(Voxels, GroupSize), 1, depth);

            }

        }

    }

    public void Dispose() {

        _extinctionKernel.Dispose();
        _lightKernel.Dispose();
        _extinction.Dispose();
        _light.Dispose();
        _flow.Dispose();

        _device.DestroySampler(_sampler, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_extinctionLayout, null);
        _device.DestroyDescriptorSetLayout(_lightLayout, null);

    }

}
