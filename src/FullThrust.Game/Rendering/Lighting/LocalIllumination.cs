using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering.Lighting;

[StructLayout(LayoutKind.Sequential)]
public struct ProbePush {

    public float4 Params;
    public float4 Limits;

}

// Light around the camera, gathered from the finished frame: a colour pyramid for glossy reflections, an octahedral probe that remembers what the camera saw, and its irradiance harmonics.
public sealed class LocalIllumination : IRenderPass, IResizeListener, ILightingUniformsWriter {

    private const int GroupSize = 8;
    private const int PyramidLevels = 8;
    private const int ProbeSize = 256;
    private const int ProbeLevels = 9;

    // The harmonics read the 32x32 level: plenty for nine coefficients.
    private const int HarmonicsLevel = 3;

    private static readonly ByteSize HarmonicsSize = ByteSize.Of<float4>(9);

    private readonly DeviceEx _device;
    private readonly HdrTarget _target;
    private readonly FrameResources _frames;
    private readonly SceneLighting _lighting;

    private readonly VkSampler _linearSampler;
    private readonly VkSampler _pointSampler;

    private readonly VkDescriptorSetLayout _reduceLayout;
    private readonly VkDescriptorSetLayout _imageLayout;
    private readonly VkDescriptorSetLayout _bufferLayout;
    private readonly VkDescriptorPool _pool;

    private readonly VkDescriptorSet[] _pyramidSets = new VkDescriptorSet[PyramidLevels];
    private readonly VkDescriptorSet[] _probeSets = new VkDescriptorSet[ProbeLevels];
    private readonly VkDescriptorSet _updateSet;
    private readonly VkDescriptorSet _harmonicsSet;

    private readonly ComputeKernel _downsample;
    private readonly ComputeKernel _average;
    private readonly ComputeKernel _update;
    private readonly ComputeKernel _project;

    private readonly MipTexture _pyramid;
    private readonly MipTexture _probe;
    private readonly BufferEx _harmonics;

    private float _exposure = 1;
    private float _storedExposure = 1;
    private bool _captured;

    public LocalIllumination(DeviceEx device, ShaderLibrary shaders, HdrTarget target, FrameResources frames, SceneLighting lighting) {

        _device = device;
        _target = target;
        _frames = frames;
        _lighting = lighting;

        _linearSampler = CreateSampler(device, VkFilter.Linear);
        _pointSampler = CreateSampler(device, VkFilter.Nearest);

        _reduceLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _imageLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _bufferLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.StorageBuffer, VkShaderStageFlags.ComputeBit),

        ]);

        var reduceSets = PyramidLevels + ProbeLevels;

        _pool = Descriptors.CreatePool(device, reduceSets + 2, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = reduceSets },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = reduceSets * 2 + 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 1 },

        ]);

        for (var i = 0; i < PyramidLevels; i++) {

            _pyramidSets[i] = Descriptors.Allocate(device, _pool, _reduceLayout);

        }

        for (var i = 0; i < ProbeLevels; i++) {

            _probeSets[i] = Descriptors.Allocate(device, _pool, _reduceLayout);

        }

        _updateSet = Descriptors.Allocate(device, _pool, _imageLayout);
        _harmonicsSet = Descriptors.Allocate(device, _pool, _bufferLayout);

        _downsample = new ComputeKernel(device, shaders, "scene_pyramid.comp", _reduceLayout, ByteSize.Zero);
        _average = new ComputeKernel(device, shaders, "mip_average.comp", _reduceLayout, ByteSize.Zero);
        _update = new ComputeKernel(device, shaders, "probe_update.comp", frames.SetLayout, _imageLayout, ByteSize.Of<ProbePush>());
        _project = new ComputeKernel(device, shaders, "probe_sh.comp", frames.SetLayout, _bufferLayout, ByteSize.Of<float4>());

        _pyramid = new MipTexture(device, "ScenePyramid", HdrTarget.ColorFormat, Half(target.Extent.Width), Half(target.Extent.Height), PyramidLevels);
        _probe = new MipTexture(device, "LocalProbe", HdrTarget.ColorFormat, ProbeSize, ProbeSize, ProbeLevels);
        _harmonics = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "IrradianceHarmonics",
            BufferSize = HarmonicsSize,
            BufferUsage = VkBufferUsageFlags.UniformBufferBit | VkBufferUsageFlags.StorageBufferBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        WriteDescriptors();
        WriteProbeDescriptors();

    }

    public string Name => "Local illumination";

    public RenderStage Stage => RenderStage.PostProcess;

    // Stays on so its images are always valid to sample; the switches below turn its uses off.
    public bool Enabled { get; set; } = true;

    public bool ScreenReflections { get; set; } = true;

    public int ReflectionSteps { get; set; } = 48;

    // Depth a surface is assumed to have behind its face, as a share of its distance.
    public float ReflectionThickness { get; set; } = 0.03f;

    // One mirror ray stands for the lobe only while it is narrow; on rough ground it found single trunks and streaked them down the soil.
    public float ReflectionMaxRoughness { get; set; } = 0.4f;

    public bool ProbeReflections { get; set; } = true;

    public bool ProbeIrradiance { get; set; } = true;

    public float IrradianceStrength { get; set; } = 1.0f;

    // The probe lights everything within this many camera heights (plus 150 m) fully, and fades to the sky model over the next.
    public float IrradianceNear { get; set; } = 2.0f;

    public float IrradianceFar { get; set; } = 8.0f;

    // Past this many metres a point's sky and surroundings are no longer the camera's, however high it flies.
    public float ProbeReach { get; set; } = 3000.0f;

    // Share of a seen probe texel replaced each frame, and of an unseen one drawn back to the sky model.
    public float SeenBlend { get; set; } = 0.35f;

    public float UnseenRelax { get; set; } = 0.004f;

    public float HarmonicsBlend { get; set; } = 0.2f;

    // Distance stored for open sky; beyond this nothing needs parallax correction.
    public float SkyDistance { get; set; } = 60000.0f;

    // What lies within this share of the camera's height (4 to 30 m) is the camera's own subject, so it is left out of the probe.
    public float OwnShare { get; set; } = 0.3f;

    // Keeps nothing of what was seen before, while nothing is to be seen: the camera may be on its way to somewhere else.
    public bool Settling { get; set; }

    private static int Half(int size) => Math.Max(1, size / 2);

    private static VkSampler CreateSampler(DeviceEx device, VkFilter filter) {

        return device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = filter,
            MinFilter = filter,
            MipmapMode = filter == VkFilter.Linear ? VkSamplerMipmapMode.Linear : VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            MaxLod = VK.LOD_CLAMP_NONE,

        }, null);

    }

    public void OnResize(VkExtent2D extent) {

        _pyramid.Resize(Half(extent.Width), Half(extent.Height));

        WriteDescriptors();

    }

    private void WriteDescriptors() {

        for (var level = 0; level < _pyramid.Levels; level++) {

            Descriptors.WriteImage(_device, _pyramidSets[level], 0, _target.ColorView, _pointSampler);
            Descriptors.WriteStorageImage(_device, _pyramidSets[level], 1, _pyramid.Level(Math.Max(level - 1, 0)));
            Descriptors.WriteStorageImage(_device, _pyramidSets[level], 2, _pyramid.Level(level));

        }

        _frames.WriteImage(GlobalBindings.ScenePyramid, _pyramid.View, _linearSampler, VkImageLayout.General);

    }

    private void WriteProbeDescriptors() {

        for (var level = 0; level < _probe.Levels; level++) {

            Descriptors.WriteImage(_device, _probeSets[level], 0, _target.ColorView, _pointSampler);
            Descriptors.WriteStorageImage(_device, _probeSets[level], 1, _probe.Level(Math.Max(level - 1, 0)));
            Descriptors.WriteStorageImage(_device, _probeSets[level], 2, _probe.Level(level));

        }

        Descriptors.WriteStorageImage(_device, _updateSet, 0, _probe.Level(0));
        Descriptors.WriteStorageBuffer(_device, _harmonicsSet, 0, _harmonics.VkBuffer, HarmonicsSize);

        _frames.WriteImage(GlobalBindings.LocalProbe, _probe.View, _linearSampler, VkImageLayout.General);
        _frames.WriteUniformBuffer(GlobalBindings.IrradianceSh, _harmonics.VkBuffer, HarmonicsSize);

    }

    public void Fill(ref LightingUniforms uniforms, bool enabled) {

        _exposure = _lighting.Exposure;

        var valid = enabled && _captured;

        uniforms.History = new float4(_storedExposure, 1.0f / _storedExposure, valid ? 1 : 0, 0);
        uniforms.Reflection = new float4(ScreenReflections ? 1 : 0, ReflectionSteps, ReflectionThickness, ReflectionMaxRoughness);
        uniforms.Probe = new float4(valid && ProbeReflections ? 1 : 0, ProbeSize, _probe.Levels, SkyDistance);

        var near = Math.Min(150 + _lighting.CameraAltitude * IrradianceNear, ProbeReach * 0.5f);
        var far = Math.Min(near + 600 + _lighting.CameraAltitude * IrradianceFar, ProbeReach);

        uniforms.Irradiance = new float4(valid && ProbeIrradiance ? 1 : 0, IrradianceStrength, near, far);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _pyramid.Prepare(cmd);
        _probe.Prepare(cmd);

        Barriers.ShadersToCompute(cmd);

        Reduce(cmd, _downsample, _pyramid, _pyramidSets, 0);

        for (var level = 1; level < _pyramid.Levels; level++) {

            Reduce(cmd, _average, _pyramid, _pyramidSets, level);

        }

        var restart = _captured && !Settling ? 0 : 1;

        var push = new ProbePush {

            Params = new float4(SeenBlend, UnseenRelax, _exposure / _storedExposure, restart),
            Limits = new float4(SkyDistance, OwnShare, 0, 0),

        };

        _update.Dispatch(cmd, frame.FrameSet, _updateSet, push, ComputeKernel.Groups(ProbeSize, GroupSize), ComputeKernel.Groups(ProbeSize, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

        for (var level = 1; level < _probe.Levels; level++) {

            Reduce(cmd, _average, _probe, _probeSets, level);

        }

        _project.Dispatch(cmd, frame.FrameSet, _harmonicsSet, new float4(HarmonicsBlend, HarmonicsLevel, restart, 0), 1, 1, 1);

        // The scene reads the harmonics as a uniform block, which the general barrier does not cover.
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [

            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.UniformReadBit | VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit },

        ], [], []);

        _storedExposure = _exposure;
        _captured = true;

    }

    private static void Reduce(CommandBuffer cmd, ComputeKernel kernel, MipTexture texture, VkDescriptorSet[] sets, int level) {

        var width = MipTexture.LevelSize(texture.Width, level);
        var height = MipTexture.LevelSize(texture.Height, level);

        kernel.Dispatch(cmd, default, sets[level], ComputeKernel.Groups(width, GroupSize), ComputeKernel.Groups(height, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

    }

    public void Dispose() {

        _downsample.Dispose();
        _average.Dispose();
        _update.Dispose();
        _project.Dispose();
        _pyramid.Dispose();
        _probe.Dispose();
        _harmonics.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_reduceLayout, null);
        _device.DestroyDescriptorSetLayout(_imageLayout, null);
        _device.DestroyDescriptorSetLayout(_bufferLayout, null);
        _device.DestroySampler(_linearSampler, null);
        _device.DestroySampler(_pointSampler, null);

    }

}
