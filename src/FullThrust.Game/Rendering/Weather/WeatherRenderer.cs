using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.StbApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Game.Rendering.Volumetrics;

namespace FullThrust.Game.Rendering.Weather;

// Keeps the global weather map evolving on the GPU, a band of rows per frame, and publishes the weather state every shader reads.
public sealed class WeatherRenderer : IRenderPass, IFrameUploader {

    private const int MapWidth = 2048;
    private const int MapHeight = 1024;

    // The whole map is rebuilt over this many frames; weather changes far too slowly for the band to show.
    private const int Slices = 16;

    // Seconds each advection phase runs before it hands over; the noise drifts at most this long before it restarts.
    private const double FlowCycle = 6 * 3600;

    // Share of the coverage map's width cross-faded to close its dateline seam.
    private const int WrapBandFraction = 32;

    private static readonly ByteSize StateSize = ByteSize.Of<WeatherState>();

    private readonly DeviceEx _device;
    private readonly WeatherSystem _weather;
    private readonly VolumeNoise _noise;

    private readonly RenderTexture _map;
    private readonly GpuTexture _satellite;
    private readonly VkSampler _satelliteSampler;
    private readonly VkSampler _mapSampler;

    private readonly VkDescriptorSetLayout _mapLayout;
    private readonly VkDescriptorSetLayout _emptyLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _mapSet;
    private readonly VkDescriptorSet _emptySet;
    private readonly ComputeKernel _mapKernel;
    private readonly ComputeKernel _localKernel;

    private readonly BufferEx[] _buffers = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _mapped = new MappedMemory[Renderer.FramesInFlight];
    private readonly bool[] _written = new bool[Renderer.FramesInFlight];

    private int _slice;
    private bool _built;
    private double _lastTime = double.NaN;

    public WeatherRenderer(DeviceEx device, ShaderLibrary shaders, FrameResources frames, GpuUploader uploader, VolumeNoise noise, WeatherSystem weather) {

        _device = device;
        _weather = weather;
        _noise = noise;

        using var pixels = Stb.Load(Path.Combine(AppContext.BaseDirectory, "data", "textures", "weather", "blue-marble-clouds.png"), 4);
        var band = Math.Max(1, pixels.Width / WrapBandFraction);
        var wrapped = VolumeNoise.WrapLongitude(pixels.AsSpan(), pixels.Width, pixels.Height, band);

        _satellite = new GpuTexture(uploader, "SatelliteCoverage", wrapped, pixels.Width - band, pixels.Height, srgb: false);
        _map = new RenderTexture(device, "WeatherMap", VkFormat.R8G8B8A8UNorm, MapWidth, MapHeight);
        uploader.Flush();

        _satelliteSampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            MaxLod = 16,

        }, null);

        _mapSampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.Repeat,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _mapLayout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),

        ]);

        _emptyLayout = Descriptors.CreateLayout(device, []);

        _pool = Descriptors.CreatePool(device, 2, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 },

        ]);

        _mapSet = Descriptors.Allocate(device, _pool, _mapLayout);
        _emptySet = Descriptors.Allocate(device, _pool, _emptyLayout);
        Descriptors.WriteStorageImage(device, _mapSet, 0, _map.View);
        Descriptors.WriteImage(device, _mapSet, 1, _satellite.View, _satelliteSampler);

        _mapKernel = new ComputeKernel(device, shaders, "planet_weather.comp", frames.SetLayout, _mapLayout, ByteSize.Zero);
        _localKernel = new ComputeKernel(device, shaders, "weather_local.comp", frames.SetLayout, _emptyLayout, ByteSize.Zero);

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _buffers[i] = device.CreateBuffer(new BufferEx.CreateInfo {

                Name = "WeatherState",
                BufferSize = StateSize,
                BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

            });

            _mapped[i] = _buffers[i].Map();
            _mapped[i].AsSpan<WeatherState>()[0] = default;
            frames.WriteStorageBuffer(i, GlobalBindings.Weather, _buffers[i].VkBuffer, StateSize);

        }

        frames.WriteImage(GlobalBindings.WeatherMap, _map.View, _mapSampler, VkImageLayout.General);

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

        state.Wind = new float4(_weather.Wind, _weather.Gustiness);
        state.Fog = new float4(_weather.FogExtinction, _weather.FogHeight, _weather.Humidity, _weather.Wetness);
        state.Lightning = new float4(_weather.LightningPosition, _weather.LightningFlash);

        var region = _weather.RegionCentre;
        var regime = _weather.Regime;

        state.Region = new float4((float)region.X, (float)region.Y, (float)region.Z, (float)_weather.Settings.RegionRadius);
        state.RegionWeather = new float4((float)regime.Cover, (float)regime.Depth, (float)regime.Cumuliform, (float)regime.Cirrus);
        state.RegionExtra = new float4((float)_weather.RegionStrength, (float)(body?.Radius ?? 6.371e6), (float)_weather.ClimateRegion, 0);

        // Two phases of the same drift half a cycle apart, each weighted by a triangle so neither is seen as it restarts.
        var phase = time / FlowCycle;
        var a = Fraction(phase);
        var b = Fraction(phase + 0.5);

        state.Flow = new float4((float)(a * FlowCycle), (float)(b * FlowCycle), (float)(1 - Math.Abs(2 * a - 1)), (float)FlowCycle);

        // Synoptic patterns renew over days, mesoscale ones over hours, cells within the hour.
        state.Evolve = new float4((float)Fraction(time / (9 * 86400.0)), (float)Fraction(time / (30 * 3600.0)), (float)Fraction(time / (4 * 3600.0)), (float)Fraction(time / (20 * 86400.0)));

        state.Slice = new float4(_slice * (MapHeight / Slices), _built ? MapHeight / Slices : MapHeight, 0, 0);

        WriteDrift(ref state, body);

        state.MoonDirection = new float4(_weather.MoonDirection, 0.99999f);
        state.MoonIlluminance = new float4(_weather.MoonIlluminance, 0);

        var cyclones = _weather.Model.Cyclones;

        for (var i = 0; i < WeatherModel.Count; i++) {

            var cyclone = cyclones[i];
            var centre = WeatherModel.Direction(cyclone.Latitude, cyclone.Longitude);

            state.Cyclones[i] = new float4((float)centre.X, (float)centre.Y, (float)centre.Z, (float)cyclone.Radius);
            state.CycloneInfo[i] = new float4((float)cyclone.Strength, Math.Sign(cyclone.Latitude), (float)(cyclone.Seed % 1000), cyclone.Tropical ? 1 : 0);

        }

        _written[frame.FrameIndex] = true;

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _noise.Prepare(cmd, frame.FrameSet);
        _map.Prepare(cmd);

        // Frozen weather (a paused clock) needs no rebuilding once the map is whole.
        var time = _weather.Time;
        var rows = _built ? MapHeight / Slices : MapHeight;

        if (!_built || time != _lastTime) {

            Barriers.ShadersToCompute(cmd);
            _mapKernel.Dispatch(cmd, frame.FrameSet, _mapSet, ComputeKernel.Groups(MapWidth, 8), ComputeKernel.Groups(rows, 8), 1);
            Barriers.ComputeToShaders(cmd);

            _slice = _built ? (_slice + 1) % Slices : 0;
            _built = true;
            _lastTime = time;

        }

        _localKernel.Dispatch(cmd, frame.FrameSet, _emptySet, 1, 1, 1);
        Barriers.ComputeToShaders(cmd);

    }

    // The billows and wisps move with the wind round the camera; offsets wrap at the noise's tile so precision holds for any time.
    private void WriteDrift(ref WeatherState state, Core.Bodies.CelestialBody? body) {

        if (body?.Clouds is not { } clouds) {

            return;

        }

        var wind = _weather.WeatherFrame * new double3(_weather.Wind.X, _weather.Wind.Y, _weather.Wind.Z);

        // Cloud level winds run faster than the surface flow.
        var travel = wind * (_weather.Time * 1.6);
        var shape = -travel / clouds.ShapeScale;
        var detail = -travel / clouds.DetailScale;

        state.ShapeDrift = new float4((float)Fraction(shape.X), (float)Fraction(shape.Y), (float)Fraction(shape.Z), 0);
        state.DetailDrift = new float4((float)Fraction(detail.X), (float)Fraction(detail.Y), (float)Fraction(detail.Z), 0);

    }

    private static double Fraction(double x) => x - Math.Floor(x);

    public void Dispose() {

        _mapKernel.Dispose();
        _localKernel.Dispose();
        _map.Dispose();
        _satellite.Dispose();

        for (var i = 0; i < _buffers.Length; i++) {

            _mapped[i].Dispose();
            _buffers[i].Dispose();

        }

        _device.DestroySampler(_satelliteSampler, null);
        _device.DestroySampler(_mapSampler, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_mapLayout, null);
        _device.DestroyDescriptorSetLayout(_emptyLayout, null);

    }

}
