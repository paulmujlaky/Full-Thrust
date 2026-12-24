using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering.Weather;

// Mirrors Push in Shaders/rain.frag.
[StructLayout(LayoutKind.Sequential)]
public struct RainPush {

    public float4 Params;

}

// Drops and flakes falling within some thirty metres of the eye; further off they are fog and the shafts under clouds.
public sealed class RainPass : IRenderPass, IResizeListener {

    // The probe steps from frame to frame as clouds pass over it; showers build and ease off.
    private const double EaseSeconds = 1.5;

    private const float Least = 0.012f;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly WeatherSystem _weather;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    private float _rain;
    private float _snow;

    public unsafe RainPass(DeviceEx device, ShaderLibrary shaders, HdrTarget target, VkDescriptorSetLayout frameLayout, WeatherSystem weather) {

        _device = device;
        _target = target;
        _weather = weather;

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Nearest,
            MinFilter = VkFilter.Nearest,
            MipmapMode = VkSamplerMipmapMode.Nearest,

            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit)]);
        _pool = Descriptors.CreatePool(device, 1, [new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 }]);
        _set = Descriptors.Allocate(device, _pool, _setLayout);

        _layout = device.CreatePipelineLayout([frameLayout, _setLayout], [
            new VkPushConstantRange { StageFlags = VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<RainPush>() },
        ], null);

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

            RenderPass = target.TransparentPass,
            Layout = _layout,

            VertexShader = "fullscreen.vert",
            FragmentShader = "rain.frag",

            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        WriteDescriptors();

    }

    public string Name => "Rain";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public void OnResize(VkExtent2D extent) => WriteDescriptors();

    public void Record(in FrameContext frame) {

        var ease = (float)(1 - Math.Exp(-Math.Clamp(_weather.Elapsed, 0, 60) / EaseSeconds));

        _rain += (_weather.Rain - _rain) * ease;
        _snow += (_weather.Snow - _snow) * ease;

        if (Math.Max(_rain, _snow) < Least) {

            return;

        }

        var cmd = frame.CommandBuffer;
        var pixel = 2.0f / (MathF.Abs(frame.Projection.Y.Y) * frame.Extent.Height);

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _set, []);
        cmd.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, new RainPush { Params = new float4((float)(_weather.Time % 600), _rain, _snow, pixel) });
        cmd.Draw(3, 1, 0, 0);

    }

    private void WriteDescriptors() => Descriptors.WriteImage(_device, _set, 0, _target.DepthView, _sampler, VkImageLayout.DepthStencilReadOnlyOptimal);

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

}
