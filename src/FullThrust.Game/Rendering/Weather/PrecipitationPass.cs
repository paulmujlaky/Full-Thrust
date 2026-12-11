using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering.Weather;

[StructLayout(LayoutKind.Sequential)]
public struct PrecipitationPush {

    public float4 Params;

}

// Rain falling past the camera, drawn over the scene where it is nearer than the surface behind it.
public sealed class PrecipitationPass : IRenderPass, IResizeListener {

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly WeatherSystem _weather;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    public unsafe PrecipitationPass(DeviceEx device, ShaderLibrary shaders, HdrTarget target, VkDescriptorSetLayout frameLayout, WeatherSystem weather) {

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

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<PrecipitationPush>() },

        ], null);

        // Premultiplied over the scene: the streaks' light plus the scene times what they leave uncovered.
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
            FragmentShader = "precipitation.frag",
            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = &blend,

        });

        WriteDescriptors();

    }

    public string Name => "Precipitation";

    public RenderStage Stage => RenderStage.Transparent;

    public bool Enabled { get; set; } = true;

    public void OnResize(VkExtent2D extent) => WriteDescriptors();

    public void Record(in FrameContext frame) {

        // Rain only falls past a camera below the cloud base.
        var rate = _weather.RainRate * (float)Math.Clamp((_weather.Nearby.Z - _weather.Altitude) / 300, 0, 1);

        if (rate < 0.02f) {

            return;

        }

        var cmd = frame.CommandBuffer;
        var pixel = 2.0f / (MathF.Abs(frame.Projection.Y.Y) * frame.Extent.Height);

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _set, []);
        cmd.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, new PrecipitationPush { Params = new float4((float)(_weather.Time % 600), rate, pixel, 0) });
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
