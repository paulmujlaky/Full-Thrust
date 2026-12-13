using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Game.Rendering.Volumetrics;

namespace FullThrust.Game.Rendering.Weather;

// The global weather map as a ring of keyframes: shaders blend one into the next while the one after builds a band of rows per frame, so the map never changes in steps.
public sealed class WeatherRenderer : IRenderPass, IFrameUploader {

    private const int MapWidth = 2048;
    private const int MapHeight = 1024;

    // Keyframes held at once: the two being blended and the one being built.
    private const int Layers = 3;

    // Weather-clock seconds between keyframes.
    private const double KeySpacing = 1800;

    // A keyframe is built over this many frames.
    private const int Slices = 16;

    // Seconds each advection phase runs before it hands over; the noise drifts at most this long before it restarts.
    private const double FlowCycle = 6 * 3600;

    private static readonly ByteSize StateSize = ByteSize.Of<WeatherState>();
    private static readonly ByteSize KeySize = ByteSize.Of<WeatherKey>();

    private readonly DeviceEx _device;
    private readonly WeatherSystem _weather;
    private readonly VolumeNoise _noise;
    private readonly CloudFloor _floor;
    private readonly RenderTexture _map;
    private readonly VkSampler _mapSampler;
    private readonly VkDescriptorSetLayout _mapLayout;
    private readonly VkDescriptorSetLayout _emptyLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _mapSets = new VkDescriptorSet[Renderer.FramesInFlight];
    private readonly VkDescriptorSet _emptySet;
    private readonly ComputeKernel _mapKernel;
    private readonly ComputeKernel _localKernel;
    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly BufferEx[] _keyBuffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _keyMapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly bool[] _written = new bool[Renderer.FramesInFlight];

    // The keyframe each layer holds once built, or long.MinValue.
    private readonly long[] _held = [long.MinValue, long.MinValue, long.MinValue];

    private readonly List<(long Key, int FirstRow, int Rows)> _builds = [];
    private long _building = long.MinValue;
    private int _slice;

    public WeatherRenderer(GpuUploader uploader, ShaderLibrary shaders, FrameResources frames, VolumeNoise noise, WeatherSystem weather, CelestialSystem system) {

        var device = uploader.Device;

        _device = device;
        _weather = weather;
        _noise = noise;
        _floor = new CloudFloor(uploader, system);

        _map = new RenderTexture(device, "WeatherMap", VkFormat.R8G8B8A8UNorm, MapWidth, MapHeight, Layers);

        // Repeating in depth closes the ring, so the blend from the last layer runs on into the first.
        _mapSampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.Repeat,

        }, null);

        _mapLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.StorageBuffer, VkShaderStageFlags.ComputeBit),

        ]);

        _emptyLayout = Descriptors.CreateLayout(device, []);
        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight + 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = Renderer.FramesInFlight },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight },

        ]);

        _emptySet = Descriptors.Allocate(device, _pool, _emptyLayout);
        _mapKernel = new ComputeKernel(device, shaders, "planet_weather.comp", frames.SetLayout, _mapLayout, ByteSize.Of<int4>());
        _localKernel = new ComputeKernel(device, shaders, "weather_local.comp", frames.SetLayout, _emptyLayout, ByteSize.Zero);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = HostBuffer("WeatherState", StateSize);
            _mapped[i] = _buffers[i].Map();
            _mapped[i].AsSpan<WeatherState>()[0] = default;
            frames.WriteStorageBuffer(i, GlobalBindings.Weather, _buffers[i].VkBuffer, StateSize);

            _keyBuffers[i] = HostBuffer("WeatherKeys", KeySize * Layers);
            _keyMapped[i] = _keyBuffers[i].Map();
            _mapSets[i] = Descriptors.Allocate(device, _pool, _mapLayout);
            Descriptors.WriteStorageImage(device, _mapSets[i], 0, _map.View);
            Descriptors.WriteStorageBuffer(device, _mapSets[i], 1, _keyBuffers[i].VkBuffer, KeySize * Layers);

        }

        frames.WriteImage(GlobalBindings.WeatherMap, _map.View, _mapSampler, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.CloudFloor, _floor.View, _mapSampler);

    }

    public string Name => "Weather";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    public void Upload(in FrameContext frame) {

        ref var state = ref _mapped[frame.FrameIndex].AsSpan<WeatherState>()[0];

        // The GPU wrote this buffer's local fields when it last used it, which the fence has seen finish.
        if (_written[frame.FrameIndex]) {

            _weather.Local = state.Local;
            _weather.Nearby = state.Nearby;

        }

        var body = _weather.Body;
        var time = _weather.Time;

        _floor.Update(body);

        state.Wind = new float4(_weather.Wind, _weather.Gustiness);
        state.Fog = new float4(_weather.FogExtinction, _weather.FogHeight, _weather.Humidity, _weather.Wetness);
        state.Lightning = new float4(_weather.LightningPosition, _weather.LightningFlash);

        var region = _weather.RegionCentre;
        var regime = _weather.Regime;

        state.Region = new float4((float)region.X, (float)region.Y, (float)region.Z, (float)_weather.Settings.RegionRadius);
        state.RegionWeather = new float4((float)regime.Cover, (float)regime.Depth, (float)regime.Cumuliform, (float)regime.Cirrus);
        state.RegionExtra = new float4((float)_weather.RegionStrength, (float)(body?.Radius ?? 6.371e6), 0, 0);

        PlanBuilds(time);

        var keys = _keyMapped[frame.FrameIndex].AsSpan<WeatherKey>();

        for (var i = 0; i < _builds.Count; i++) {

            WriteKey(ref keys[i], _builds[i]);

        }

        // Layer centres sit at (layer + 0.5) / Layers; between keyframes k and k + 1 the coordinate runs from one centre to the next.
        var position = time / KeySpacing;
        var key = (long)Math.Floor(position);

        state.Keyframe = new float4((float)((Ring(key) + (position - key) + 0.5) / Layers), 0, 0, 0);

        WriteDrift(ref state, body);

        state.MoonDirection = new float4(_weather.MoonDirection, 0.99999f);
        state.MoonIlluminance = new float4(_weather.MoonIlluminance, 0);

        _written[frame.FrameIndex] = true;

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _noise.Prepare(cmd, frame.FrameSet);
        _floor.Upload(cmd);
        _map.Prepare(cmd);

        if (_builds.Count > 0) {

            Barriers.ShadersToCompute(cmd);

            for (var i = 0; i < _builds.Count; i++) {

                _mapKernel.Dispatch(cmd, frame.FrameSet, _mapSets[frame.FrameIndex], new int4(i, 0, 0, 0), ComputeKernel.Groups(MapWidth, 8), ComputeKernel.Groups(_builds[i].Rows, 8), 1);

            }

            Barriers.ComputeToShaders(cmd);

        }

        _localKernel.Dispatch(cmd, frame.FrameSet, _emptySet, 1, 1, 1);
        Barriers.ComputeToShaders(cmd);

    }

    private static int Ring(long key) => (int)(((key % Layers) + Layers) % Layers);

    // The two keyframes in use must be whole; a jump in time rebuilds them at once. The next one builds a band at a time.
    private void PlanBuilds(double time) {

        _builds.Clear();

        var key = (long)Math.Floor(time / KeySpacing);

        for (var k = key; k <= key + 1; k++) {

            if (_held[Ring(k)] != k) {

                _builds.Add((k, 0, MapHeight));
                _held[Ring(k)] = k;

            }

        }

        var next = key + 2;

        if (_held[Ring(next)] == next) {

            return;

        }

        if (_building != next) {

            _building = next;
            _slice = 0;

        }

        var rows = MapHeight / Slices;

        _builds.Add((next, _slice * rows, rows));
        _slice++;

        if (_slice == Slices) {

            _held[Ring(next)] = next;
            _building = long.MinValue;

        }

    }

    private void WriteKey(ref WeatherKey key, (long Key, int FirstRow, int Rows) build) {

        var time = build.Key * KeySpacing;

        // Two phases of the same drift half a cycle apart, each weighted by a triangle so neither is seen as it restarts.
        var phase = time / FlowCycle;
        var a = Fraction(phase);
        var b = Fraction(phase + 0.5);

        key.Flow = new float4((float)(a * FlowCycle), (float)(b * FlowCycle), (float)(1 - Math.Abs(2 * a - 1)), (float)FlowCycle);

        // Synoptic patterns renew over days, mesoscale ones over hours, cells within the hour.
        key.Evolve = new float4((float)Fraction(time / (9 * 86400.0)), (float)Fraction(time / (30 * 3600.0)), (float)Fraction(time / (4 * 3600.0)), (float)Fraction(time / (20 * 86400.0)));
        key.Build = new float4(Ring(build.Key), build.FirstRow, build.Rows, 0);

        for (var i = 0; i < WeatherModel.Count; i++) {

            var cyclone = _weather.Model.At(i, time);
            var centre = WeatherModel.Direction(cyclone.Latitude, cyclone.Longitude);

            key.Cyclones[i] = new float4((float)centre.X, (float)centre.Y, (float)centre.Z, (float)cyclone.Radius);
            key.CycloneInfo[i] = new float4((float)cyclone.Strength, Math.Sign(cyclone.Latitude), (float)(cyclone.Seed % 1000), cyclone.Tropical ? 1 : 0);

        }

    }

    // The layer turns east round the body's axis at its wind speed and its billows overturn slowly: both run on time alone, so nothing in a cloud depends on where the camera is.
    private void WriteDrift(ref WeatherState state, Core.Bodies.CelestialBody? body) {

        state.ShapeDrift = new float4(0, 0, 0, 1);

        if (body?.Clouds is not { } clouds) {

            return;

        }

        // Cloud level winds run faster than the surface flow.
        var (sine, cosine) = Math.SinCos(clouds.WindSpeed * 1.6 * _weather.Time / body.Radius % Math.Tau);
        var rising = _weather.Time * 0.6;

        state.ShapeDrift = new float4(0, (float)Fraction(rising / clouds.ShapeScale), 0, (float)cosine);
        state.DetailDrift = new float4((float)Fraction(rising * 0.7 / clouds.DetailScale), (float)Fraction(rising * 1.6 / clouds.DetailScale), (float)Fraction(rising * 0.4 / clouds.DetailScale), (float)sine);

    }

    private BufferEx HostBuffer(string name, ByteSize size) => _device.CreateBuffer(new BufferEx.CreateInfo {

        Name = name,
        BufferSize = size,
        BufferUsage = VkBufferUsageFlags.StorageBufferBit,
        AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

    });

    private static double Fraction(double x) => x - Math.Floor(x);

    public void Dispose() {

        _mapKernel.Dispose();
        _localKernel.Dispose();
        _map.Dispose();
        _floor.Dispose();

        for (var i = 0; i < _buffers.Length; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();
            _keyMapped[i].Dispose();
            _keyBuffers[i].Dispose();

        }

        _device.DestroySampler(_mapSampler, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_mapLayout, null);
        _device.DestroyDescriptorSetLayout(_emptyLayout, null);

    }

}
