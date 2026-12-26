using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering.Weather;

namespace FullThrust.Game.Rendering.Clouds;

// Mirrors Push in Shaders/cloud_history.glsl.
[StructLayout(LayoutKind.Sequential)]
public struct CloudPush {

    public int4 Grid;
    public float4 March;

}

// Marches a coarse grid of rays through the clouds after the opaque scene, gathers them over frames into an image as fine as the scene, and Composite lays that over it.
public sealed class CloudRenderer : IRenderPass, IResizeListener, IFrameUniformsWriter {

    private const int GroupSize = 8;

    // Resolved texels across one ray, at least and at most.
    private const int LeastBlock = 2;
    private const int MostBlock = 4;

    // Rays across the square behind each scout, who go out one after another. Mirrors Shaders/cloud_scout.glsl.
    private static readonly int[] ScoutSpans = [8, 4];

    // The order rays visit the texels of their blocks in, each far from the one before.
    private static readonly int2[] Quarters = [new(0, 0), new(1, 1), new(1, 0), new(0, 1)];
    private static readonly int2[] Ninths = [new(0, 0), new(1, 1), new(2, 2), new(1, 0), new(2, 1), new(0, 2), new(2, 0), new(0, 1), new(1, 2)];

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly FrameResources _frames;
    private readonly WeatherSystem _weather;
    private readonly SceneLighting _lighting;
    private readonly CloudQuality _quality;

    private readonly RenderTexture[] _scouted = new RenderTexture[ScoutSpans.Length];
    private readonly RenderTexture _marched;
    private readonly RenderTexture _marchedSeen;
    private readonly RenderTexture _marchedNews;

    // What the frames in flight resolved, colour and distance. They take turns, so each finds in the other what the frame before it saw.
    private readonly RenderTexture[] _history = new RenderTexture[2];
    private readonly RenderTexture[] _seen = new RenderTexture[2];

    private readonly VkSampler _point;
    private readonly VkSampler _linear;

    private readonly VkDescriptorSetLayout _scoutLayout;
    private readonly VkDescriptorSetLayout _marchLayout;
    private readonly VkDescriptorSetLayout _resolveLayout;
    private readonly VkDescriptorPool _pool;

    private readonly VkDescriptorSet[] _scoutSets = new VkDescriptorSet[ScoutSpans.Length];

    // Sets k read the other history, and history k is resolved into.
    private readonly VkDescriptorSet[] _marchSets = new VkDescriptorSet[2];
    private readonly VkDescriptorSet[] _resolveSets = new VkDescriptorSet[2];

    private readonly ComputeKernel _scout;
    private readonly ComputeKernel _march;
    private readonly ComputeKernel _resolve;

    private int _written;
    private int _phase;
    private bool _drawn;
    private bool _historyValid;
    private float _exposure;
    private float _scale = 1;
    private int _block = LeastBlock;

    public CloudRenderer(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, WeatherSystem weather, SceneLighting lighting, CloudQuality quality) {

        _device = device;
        _target = target;
        _frames = frames;
        _weather = weather;
        _lighting = lighting;
        _quality = quality;

        _point = CreateSampler(VkFilter.Nearest);
        _linear = CreateSampler(VkFilter.Linear);

        _scoutLayout = Descriptors.CreateLayout(device, [
            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(6, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(7, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
        ]);

        _marchLayout = Descriptors.CreateLayout(device, [
            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(3, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(5, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(6, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
        ]);

        _resolveLayout = Descriptors.CreateLayout(device, [
            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(3, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(4, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(5, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(6, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
        ]);

        _pool = Descriptors.CreatePool(device, 4 + ScoutSpans.Length, [
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 16 + ScoutSpans.Length },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 12 + 2 * ScoutSpans.Length },
        ]);

        for (var k = 0; k < ScoutSpans.Length; k++) {

            _scoutSets[k] = Descriptors.Allocate(device, _pool, _scoutLayout);

        }

        for (var k = 0; k < 2; k++) {

            _marchSets[k] = Descriptors.Allocate(device, _pool, _marchLayout);
            _resolveSets[k] = Descriptors.Allocate(device, _pool, _resolveLayout);

        }

        _scout = new ComputeKernel(device, shaders, "cloud_scout.comp", frames.SetLayout, _scoutLayout, ByteSize.Of<CloudPush>());
        _march = new ComputeKernel(device, shaders, "cloud_march.comp", frames.SetLayout, _marchLayout, ByteSize.Of<CloudPush>());
        _resolve = new ComputeKernel(device, shaders, "cloud_resolve.comp", frames.SetLayout, _resolveLayout, ByteSize.Of<CloudPush>());

        var (rays, texels) = Sizes(target.Extent);

        for (var k = 0; k < ScoutSpans.Length; k++) {

            _scouted[k] = new RenderTexture(device, $"CloudScouts{k}", VkFormat.R32G32B32A32UInt, ComputeKernel.Groups(rays.X, ScoutSpans[k]), ComputeKernel.Groups(rays.Y, ScoutSpans[k]));

        }

        _marched = new RenderTexture(device, "CloudRays", VkFormat.R16G16B16A16SFloat, rays.X, rays.Y);
        _marchedSeen = new RenderTexture(device, "CloudRaysSeen", VkFormat.R16G16B16A16SFloat, rays.X, rays.Y);
        _marchedNews = new RenderTexture(device, "CloudRaysNews", VkFormat.R16G16B16A16SFloat, rays.X, rays.Y);
        _history[0] = new RenderTexture(device, "Clouds0", VkFormat.R16G16B16A16SFloat, texels.X, texels.Y);
        _history[1] = new RenderTexture(device, "Clouds1", VkFormat.R16G16B16A16SFloat, texels.X, texels.Y);
        _seen[0] = new RenderTexture(device, "CloudsSeen0", VkFormat.R16G16B16A16SFloat, texels.X, texels.Y);
        _seen[1] = new RenderTexture(device, "CloudsSeen1", VkFormat.R16G16B16A16SFloat, texels.X, texels.Y);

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

        for (var k = 0; k < ScoutSpans.Length; k++) {

            _scouted[k].Resize(ComputeKernel.Groups(rays.X, ScoutSpans[k]), ComputeKernel.Groups(rays.Y, ScoutSpans[k]));

        }

        _marched.Resize(rays.X, rays.Y);
        _marchedSeen.Resize(rays.X, rays.Y);
        _marchedNews.Resize(rays.X, rays.Y);
        _history[0].Resize(texels.X, texels.Y);
        _history[1].Resize(texels.X, texels.Y);
        _seen[0].Resize(texels.X, texels.Y);
        _seen[1].Resize(texels.X, texels.Y);

        _historyValid = false;
        _drawn = false;

        WriteDescriptors();
        ((Composite)CompositePass).WriteDescriptors();

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        foreach (var scouted in _scouted) {

            scouted.Prepare(cmd);

        }

        _marched.Prepare(cmd);
        _marchedSeen.Prepare(cmd);
        _marchedNews.Prepare(cmd);
        _history[0].Prepare(cmd);
        _history[1].Prepare(cmd);
        _seen[0].Prepare(cmd);
        _seen[1].Prepare(cmd);

        if (_weather.Body is null) {

            _historyValid = false;

            return;

        }

        // Should this pass have sat a frame out, the other history is not that of the frame before.
        _historyValid &= _written != frame.FrameIndex;
        _written = frame.FrameIndex;

        var phase = Visit(_phase++);

        var push = new CloudPush {

            Grid = new int4(phase.X, phase.Y, _block, _historyValid ? 1 : 0),
            March = new float4(_exposure > 0 ? _lighting.Exposure / _exposure : 1, _quality.Steps, 0, 0),

        };

        Barriers.ShadersToCompute(cmd);

        for (var k = 0; k < ScoutSpans.Length; k++) {

            push.March.Z = ScoutSpans[k];
            push.March.W = k;

            _scout.Dispatch(cmd, frame.FrameSet, _scoutSets[k], push, ComputeKernel.Groups(_scouted[k].Width, GroupSize), ComputeKernel.Groups(_scouted[k].Height, GroupSize), 1);
            Barriers.ComputeToShaders(cmd);

        }

        _march.Dispatch(cmd, frame.FrameSet, _marchSets[_written], push, ComputeKernel.Groups(_marched.Width, GroupSize), ComputeKernel.Groups(_marched.Height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

        _resolve.Dispatch(cmd, frame.FrameSet, _resolveSets[_written], push, ComputeKernel.Groups(_history[0].Width, GroupSize), ComputeKernel.Groups(_history[0].Height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

        _exposure = _lighting.Exposure;
        _historyValid = true;
        _drawn = true;

    }

    // Which texel of its block each ray goes through in a frame.
    private int2 Visit(int frame) => _block switch {

        2 => Quarters[frame % 4],
        3 => Ninths[frame % 9],
        _ => Quarters[frame % 4] * 2 + Quarters[frame / 4 % 4],

    };

    // As fine as the scene, with as many rays for it as may be cast; coarser only where even the widest blocks would take too many.
    private (int2 Rays, int2 Texels) Sizes(VkExtent2D extent) {

        var pixels = (double)extent.Width * extent.Height;

        _block = Math.Clamp((int)Math.Ceiling(Math.Sqrt(pixels / _quality.Rays)), LeastBlock, MostBlock);

        // Snapped to sixteenths, so a resize by a pixel does not nudge every texel's centre.
        _scale = (float)Math.Max(1, Math.Round(Math.Sqrt(pixels / _quality.Rays) / _block * 16) / 16);

        var width = (int)Math.Max(1, Math.Ceiling(extent.Width / _scale));
        var height = (int)Math.Max(1, Math.Ceiling(extent.Height / _scale));

        return (new int2((width + _block - 1) / _block, (height + _block - 1) / _block), new int2(width, height));

    }

    private void WriteDescriptors() {

        // The first scouts have none before them, and never look there.
        for (var k = 0; k < ScoutSpans.Length; k++) {

            Descriptors.WriteImage(_device, _scoutSets[k], 0, _target.DepthView, _point, VkImageLayout.DepthStencilReadOnlyOptimal);
            Descriptors.WriteStorageImage(_device, _scoutSets[k], 6, _scouted[k].View);
            Descriptors.WriteStorageImage(_device, _scoutSets[k], 7, _scouted[k > 0 ? k - 1 : k + 1].View);

        }

        for (var k = 0; k < 2; k++) {

            var march = _marchSets[k];
            var resolve = _resolveSets[k];

            Descriptors.WriteImage(_device, march, 0, _target.DepthView, _point, VkImageLayout.DepthStencilReadOnlyOptimal);
            Descriptors.WriteStorageImage(_device, march, 1, _marched.View);
            Descriptors.WriteStorageImage(_device, march, 2, _marchedSeen.View);
            Descriptors.WriteStorageImage(_device, march, 3, _marchedNews.View);
            Descriptors.WriteImage(_device, march, 4, _history[1 - k].View, _linear, VkImageLayout.General);
            Descriptors.WriteImage(_device, march, 5, _seen[1 - k].View, _point, VkImageLayout.General);
            Descriptors.WriteStorageImage(_device, march, 6, _scouted[^1].View);

            Descriptors.WriteImage(_device, resolve, 0, _marched.View, _point, VkImageLayout.General);
            Descriptors.WriteImage(_device, resolve, 1, _marchedSeen.View, _point, VkImageLayout.General);
            Descriptors.WriteImage(_device, resolve, 2, _marchedNews.View, _point, VkImageLayout.General);
            Descriptors.WriteStorageImage(_device, resolve, 3, _history[k].View);
            Descriptors.WriteImage(_device, resolve, 4, _history[1 - k].View, _linear, VkImageLayout.General);
            Descriptors.WriteImage(_device, resolve, 5, _seen[1 - k].View, _point, VkImageLayout.General);
            Descriptors.WriteStorageImage(_device, resolve, 6, _seen[k].View);

            _frames.WriteImage(k, GlobalBindings.CloudDistance, _seen[k].View, _point, VkImageLayout.General);
            _frames.WriteImage(k, GlobalBindings.PastCloudDistance, _seen[1 - k].View, _point, VkImageLayout.General);

        }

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

        foreach (var scouted in _scouted) {

            scouted.Dispose();

        }

        _scout.Dispose();
        _march.Dispose();
        _resolve.Dispose();
        _marched.Dispose();
        _marchedSeen.Dispose();
        _marchedNews.Dispose();
        _history[0].Dispose();
        _history[1].Dispose();
        _seen[0].Dispose();
        _seen[1].Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_scoutLayout, null);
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
