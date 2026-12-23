using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Game.Rendering.Volumetrics;

namespace FullThrust.Game.Rendering.Weather;

public sealed class WeatherRenderer : IRenderPass, IFrameUploader {

    private const int MapWidth = 2048;
    private const int MapHeight = 1024;
    private const int StormWidth = 1024;
    private const int StormHeight = 512;

    // Points across each of the two tiles of sky_cover.glsl.
    private const int CoverSize = 256;

    private const int Layers = 3;
    private const double KeySpacing = 1800;
    private const int Slices = 32;
    private const double FlowCycle = 6 * 3600;

    private static readonly ByteSize StateSize = ByteSize.Of<WeatherState>();
    private static readonly ByteSize KeySize = ByteSize.Of<WeatherKey>();

    private readonly DeviceEx _device;
    private readonly WeatherSystem _weather;
    private readonly VolumeNoise _noise;
    private readonly ClimateAtlas _climate;
    private readonly RenderTexture _weatherMap;
    private readonly RenderTexture _stormMap;
    private readonly RenderTexture _skyCover;
    private readonly VkSampler _mapSampler;
    private readonly VkDescriptorSetLayout _mapLayout;
    private readonly VkDescriptorSetLayout _coverLayout;
    private readonly VkDescriptorSetLayout _emptyLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet[] _mapSets = new VkDescriptorSet[Renderer.FramesInFlight];
    private readonly VkDescriptorSet _coverSet;
    private readonly VkDescriptorSet _emptySet;
    private readonly ComputeKernel _gridKernel;
    private readonly ComputeKernel _probeKernel;
    private readonly ComputeKernel _coverKernel;
    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly BufferEx[] _keyBuffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _keyMapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly bool[] _written = new bool[Renderer.FramesInFlight];

    private readonly long[] _held = [long.MinValue, long.MinValue, long.MinValue];
    private readonly List<(long Key, int FirstRow, int Rows)> _builds = [];
    private long _building = long.MinValue;
    private int _slice;

    public WeatherRenderer(GpuUploader uploader, ShaderLibrary shaders, FrameResources frames, VolumeNoise noise, WeatherSystem weather, CelestialSystem system) {

        var device = uploader.Device;

        _device = device;
        _weather = weather;
        _noise = noise;
        _climate = new ClimateAtlas(uploader, system);

        _weatherMap = new RenderTexture(device, "WeatherMap", VkFormat.R8G8B8A8UNorm, MapWidth, MapHeight, Layers);
        _stormMap = new RenderTexture(device, "StormMap", VkFormat.R8G8B8A8UNorm, StormWidth, StormHeight, Layers);
        _skyCover = new RenderTexture(device, "SkyCover", VkFormat.R16G16B16A16SFloat, CoverSize * 2, CoverSize);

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
            Descriptors.Binding(1, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(2, VkDescriptorType.StorageBuffer, VkShaderStageFlags.ComputeBit),

        ]);

        _coverLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit)]);
        _emptyLayout = Descriptors.CreateLayout(device, []);
        _pool = Descriptors.CreatePool(device, Renderer.FramesInFlight + 2, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = Renderer.FramesInFlight * 2 + 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = Renderer.FramesInFlight },

        ]);

        _emptySet = Descriptors.Allocate(device, _pool, _emptyLayout);
        _coverSet = Descriptors.Allocate(device, _pool, _coverLayout);
        Descriptors.WriteStorageImage(device, _coverSet, 0, _skyCover.View);
        _gridKernel = new ComputeKernel(device, shaders, "weather_grid.comp", frames.SetLayout, _mapLayout, ByteSize.Of<int4>());
        _probeKernel = new ComputeKernel(device, shaders, "weather_probe.comp", frames.SetLayout, _emptyLayout, ByteSize.Zero);
        _coverKernel = new ComputeKernel(device, shaders, "sky_cover.comp", frames.SetLayout, _coverLayout, ByteSize.Zero);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = HostBuffer("WeatherState", StateSize);
            _mapped[i] = _buffers[i].Map();
            _mapped[i].AsSpan<WeatherState>()[0] = default;
            frames.WriteStorageBuffer(i, GlobalBindings.Weather, _buffers[i].VkBuffer, StateSize);

            _keyBuffers[i] = HostBuffer("WeatherKeys", KeySize * Layers);
            _keyMapped[i] = _keyBuffers[i].Map();
            _mapSets[i] = Descriptors.Allocate(device, _pool, _mapLayout);
            Descriptors.WriteStorageImage(device, _mapSets[i], 0, _weatherMap.View);
            Descriptors.WriteStorageImage(device, _mapSets[i], 1, _stormMap.View);
            Descriptors.WriteStorageBuffer(device, _mapSets[i], 2, _keyBuffers[i].VkBuffer, KeySize * Layers);

        }

        frames.WriteImage(GlobalBindings.WeatherMap, _weatherMap.View, _mapSampler, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.StormMap, _stormMap.View, _mapSampler, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.SkyCover, _skyCover.View, _mapSampler, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.ClimateAtlas, _climate.View, _mapSampler);

    }

    public string Name => "Weather";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    public void Upload(in FrameContext frame) {

        ref var state = ref _mapped[frame.FrameIndex].AsSpan<WeatherState>()[0];

        if (_written[frame.FrameIndex]) {

            _weather.Local = state.Local;
            _weather.Nearby = state.Nearby;
            _weather.LocalStorm = state.LocalStorm;
            _weather.LocalClimate = state.LocalClimate;

        }

        var body = _weather.Body;
        var time = _weather.Time;

        _climate.Update(body);

        if (_weather.MapDirty) {

            for (var i = 0; i < Layers; i++) {

                _held[i] = long.MinValue;

            }

            _building = long.MinValue;
            _weather.MapDirty = false;

        }

        state.Wind = new float4(_weather.Wind, _weather.Gustiness);
        state.UpperWind = new float4(_weather.UpperShear, _weather.UpperShearSpeed);
        state.Fog = new float4(_weather.FogExtinction, _weather.FogHeight, _weather.Humidity, _weather.DustFraction);
        state.FogTint = new float4(_weather.FogTint, _weather.SnowFraction);
        state.Surface = new float4(_weather.Wetness, _weather.PuddleFill, _weather.DynamicSnowCover, _weather.DustFilm);

        var region = _weather.RegionCentre;

        state.Region = new float4((float)region.X, (float)region.Y, (float)region.Z, (float)_weather.Settings.RegionRadius);
        state.RegionWeather = _weather.ActiveRegionWeather();
        state.RegionStorm = _weather.ActiveRegionStorm();
        state.RegionExtra = new float4((float)_weather.RegionStrength, (float)(body?.Radius ?? 6.371e6), (float)_weather.ActiveArchetype(), (float)(_weather.Settings.Seed % 1000));

        PlanBuilds(time);

        var keys = _keyMapped[frame.FrameIndex].AsSpan<WeatherKey>();

        for (var i = 0; i < _builds.Count; i++) {

            WriteKey(ref keys[i], _builds[i]);

        }

        var position = time / KeySpacing;
        var key = (long)Math.Floor(position);

        state.Keyframe = new float4((float)((Ring(key) + (position - key) + 0.5) / Layers), (float)(time % 3600.0), _weather.PuddleScale, 0);

        WriteDrift(ref state, body);

        state.MoonDirection = new float4(_weather.MoonDirection, 0.99999f);
        state.MoonIlluminance = new float4(_weather.MoonIlluminance, 0);

        _weather.FillLightningState(ref state);

        _written[frame.FrameIndex] = true;

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _noise.Prepare(cmd, frame.FrameSet);
        _climate.Upload(cmd);
        _weatherMap.Prepare(cmd);
        _stormMap.Prepare(cmd);
        _skyCover.Prepare(cmd);

        if (_builds.Count > 0) {

            Barriers.ShadersToCompute(cmd);

            for (var i = 0; i < _builds.Count; i++) {

                var build = _builds[i];

                _gridKernel.Dispatch(cmd, frame.FrameSet, _mapSets[frame.FrameIndex], new int4(i, 0, 0, 0), ComputeKernel.Groups(MapWidth, 8), ComputeKernel.Groups(build.Rows, 8), 1);

            }

            Barriers.ComputeToShaders(cmd);

        }

        Barriers.ShadersToCompute(cmd);
        _probeKernel.Dispatch(cmd, frame.FrameSet, _emptySet, 1, 1, 1);
        _coverKernel.Dispatch(cmd, frame.FrameSet, _coverSet, ComputeKernel.Groups(CoverSize, 8), ComputeKernel.Groups(CoverSize, 8), 1);
        Barriers.ComputeToShaders(cmd);

    }

    private static int Ring(long key) => (int)(((key % Layers) + Layers) % Layers);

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
        var phase = time / FlowCycle;
        var a = Fraction(phase);
        var b = Fraction(phase + 0.5);

        key.Flow = new float4((float)(a * FlowCycle), (float)(b * FlowCycle), (float)(1 - Math.Abs(2 * a - 1)), (float)FlowCycle);
        key.Evolve = new float4((float)Fraction(time / (9 * 86400.0)), (float)Fraction(time / (30 * 3600.0)), (float)Fraction(time / (4 * 3600.0)), (float)Fraction(time / (20 * 86400.0)));
        key.Build = new float4(Ring(build.Key), build.FirstRow, build.Rows, 0);

        for (var i = 0; i < StormWeatherModel.CycloneCount; i++) {

            var cyclone = _weather.Model.CycloneAt(i, time);
            var centre = StormWeatherModel.Direction(cyclone.Latitude, cyclone.Longitude);

            key.Cyclones[i] = new float4((float)centre.X, (float)centre.Y, (float)centre.Z, (float)cyclone.Radius);
            key.CycloneInfo[i] = new float4((float)cyclone.Strength, Math.Sign(cyclone.Latitude), (float)(cyclone.Seed % 1000), cyclone.Tropical ? 1 : 0);

        }

        for (var i = 0; i < StormWeatherModel.ConvectiveCount; i++) {

            var cell = _weather.Model.CellAt(i, time);
            var centre = StormWeatherModel.Direction(cell.Latitude, cell.Longitude);
            var east = new double3(-Math.Sin(cell.Longitude), 0, -Math.Cos(cell.Longitude));
            var north = double3.Cross(centre, east);
            var shear = double3.Normalize(east * cell.ShearEast + north * cell.ShearNorth);

            key.CellCenters[i] = new float4((float)centre.X, (float)centre.Y, (float)centre.Z, (float)cell.CoreRadius);
            key.CellParams[i] = new float4((float)cell.AnvilRadius, (float)cell.Intensity, (float)cell.Maturity, (float)cell.ShelfStrength);
            key.CellShear[i] = new float4((float)shear.X, (float)shear.Y, (float)shear.Z, (float)((int)cell.Archetype + (cell.Seed % 100.0) * 0.005));

        }

    }

    private void WriteDrift(ref WeatherState state, CelestialBody? body) {

        state.ShapeDrift = new float4(0, 0, 0, 1);

        if (body?.Clouds is not { } clouds) {

            return;

        }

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

        _gridKernel.Dispose();
        _probeKernel.Dispose();
        _coverKernel.Dispose();
        _weatherMap.Dispose();
        _stormMap.Dispose();
        _skyCover.Dispose();
        _climate.Dispose();

        for (var i = 0; i < _buffers.Length; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();
            _keyMapped[i].Dispose();
            _keyBuffers[i].Dispose();

        }

        _device.DestroySampler(_mapSampler, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_mapLayout, null);
        _device.DestroyDescriptorSetLayout(_coverLayout, null);
        _device.DestroyDescriptorSetLayout(_emptyLayout, null);

    }

}
