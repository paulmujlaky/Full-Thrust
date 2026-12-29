using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Flight.Effects;
using FullThrust.Game.Flight.Exhaust;
using FullThrust.Game.Rendering.Entry;
using FullThrust.Game.Rendering.Lighting;
using FullThrust.Game.Rendering.Ocean;
using FullThrust.Game.Terrain;

namespace FullThrust.Game.Rendering;

[InlineArray(WindMaps.FirstMatrix + WindMaps.ViewCount)]
public struct CascadeMatrices {

    private float4x4 _element;

}

[InlineArray(MaxOccluders)]
public struct OccluderVectors {

    public const int MaxOccluders = 2;

    private float4 _element;

}

[InlineArray(MaxPointLights)]
public struct LightVectors {

    public const int MaxPointLights = 8;

    private float4 _element;

}

// Mirrors the Frame block in Shaders/common.glsl (std140, so everything is a vec4 or mat4).
[StructLayout(LayoutKind.Sequential)]
public struct FrameUniforms {

    public float4x4 View;
    public float4x4 Projection;
    public float4x4 ViewProjection;
    public float4x4 InverseViewProjection;

    public float4 CameraPosition;

    // w is the cosine of the sun's angular radius.
    public float4 SunDirection;
    public float4 SunIlluminance;

    public float4 AmbientUp;
    public float4 SkyIrradiance;
    public float4 GroundIrradiance;

    // x exposure, y EV100, z seconds since the last frame, w seconds.
    public float4 Exposure;

    public CascadeMatrices ShadowViewProjection;

    // Far view distance of each cascade.
    public float4 ShadowSplits;

    // World size of one shadow texel in each cascade.
    public float4 ShadowTexel;

    // x cascade count (0 disables), y normal offset in texels, z filter radius in texels, w tints cascades.
    public float4 ShadowParams;

    // x: 1 when the ambient occlusion image holds this frame's result.
    public float4 AmbientOcclusion;

    public AtmosphereUniforms Atmosphere;

    public float4 Viewport;

    public float4 CloudShell;
    public float4 CloudWeather;
    public float4 CloudRotation;
    public float4 CloudDomain;
    public float4 CloudDrift;
    public float4 CloudMotion;
    public float4 CloudShadow;
    public float4 CloudAnchor;
    public CycloneVectors Cyclones;

    // Point lights such as engine plumes: xyz position, w softening radius; rgb intensity in candela; x count.
    public LightVectors LightPositions;
    public LightVectors LightIntensities;
    public LightVectors LightDirections;
    public float4 LightCount;

    // Bodies that can pass in front of the sun: xyz centre relative to the camera, w radius; rgb of the sunlight each leaks into its umbra.
    public OccluderVectors Occluders;
    public OccluderVectors OccluderGlow;

    // Last frame's view-projection in last frame's render-local space, and this frame's, both without the sub-pixel jitter.
    public float4x4 PreviousViewProjection;
    public float4x4 UnjitteredViewProjection;

    // xy: this frame's jitter in NDC; zw: last frame's.
    public float4 Jitter;

    public TerrainMotions TerrainMotion;
    public TerrainCenters TerrainCenter;

    // x world size of a horizon-map texel, y 1 when the map is valid, z one over its resolution.
    public float4 HorizonShadow;

    // x 1 when the point lights have shadow maps, y their near plane, z one over their resolution.
    public float4 LightShadow;

    // xyz: a point fixed to the ground below, in render-local space; maps snap their texels to it.
    public float4 GroundAnchor;

    // The nearest sea's wave frame: see OceanWaves.Frame.
    public WaveVectors Waves;

    // x: the terrain slot of the body the clouds hang over, or -1; TAA moves cloud with that body's ground. y: render pixels per texel of the resolved clouds across.
    public float4 VolumeBody;

    // xy: the output's size; z: render pixels per output pixel; w: frames rendered, wrapped.
    public float4 OutputSize;

    // x: 1 when clouds were drawn last frame, so CloudDistance holds what was seen and passes behind cloud may skip their shading; y: frames old its texels may be; z: time warp.
    public float4 CloudCover;

    // Cones of gas about the vessels, four vectors each: see GasMotions; x of the count.
    public PlumeVectors Plumes;
    public float4 PlumeCount;

    // How the maps of ground_map.glsl lie round the eye: the point of the clouded body under it, w the metres over which their spacing holds; east there, w how many e-folds the sky cover map reaches; and north.
    public float4 GroundMapUp;
    public float4 GroundMapEast;
    public float4 GroundMapNorth;

    // The face of a cube the maps of cloud_maps.glsl lie along: see CloudGrid.
    public float4 CloudGridEast;
    public float4 CloudGridNorth;
    public float4 CloudGridUp;

    // How the patterns winds draw in the clouds are read: see WeatherSimulation.Patterns.
    public float4 CloudPatterns;

    // What explosions left: see BlazeSystem. xyz two axes of the body they lie on, w of the first how many there are.
    public ScarVectors Scars;
    public float4 ScarAxisX;
    public float4 ScarAxisZ;

}

[InlineArray(BlazeSystem.MostScars * 2)]
public struct ScarVectors {

    private float4 _element;

}

[InlineArray(GasMotions.Capacity * 4)]
public struct PlumeVectors {

    private float4 _element;

}

[InlineArray(MaxBodies)]
public struct TerrainMotions {

    public const int MaxBodies = 4;

    private float4x4 _element;

}

[InlineArray(Weather.WeatherSimulation.StormCount * 2)]
public struct CycloneVectors {

    private float4 _element;

}

[InlineArray(TerrainMotions.MaxBodies)]
public struct TerrainCenters {

    private float4 _element;

}

[InlineArray(OceanWaves.FrameVectors)]
public struct WaveVectors {

    private float4 _element;

}

// Descriptor set 0, shared by every scene pipeline: frame uniforms plus the textures any shader may sample.
public static class GlobalBindings {

    public const int Frame = 0;
    public const int ShadowMap = 1;
    public const int AmbientOcclusion = 2;
    public const int TransmittanceLut = 3;
    public const int MultiScatterLut = 4;
    public const int SkyViewLut = 5;
    public const int IrradianceLut = 6;
    public const int AerialPerspective = 7;
    public const int CloudNoise = 8;
    public const int SkyShafts = 9;
    public const int CloudShadowMap = 10;
    public const int WeatherMap = 11;
    public const int AerialTransmittance = 12;
    public const int HorizonShadowMap = 13;
    public const int LightShadowMap = 14;
    public const int OceanWaves = 15;

    // Lighting: its own uniform block (lighting.glsl), then the images reflections, ambient and soft shadows read.
    public const int Lighting = 16;
    public const int HiZ = 17;
    public const int PreviousScene = 18;
    public const int ScenePyramid = 19;
    public const int LocalProbe = 20;
    public const int IrradianceSh = 21;
    public const int ShadowDepth = 22;
    public const int SceneVelocity = 23;

    // How far off the clouds of each ray lie, so TAA can move cloud with the ground it hangs over.
    public const int CloudDistance = 24;

    // Height, land, warmth and moisture of the ground: SurfaceClimate.cs.
    public const int SurfaceClimate = 25;

    // The sky seen from sea level for any height of the sun, which surfaces far from the camera reflect.
    public const int SurfaceSkyLut = 26;

    // Storms, rain and cloud heights, beside the cover in WeatherMap: weather_compose.comp.
    public const int StormMap = 27;

    // The air in front of the surface for high cameras, a texel per block of pixels: Rendering/SurfaceHaze.cs.
    public const int SurfaceHaze = 28;
    public const int SurfaceHazeTransmittance = 29;

    // What the clouds do to the light over the ground round the eye: Rendering/Clouds/SkyCover.cs, sky_cover.glsl.
    public const int SkyCover = 30;

    // The sea bed round the camera: Rendering/Ocean/OceanBathymetry.cs, swash.glsl.
    public const int OceanBed = 31;

    // Columns of cloud round the eye and over the rest of the globe: Rendering/Clouds/CloudColumns.cs, cloud_maps.glsl.
    public const int CloudColumns = 32;
    public const int CloudBounds = 33;
    public const int CloudGlobe = 34;
    public const int CloudGlobeShape = 35;

    // Light within the clouds: Rendering/Clouds/CloudLight.cs, cloud_light.glsl.
    public const int CloudExtinction = 36;
    public const int CloudLight = 37;
    public const int CloudFlow = 38;

    // How winds have drawn the clouds out, for the lower ones and for the ice aloft: Rendering/Weather/WeatherSimulation.cs, cloud_patterns.glsl.
    public const int CloudPatterns = 39;
    public const int CloudPatternsAloft = 40;

    // The noise that shapes single clouds: Rendering/Clouds/CloudNoise.cs, cloud_shapes.comp, clouds.glsl.
    public const int CloudShapes = 41;

    // What shapes the columns of cloud: beside CloudColumns.
    public const int CloudForms = 42;

    // CloudDistance as the frame before left it, for what is drawn ahead of the clouds: common.glsl.
    public const int PastCloudDistance = 43;

    // Every binding but the uniform blocks is a combined image sampler; add new ones here and in common.glsl or lighting.glsl.
    public const int Count = 44;

    public static bool IsUniformBlock(int binding) => binding is Frame or Lighting or IrradianceSh;

    // Images under one binding, which only compute shaders read where there is more than one.
    public static int Elements(int binding) => binding is CloudPatterns or CloudPatternsAloft ? 4 : 1;

    // A storage buffer set apart from the images: the weather state of Rendering/Weather/WeatherState.cs and weather.glsl.
    public const int Weather = 44;

}

// One uniform buffer per frame in flight, bound as descriptor set 0 by every scene pipeline.
public sealed class FrameResources : IDisposable {

    private const VkShaderStageFlags AllStages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit | VkShaderStageFlags.ComputeBit;

    private readonly DeviceEx _device;

    private readonly VkDescriptorPool _pool;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[Renderer.FramesInFlight];

    private readonly BufferEx[] _lightingBuffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _lightingMapped = new MappedMemory[Renderer.FramesInFlight];

    public FrameResources(DeviceEx device) {

        _device = device;

        Span<VkDescriptorSetLayoutBinding> bindings = stackalloc VkDescriptorSetLayoutBinding[GlobalBindings.Count + 1];

        var blocks = 0;
        var images = 0;

        for (var i = 0; i < GlobalBindings.Count; i++) {

            var block = GlobalBindings.IsUniformBlock(i);
            var elements = GlobalBindings.Elements(i);

            bindings[i] = Descriptors.Binding(i, block ? VkDescriptorType.UniformBuffer : VkDescriptorType.CombinedImageSampler, elements > 1 ? VkShaderStageFlags.ComputeBit : AllStages, elements);
            blocks += block ? 1 : 0;
            images += block ? 0 : elements;

        }

        bindings[GlobalBindings.Count] = Descriptors.Binding(GlobalBindings.Weather, VkDescriptorType.StorageBuffer, AllStages);

        SetLayout = Descriptors.CreateLayout(device, bindings);

        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = Renderer.FramesInFlight * blocks },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = Renderer.FramesInFlight * images },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight },

        ]);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "FrameUniforms",
                BufferSize = ByteSize.Of<FrameUniforms>(),
                BufferUsage = VkBufferUsageFlags.UniformBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();
            _sets[i] = Descriptors.Allocate(device, _pool, SetLayout);

            Descriptors.WriteUniformBuffer(device, _sets[i], GlobalBindings.Frame, _buffers[i].VkBuffer, ByteSize.Of<FrameUniforms>());

            _lightingBuffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "LightingUniforms",
                BufferSize = ByteSize.Of<LightingUniforms>(),
                BufferUsage = VkBufferUsageFlags.UniformBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _lightingMapped[i] = _lightingBuffers[i].Map();

            Descriptors.WriteUniformBuffer(device, _sets[i], GlobalBindings.Lighting, _lightingBuffers[i].VkBuffer, ByteSize.Of<LightingUniforms>());

        }

    }

    public VkDescriptorSetLayout SetLayout { get; }

    public VkDescriptorSet Set(int frameIndex) => _sets[frameIndex];

    public void Write(int frameIndex, in FrameUniforms uniforms) => _mapped[frameIndex].AsSpan<FrameUniforms>()[0] = uniforms;

    public void Write(int frameIndex, in LightingUniforms uniforms) => _lightingMapped[frameIndex].AsSpan<LightingUniforms>()[0] = uniforms;

    // A uniform block another pass fills on the GPU; at load, like WriteImage.
    public void WriteUniformBuffer(int binding, VkBuffer buffer, ByteSize size) {

        foreach (var set in _sets) {

            Descriptors.WriteUniformBuffer(_device, set, binding, buffer, size);

        }

    }

    // Not per frame: call at load or on resize, while no frame that uses the sets is in flight.
    public void WriteImage(int binding, VkImageView view, VkSampler sampler, VkImageLayout layout = VkImageLayout.ShaderReadOnlyOptimal, int element = 0) {

        foreach (var set in _sets) {

            Descriptors.WriteImage(_device, set, binding, view, sampler, layout, element);

        }

    }

    // One image per frame in flight, written at load like WriteImage.
    public void WriteImage(int frameIndex, int binding, VkImageView view, VkSampler sampler, VkImageLayout layout) => Descriptors.WriteImage(_device, _sets[frameIndex], binding, view, sampler, layout);

    // One buffer per frame in flight, written at load like WriteImage.
    public void WriteStorageBuffer(int frameIndex, int binding, VkBuffer buffer, ByteSize size) => Descriptors.WriteStorageBuffer(_device, _sets[frameIndex], binding, buffer, size);

    public void Dispose() {

        for (var i = 0; i < _buffers.Length; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();
            _lightingMapped[i].Dispose();
            _lightingBuffers[i].Dispose();

        }

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(SetLayout, null);

    }

}
