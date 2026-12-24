using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// Mirrors Push in Shaders/cloud_resolve.comp.
[StructLayout(LayoutKind.Sequential)]
public struct CloudResolvePush {

    public int4 March;
    public float4 Exposure;

}

// Marches a coarse grid of rays through the clouds after the opaque scene, gathers them over frames into an image twice as fine, and Composite lays that over the scene.
public sealed class CloudRenderer : IRenderPass, IResizeListener, IFrameUniformsWriter {

    private const int GroupSize = 8;

    // Resolved texels across one ray; the ray visits each of the four in turn, opposite corners first.
    private const int Upscale = 2;

    private static readonly int2[] Phases = [new(0, 0), new(1, 1), new(1, 0), new(0, 1)];

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly FrameResources _frames;
    private readonly WeatherSystem _weather;
    private readonly SceneLighting _lighting;
    private readonly CloudQuality _quality;

    private readonly RenderTexture _marched;
    private readonly RenderTexture _marchedDistance;
    private readonly RenderTexture _distance;
    private readonly RenderTexture[] _history = new RenderTexture[2];
    private readonly RenderTexture[] _reach = new RenderTexture[2];

    private readonly VkSampler _point;
    private readonly VkSampler _linear;

    private readonly VkDescriptorSetLayout _marchLayout;
    private readonly VkDescriptorSetLayout _resolveLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _marchSet;

    // Set k reads the other history and resolves into history k.
    private readonly VkDescriptorSet[] _resolveSets = new VkDescriptorSet[2];

    private readonly ComputeKernel _march;
    private readonly ComputeKernel _resolve;

    private int _written;
    private int _phase;
    private bool _drawn;
    private bool _historyValid;
    private float _exposure;
    private float _scale = 1;

    public CloudRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, WeatherSystem weather, SceneLighting lighting, CloudQuality quality) {

        _device = device;
        _target = target;
        _frames = frames;
        _weather = weather;
        _lighting = lighting;
        _quality = quality;

        _point = CreateSampler(VkFilter.Nearest);
        _linear = CreateSampler(VkFilter.Linear);

        _marchLayout = Descriptors.CreateLayout(device, [
            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
        ]);

        _resolveLayout = Descriptors.CreateLayout(device, [
            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(3, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(4, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(5, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(6, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
        ]);

        _pool = Descriptors.CreatePool(device, 3, [
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 9 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 8 },
        ]);

        _marchSet = Descriptors.Allocate(device, _pool, _marchLayout);
        _resolveSets[0] = Descriptors.Allocate(device, _pool, _resolveLayout);
        _resolveSets[1] = Descriptors.Allocate(device, _pool, _resolveLayout);

        _march = new ComputeKernel(device, shaders, "cloud_march.comp", frames.SetLayout, _marchLayout, ByteSize.Of<int4>());
        _resolve = new ComputeKernel(device, shaders, "cloud_resolve.comp", frames.SetLayout, _resolveLayout, ByteSize.Of<CloudResolvePush>());

        var (rays, texels) = Sizes(target.Extent);

        _marched = new RenderTexture(device, "CloudRays", VkFormat.R16G16B16A16SFloat, rays.X, rays.Y);
        _marchedDistance = new RenderTexture(device, "CloudRayDistance", VkFormat.R32G32SFloat, rays.X, rays.Y);
        _distance = new RenderTexture(device, "CloudDistance", VkFormat.R32G32B32A32SFloat, texels.X, texels.Y);
        _history[0] = new RenderTexture(device, "Clouds0", VkFormat.R16G16B16A16SFloat, texels.X, texels.Y);
        _history[1] = new RenderTexture(device, "Clouds1", VkFormat.R16G16B16A16SFloat, texels.X, texels.Y);
        _reach[0] = new RenderTexture(device, "CloudReach0", VkFormat.R32G32SFloat, texels.X, texels.Y);
        _reach[1] = new RenderTexture(device, "CloudReach1", VkFormat.R32G32SFloat, texels.X, texels.Y);

        WriteDescriptors();

        CompositePass = new Composite(this, shaders);

    }

    public string Name => "Clouds";

    public RenderStage Stage => RenderStage.AfterOpaque;

    public bool Enabled { get; set; } = true;

    // Terrain slot of the body the clouds hang over, or -1 where there is no ground to turn with.
    public int GroundBody { get; set; } = -1;

    // Simulated seconds per real second.
    public double WarpRate { get; set; } = 1;

    // Register with the renderer after this pass.
    public IRenderPass CompositePass { get; }

    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        uniforms.VolumeBody = new float4(GroundBody, _scale, 0, 0);
        uniforms.CloudCover = new float4(enabled && _drawn ? 1 : 0, 1, (float)WarpRate, 0);

        _drawn = false;

    }

    public void OnResize(VkExtent2D extent) {

        var (rays, texels) = Sizes(extent);

        _marched.Resize(rays.X, rays.Y);
        _marchedDistance.Resize(rays.X, rays.Y);
        _distance.Resize(texels.X, texels.Y);
        _history[0].Resize(texels.X, texels.Y);
        _history[1].Resize(texels.X, texels.Y);
        _reach[0].Resize(texels.X, texels.Y);
        _reach[1].Resize(texels.X, texels.Y);

        _historyValid = false;
        _drawn = false;

        WriteDescriptors();
        ((Composite)CompositePass).WriteDescriptors();

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _marched.Prepare(cmd);
        _marchedDistance.Prepare(cmd);
        _distance.Prepare(cmd);
        _history[0].Prepare(cmd);
        _history[1].Prepare(cmd);
        _reach[0].Prepare(cmd);
        _reach[1].Prepare(cmd);

        if (_weather.Body is null) {

            _historyValid = false;

            return;

        }

        var phase = Phases[_phase++ % Phases.Length];

        Barriers.ShadersToCompute(cmd);
        _march.Dispatch(cmd, frame.FrameSet, _marchSet, new int4(phase.X, phase.Y, _quality.Steps, _quality.SunSteps), ComputeKernel.Groups(_marched.Width, GroupSize), ComputeKernel.Groups(_marched.Height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

        _written = 1 - _written;

        var push = new CloudResolvePush {

            March = new int4(phase.X, phase.Y, _historyValid ? 1 : 0, 0),
            Exposure = new float4(_exposure > 0 ? _lighting.Exposure / _exposure : 1, 0, 0, 0),

        };

        _resolve.Dispatch(cmd, frame.FrameSet, _resolveSets[_written], push, ComputeKernel.Groups(_distance.Width, GroupSize), ComputeKernel.Groups(_distance.Height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

        _exposure = _lighting.Exposure;
        _historyValid = true;
        _drawn = true;

    }

    // As fine as the rays allow, but never finer than the scene.
    private (int2 Rays, int2 Texels) Sizes(VkExtent2D extent) {

        var texels = (double)_quality.Rays * Upscale * Upscale;

        // Snapped to sixteenths, so a resize by a pixel does not nudge every texel's centre.
        _scale = (float)Math.Max(1, Math.Round(Math.Sqrt((double)extent.Width * extent.Height / texels) * 16) / 16);

        var width = (int)Math.Max(1, Math.Ceiling(extent.Width / _scale));
        var height = (int)Math.Max(1, Math.Ceiling(extent.Height / _scale));

        return (new int2((width + Upscale - 1) / Upscale, (height + Upscale - 1) / Upscale), new int2(width, height));

    }

    private void WriteDescriptors() {

        Descriptors.WriteImage(_device, _marchSet, 0, _target.DepthView, _point, VkImageLayout.DepthStencilReadOnlyOptimal);
        Descriptors.WriteStorageImage(_device, _marchSet, 1, _marched.View);
        Descriptors.WriteStorageImage(_device, _marchSet, 2, _marchedDistance.View);

        for (var k = 0; k < 2; k++) {

            Descriptors.WriteImage(_device, _resolveSets[k], 0, _marched.View, _point, VkImageLayout.General);
            Descriptors.WriteImage(_device, _resolveSets[k], 1, _marchedDistance.View, _point, VkImageLayout.General);
            Descriptors.WriteImage(_device, _resolveSets[k], 2, _history[1 - k].View, _linear, VkImageLayout.General);
            Descriptors.WriteStorageImage(_device, _resolveSets[k], 3, _history[k].View);
            Descriptors.WriteStorageImage(_device, _resolveSets[k], 4, _distance.View);
            Descriptors.WriteImage(_device, _resolveSets[k], 5, _reach[1 - k].View, _point, VkImageLayout.General);
            Descriptors.WriteStorageImage(_device, _resolveSets[k], 6, _reach[k].View);

        }

        _frames.WriteImage(GlobalBindings.CloudDistance, _distance.View, _point, VkImageLayout.General);

    }

    private VkSampler CreateSampler(VkFilter filter) => _device.CreateSampler(new VkSamplerCreateInfo {

        MagFilter = filter,
        MinFilter = filter,
        MipmapMode = VkSamplerMipmapMode.Nearest,

        AddressModeU = VkSamplerAddressMode.ClampToEdge,
        AddressModeV = VkSamplerAddressMode.ClampToEdge,
        AddressModeW = VkSamplerAddressMode.ClampToEdge,

    }, null);

    // The renderer disposes CompositePass with its other passes.
    public void Dispose() {

        _march.Dispose();
        _resolve.Dispose();
        _marched.Dispose();
        _marchedDistance.Dispose();
        _distance.Dispose();
        _history[0].Dispose();
        _history[1].Dispose();
        _reach[0].Dispose();
        _reach[1].Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_marchLayout, null);
        _device.DestroyDescriptorSetLayout(_resolveLayout, null);
        _device.DestroySampler(_point, null);
        _device.DestroySampler(_linear, null);

    }

    private sealed class Composite : IRenderPass {

        private readonly CloudRenderer _owner;

        private readonly VkDescriptorSetLayout _setLayout;
        private readonly VkDescriptorPool _pool;

        // One per history texture.
        private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[2];

        private readonly VkPipelineLayout _layout;
        private readonly VkPipeline _pipeline;

        public unsafe Composite(CloudRenderer owner, ShaderLibrary shaders) {

            _owner = owner;

            var device = owner._device;

            _setLayout = Descriptors.CreateLayout(device, [
                Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
                Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            ]);

            _pool = Descriptors.CreatePool(device, 2, [new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 4 }]);
            _sets[0] = Descriptors.Allocate(device, _pool, _setLayout);
            _sets[1] = Descriptors.Allocate(device, _pool, _setLayout);
            _layout = device.CreatePipelineLayout([owner._frames.SetLayout, _setLayout], [], null);

            var attachment = new VkPipelineColorBlendAttachmentState {

                BlendEnable = true,

                SrcColorBlendFactor = VkBlendFactor.One,
                DstColorBlendFactor = VkBlendFactor.SrcAlpha,
                ColorBlendOp = VkBlendOp.Add,

                SrcAlphaBlendFactor = VkBlendFactor.Zero,
                DstAlphaBlendFactor = VkBlendFactor.One,
                AlphaBlendOp = VkBlendOp.Add,

                ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit,

            };

            var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &attachment };

            _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

                RenderPass = owner._target.TransparentPass,
                Layout = _layout,

                VertexShader = "fullscreen.vert",
                FragmentShader = "cloud_composite.frag",

                Cull = VkCullModeFlags.None,
                Depth = DepthMode.None,
                Blend = &blend,

            });

            WriteDescriptors();

        }

        public string Name => "Cloud composite";

        public RenderStage Stage => RenderStage.Transparent;

        public bool Enabled { get; set; } = true;

        public void WriteDescriptors() {

            for (var k = 0; k < 2; k++) {

                Descriptors.WriteImage(_owner._device, _sets[k], 0, _owner._history[k].View, _owner._point, VkImageLayout.General);
                Descriptors.WriteImage(_owner._device, _sets[k], 1, _owner._target.DepthView, _owner._point, VkImageLayout.DepthStencilReadOnlyOptimal);

            }

        }

        public void Record(in FrameContext frame) {

            if (!_owner._drawn) {

                return;

            }

            var cmd = frame.CommandBuffer;

            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
            cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
            cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _sets[_owner._written], []);
            cmd.Draw(3, 1, 0, 0);

        }

        public void Dispose() {

            var device = _owner._device;

            device.DestroyPipeline(_pipeline, null);
            device.DestroyPipelineLayout(_layout, null);
            device.DestroyDescriptorPool(_pool, null);
            device.DestroyDescriptorSetLayout(_setLayout, null);

        }

    }

}
