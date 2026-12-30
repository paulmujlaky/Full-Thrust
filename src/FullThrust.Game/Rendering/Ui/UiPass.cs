using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Assets;

namespace FullThrust.Game.Rendering.Ui;

// Draws the canvas over the finished image in one call, in the order it was filled.
public sealed class UiPass : IRenderPass {

    private readonly DeviceEx _device;
    private readonly GpuUploader _uploader;
    private readonly TrueTypeFont _text;
    private readonly TrueTypeFont _numbers;

    private readonly VkSampler _sampler;
    private readonly VkSampler _smooth;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _pipeline;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];

    private GpuTexture? _texture;
    private GpuTexture? _pictures;

    public UiPass(DeviceEx device, GpuUploader uploader, VkRenderPass renderPass, ShaderLibrary shaders, TrueTypeFont text, TrueTypeFont numbers, double scale) {

        _device = device;
        _uploader = uploader;
        _text = text;
        _numbers = numbers;

        for (var i = 0; i < _buffers.Length; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "Ui",
                BufferSize = ByteSize.Of<UiVertex>(UiCanvas.Capacity),
                BufferUsage = VkBufferUsageFlags.VertexBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();

        }

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _smooth = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            MaxLod = 2,

        }, null);

        _setLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit), Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.FragmentBit)]);
        _pool = Descriptors.CreatePool(device, 1, [new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 2 }]);
        _set = Descriptors.Allocate(device, _pool, _setLayout);

        _layout = device.CreatePipelineLayout([_setLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit, Offset = ByteSize.Zero, Size = ByteSize.Of<float2>() },

        ], null);

        _pipeline = CreatePipeline(renderPass, shaders);
        Atlas = Fill(scale);
        Show(new byte[4], 1, 1);

    }

    public UiCanvas Canvas { get; } = new();

    public GlyphAtlas Atlas { get; private set; }

    public string Name => "UI";

    public RenderStage Stage => RenderStage.Overlay;

    public bool Enabled { get; set; } = true;

    // Text is filled at the screen's own pixels, so another scale needs another atlas.
    public void SetScale(double scale) {

        if (Math.Abs(scale - Atlas.Scale) < 1e-3) {

            return;

        }

        _device.WaitIdle();
        Atlas = Fill(scale);

    }

    // A sheet of pictures for the canvas to draw from, in place of the one before.
    public void Show(byte[] pixels, int width, int height) {

        var texture = new GpuTexture(_uploader, "Pictures", pixels, width, height, srgb: true);

        _device.WaitIdle();
        _uploader.Flush();
        Descriptors.WriteImage(_device, _set, 1, texture.View, _smooth);
        _pictures?.Dispose();
        _pictures = texture;

    }

    private GlyphAtlas Fill(double scale) {

        var atlas = new GlyphAtlas(_text, _numbers, scale);
        var texture = new GpuTexture(_uploader, "Glyphs", atlas.Pixels, atlas.Width, atlas.Height, srgb: false);

        _uploader.Flush();
        Descriptors.WriteImage(_device, _set, 0, texture.View, _sampler);
        _texture?.Dispose();
        _texture = texture;

        return atlas;

    }

    public void Record(in FrameContext frame) {

        var vertices = Canvas.Vertices;

        if (vertices.Length == 0) {

            return;

        }

        vertices.CopyTo(_mapped[frame.FrameIndex].AsSpan<UiVertex>());

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, [_set], []);
        cmd.BindVertexBuffer(0, _buffers[frame.FrameIndex].VkBuffer);
        cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit, ByteSize.Zero, new float2(frame.OutputExtent.Width, frame.OutputExtent.Height));
        cmd.Draw(vertices.Length, 1, 0, 0);

    }

    private unsafe VkPipeline CreatePipeline(VkRenderPass renderPass, ShaderLibrary shaders) {

        var input = new VertexInput(1, 5)
            .AddBinding<UiVertex>(0, VkVertexInputRate.Vertex)
            .AddAttribute(0, 0, VkFormat.R32G32SFloat, ByteSize.Zero)
            .AddAttribute(1, 0, VkFormat.R32G32SFloat, new ByteSize(8))
            .AddAttribute(2, 0, VkFormat.R32G32B32A32SFloat, new ByteSize(16))
            .AddAttribute(3, 0, VkFormat.R32G32B32A32SFloat, new ByteSize(32))
            .AddAttribute(4, 0, VkFormat.R32SFloat, new ByteSize(48));

        return Pipelines.Create(_device, shaders, new PipelineDesc {

            RenderPass = renderPass,
            Layout = _layout,

            VertexShader = "ui.vert",
            FragmentShader = "ui.frag",
            VertexInput = input,

            Cull = VkCullModeFlags.None,
            Depth = DepthMode.None,
            Blend = Presets.BlendState.BlendColorAlpha,

        });

    }

    public void Dispose() {

        _device.DestroyPipeline(_pipeline, null);
        _device.DestroyPipelineLayout(_layout, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);
        _device.DestroySampler(_sampler, null);
        _device.DestroySampler(_smooth, null);
        _texture?.Dispose();
        _pictures?.Dispose();

        for (var i = 0; i < _buffers.Length; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();

        }

    }

}
