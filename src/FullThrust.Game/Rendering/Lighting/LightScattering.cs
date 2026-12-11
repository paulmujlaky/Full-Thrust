using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering.Lighting;

// Lamp beams and the glow of flames in hazy air: light from each point light scattered towards the camera, shadowed by its maps, at half resolution.
public sealed class LightScattering : IRenderPass, IResizeListener {

    private const int GroupSize = 8;

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;

    private readonly ComputeKernel _kernel;
    private readonly RenderTexture _scattering;

    public LightScattering(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames) {

        _device = device;
        _target = target;

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit)]);
        _pool = Descriptors.CreatePool(device, 1, [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 }]);
        _set = Descriptors.Allocate(device, _pool, _setLayout);

        _kernel = new ComputeKernel(device, shaders, "light_scattering.comp", frames.SetLayout, _setLayout, ByteSize.Of<float4>());
        _scattering = new RenderTexture(device, "LightScattering", HdrTarget.ColorFormat, Half(target.Extent.Width), Half(target.Extent.Height));

        CompositePass = new Composite(this, shaders);

        WriteDescriptors();

    }

    public string Name => "Light scattering";

    public RenderStage Stage => RenderStage.AfterOpaque;

    public bool Enabled { get; set; } = true;

    // Blends the result over the scene; add it to the renderer after this pass.
    public IRenderPass CompositePass { get; }

    // Haze of a humid coastal night, about 8 km of visibility; scattering per metre.
    public float Coefficient { get; set; } = 5e-4f;

    // Aerosol scatters mostly forwards, so beams glow brightest looking towards their lamps.
    public float Asymmetry { get; set; } = 0.7f;

    public int Steps { get; set; } = 16;

    public float MaxDistance { get; set; } = 1500.0f;

    private static int Half(int size) => Math.Max(1, size / 2);

    public void OnResize(VkExtent2D extent) {

        _scattering.Resize(Half(extent.Width), Half(extent.Height));

        WriteDescriptors();

    }

    private void WriteDescriptors() {

        Descriptors.WriteStorageImage(_device, _set, 0, _scattering.View);

        ((Composite)CompositePass).WriteDescriptors();

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _scattering.Prepare(cmd);

        Barriers.ShadersToCompute(cmd);
        _kernel.Dispatch(cmd, frame.FrameSet, _set, new float4(Coefficient, Asymmetry, Steps, MaxDistance), ComputeKernel.Groups(_scattering.Width, GroupSize), ComputeKernel.Groups(_scattering.Height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

    }

    // The renderer disposes CompositePass with its other passes.
    public void Dispose() {

        _kernel.Dispose();
        _scattering.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);

    }

    // Adds the scattered light over the scene.
    private sealed class Composite : IRenderPass {

        private readonly LightScattering _owner;

        private readonly VkDescriptorSetLayout _setLayout;
        private readonly VkDescriptorPool _pool;
        private readonly VkDescriptorSet _set;

        private readonly VkPipelineLayout _layout;
        private readonly VkPipeline _pipeline;

        public unsafe Composite(LightScattering owner, ShaderLibrary shaders) {

            _owner = owner;

            var device = owner._device;

            _setLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit)]);
            _pool = Descriptors.CreatePool(device, 1, [new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 }]);
            _set = Descriptors.Allocate(device, _pool, _setLayout);
            _layout = device.CreatePipelineLayout([_setLayout], [], null);

            var attachment = new VkPipelineColorBlendAttachmentState {

                BlendEnable = true,
                SrcColorBlendFactor = VkBlendFactor.One,
                DstColorBlendFactor = VkBlendFactor.One,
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
                FragmentShader = "light_scattering.frag",
                Cull = VkCullModeFlags.None,
                Depth = DepthMode.None,
                Blend = &blend,

            });

        }

        public string Name => "Light scattering composite";

        public RenderStage Stage => RenderStage.Transparent;

        public bool Enabled { get; set; } = true;

        public void WriteDescriptors() {

            Descriptors.WriteImage(_owner._device, _set, 0, _owner._scattering.View, _owner._sampler, VkImageLayout.General);

        }

        public void Record(in FrameContext frame) {

            if (!_owner.Enabled) {

                return;

            }

            var cmd = frame.CommandBuffer;

            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
            cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, _set, []);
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
