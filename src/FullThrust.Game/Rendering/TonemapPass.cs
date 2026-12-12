using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

// Maps the linear HDR target to the swapchain; exposure is already applied by the scene shaders.
public sealed class TonemapPass : IRenderPass, IResizeListener {

    [StructLayout(LayoutKind.Sequential)]
    private struct PushData {

        public float BloomIntensity;

        public float Flare;
        public float Fringe;
        public float Vignette;

        public float WhiteRed;
        public float WhiteGreen;
        public float WhiteBlue;

        public float Exposure;
        public float Scotopic;

    }

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly SceneLighting _lighting;
    private readonly BloomPass _bloom;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public TonemapPass(DeviceEx device, VkRenderPass renderPass, ShaderLibrary shaders, HdrTarget target, SceneLighting lighting, BloomPass bloom) {

        _device = device;
        _target = target;
        _lighting = lighting;
        _bloom = bloom;

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),
            Descriptors.Binding(2, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 3 }]);
        _set = Descriptors.Allocate(device, _pool, _setLayout);

        OnResize(target.Extent);

        _layout = device.CreatePipelineLayout([_setLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<PushData>() },

        ], null);

        _pipeline = Pipelines.Create(device, shaders, new PipelineDesc {

            RenderPass = renderPass,
            Layout = _layout,
            VertexShader = "fullscreen.vert",
            FragmentShader = "tonemap.frag",
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,

        });

    }

    // Per-channel gains like a camera's daylight preset: see Daylight.WhiteBalance.
    public float3 WhiteBalance { get; set; } = float3.One;

    public string Name => "Tonemap";

    public RenderStage Stage => RenderStage.Post;

    public bool Enabled { get; set; } = true;

    // Share of very bright light that reflects inside the lens into ghosts; 0 for none.
    public float LensFlare { get; set; } = 0.012f;

    // Red and blue fringing at the corners, in pixels at 1080p; 0 for none.
    public float ChromaticFringe { get; set; } = 0.8f;

    // 0 for an even image, 1 for the full natural falloff of a wide lens towards the corners.
    public float Vignette { get; set; } = 0.35f;

    // Night vision: in dim light colour drains and leans blue, as the eye's rods take over from its cones.
    public bool Scotopic { get; set; } = true;

    public void OnResize(VkExtent2D extent) {

        Descriptors.WriteImage(_device, _set, 0, _target.PostView, _sampler, _target.PostLayout);
        Descriptors.WriteImage(_device, _set, 1, _bloom.View, _bloom.Sampler, VkImageLayout.General);
        Descriptors.WriteImage(_device, _set, 2, _bloom.GlareView, _bloom.Sampler, VkImageLayout.General);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, _set, []);
        cmd.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, new PushData { BloomIntensity = _bloom.Intensity, Flare = LensFlare, Fringe = ChromaticFringe * frame.Extent.Height / 1080.0f, Vignette = Vignette, WhiteRed = WhiteBalance.X, WhiteGreen = WhiteBalance.Y, WhiteBlue = WhiteBalance.Z, Exposure = _lighting.Exposure, Scotopic = Scotopic ? 1 : 0 });
        cmd.Draw(3, 1, 0, 0);

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

}
