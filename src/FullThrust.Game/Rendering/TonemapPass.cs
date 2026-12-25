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

        public float Sharpness;
        public float EdgeFilter;

        public float Key;
        public float ShadowContrast;
        public float HighlightContrast;
        public float MaximumLift;
        public float MaximumCut;
        public float LowestLevel;
        public float LevelSpan;
        public float GridScaleX;
        public float GridScaleY;

        public float SunX;
        public float SunY;
        public float SunRadius;

        public float Veil;
        public float VeilSide;
        public float VeilFoot;

    }

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly SceneLighting _lighting;
    private readonly BloomPass _bloom;
    private readonly LocalToneMapping _local;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public TonemapPass(DeviceEx device, VkRenderPass renderPass, ShaderLibrary shaders, HdrTarget target, SceneLighting lighting, BloomPass bloom, LocalToneMapping local) {

        _device = device;
        _target = target;
        _lighting = lighting;
        _bloom = bloom;
        _local = local;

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

    // Strength of the glow, rays and ghosts the sun throws in the lens; 0 for none.
    public float LensFlare { get; set; } = 1.0f;

    // Red and blue fringing at the corners, in pixels at 1080p; 0 for none.
    public float ChromaticFringe { get; set; } = 0.8f;

    // 0 for an even image, 1 for the full natural falloff of a wide lens towards the corners.
    public float Vignette { get; set; } = 0.35f;

    // Night vision: in dim light colour drains and leans blue, as the eye's rods take over from its cones.
    public bool Scotopic { get; set; } = true;

    // Contrast-adaptive sharpening of the resolved image, 0 for none: it restores what accumulating jittered frames softens.
    public float Sharpness { get; set; } = 0.25f;

    // A last edge filter for when no temporal resolve has anti-aliased the image; over one it only blurs.
    public bool EdgeFilter { get; set; }

    // How dark the picture is behind the interface, from 0 to 1: all of it, its left side and its foot.
    public float3 Veil { get; set; }

    public void OnResize(VkExtent2D extent) {

        Descriptors.WriteImage(_device, _set, 0, _target.PostView, _sampler, _target.PostLayout);
        Descriptors.WriteImage(_device, _set, 1, _bloom.View, _bloom.Sampler, VkImageLayout.General);
        Descriptors.WriteImage(_device, _set, 2, _local.View, _local.Sampler, VkImageLayout.General);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;
        var local = _local.Enabled;
        var sun = SunInImage(frame);

        var push = new PushData {

            BloomIntensity = _bloom.Intensity,

            Flare = LensFlare,
            Fringe = ChromaticFringe * frame.OutputExtent.Height / 1080.0f,
            Vignette = Vignette,

            WhiteRed = WhiteBalance.X,
            WhiteGreen = WhiteBalance.Y,
            WhiteBlue = WhiteBalance.Z,

            Exposure = _lighting.Exposure,
            Scotopic = Scotopic ? 1 : 0,

            Sharpness = Sharpness,
            EdgeFilter = EdgeFilter ? 1 : 0,

            Key = _local.Key,
            ShadowContrast = local ? _local.ShadowContrast : 1,
            HighlightContrast = local ? _local.HighlightContrast : 1,
            MaximumLift = _local.MaximumLift,
            MaximumCut = _local.MaximumCut,
            LowestLevel = _local.LowestLevel,
            LevelSpan = _local.LevelSpan,
            GridScaleX = _local.Scale.X,
            GridScaleY = _local.Scale.Y,

            SunX = sun.X,
            SunY = sun.Y,
            SunRadius = sun.Z,

            Veil = Veil.X,
            VeilSide = Veil.Y,
            VeilFoot = Veil.Z,

        };

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, _set, []);
        cmd.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, push);
        cmd.Draw(3, 1, 0, 0);

    }

    private float3 SunInImage(in FrameContext frame) {

        var matrix = frame.View * frame.Projection;
        var direction = _lighting.SunDirection;
        var clip = matrix.X * direction.X + matrix.Y * direction.Y + matrix.Z * direction.Z;

        if (clip.W <= 0) {

            return default;

        }

        var radius = MathF.Tan(MathF.Acos(_lighting.SunCosAngularRadius)) * MathF.Abs(frame.Projection.Y.Y) * 0.5f;

        return new float3(clip.X / clip.W * 0.5f + 0.5f, clip.Y / clip.W * 0.5f + 0.5f, radius);

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

}
