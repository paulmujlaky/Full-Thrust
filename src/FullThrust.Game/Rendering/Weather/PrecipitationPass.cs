using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Terrain;

namespace FullThrust.Game.Rendering.Weather;

[StructLayout(LayoutKind.Sequential)]
public struct PrecipitationPush {

    // x wrapped seconds, y intensity 0..1, z radians per pixel, w mode blend (0 rain, 1 snow, 2 dust).
    public float4 Params;

    // x snowFraction, y dustFraction, z gustiness, w rainFraction.
    public float4 Weights;

}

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

    private const double RateEaseSeconds = 1.2;

    private float _rain;
    private float _snow;
    private double _lastTime;
    private bool _started;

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

        var altitude = _weather.Altitude;
        var cloudBase = _weather.Nearby.Z;

        // Rain thins through the lowest few hundred metres of cloud, where it forms, rather than stopping dead at the base.
        var falling = (float)(1.0 - Noise.SmoothStep(cloudBase - 600.0, cloudBase + 450.0, altitude));
        var lowAltitude = (float)Math.Clamp((2200.0 - altitude) / 700.0, 0.0, 1.0);

        // The probe reads back a frame late and steps between map texels; easing hides both as a shower building or passing.
        var dt = Math.Clamp(_weather.Time - _lastTime, 0.0, 0.25);
        var ease = _started ? (float)(1.0 - Math.Exp(-dt / RateEaseSeconds)) : 1.0f;

        _started = true;

        _lastTime = _weather.Time;
        _rain += (_weather.RainRate * falling - _rain) * ease;
        _snow += (_weather.SnowRate * falling - _snow) * ease;

        var rainRate = _rain;
        var snowRate = _snow;
        var dustRate = _weather.DustRate * lowAltitude;
        var total = Math.Max(Math.Max(rainRate, snowRate), dustRate);

        if (total < 0.015f) {

            return;

        }

        var cmd = frame.CommandBuffer;
        var pixel = 2.0f / (MathF.Abs(frame.Projection.Y.Y) * frame.Extent.Height);

        var push = new PrecipitationPush {

            Params = new float4((float)(_weather.Time % 600.0), total, pixel, 0),
            Weights = new float4(snowRate, dustRate, _weather.Gustiness, rainRate),

        };

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 1, _set, []);
        cmd.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, push);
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
