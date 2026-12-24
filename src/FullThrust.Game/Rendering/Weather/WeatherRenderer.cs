using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Bodies;
using FullThrust.Core.Space;
using FullThrust.Game.Rendering.Clouds;

namespace FullThrust.Game.Rendering.Weather;

// Mirrors Push in Shaders/weather_compose.comp.
[StructLayout(LayoutKind.Sequential)]
public struct ComposePush {

    public float4 State;
    public float4 Sun;
    public int4 Region;

}

// Mirrors Push in Shaders/weather_probe.comp.
[StructLayout(LayoutKind.Sequential)]
public struct ProbePush {

    public float4 State;
    public float4 Sun;

}

// Steps the planet's weather along with the clock, turns it into the maps clouds are drawn from, and works out what it does round the eye.
public sealed class WeatherRenderer : IRenderPass, IFrameUploader, IFrameUniformsWriter {

    private const int MapSize = 512;
    private const int CoverSize = 256;
    private const int GroupSize = 8;

    // The maps are refreshed a strip of rows at a time, all of them once in this many weather seconds or frames.
    private const int StripRows = 64;
    private const int Strips = MapSize / StripRows * CubeTexture.Faces;
    private const double RefreshSeconds = 60;
    private const int MostStrips = 12;

    // Under the fastest warp the weather falls behind the clock and catches up afterwards.
    private const int MostSteps = 3;
    private const double RestartLag = 20 * 86400;

    // Nothing but the tops of the greatest storms passes this high.
    private const double Ceiling = 19500;
    private const double CommonBase = 1500;

    private const float Fraying = 24000;

    private sealed class Planet(WeatherSimulation simulation, VkDescriptorSet compose, VkDescriptorSet probe) {

        public WeatherSimulation Simulation { get; } = simulation;

        public VkDescriptorSet Compose { get; } = compose;
        public VkDescriptorSet Probe { get; } = probe;

        public bool Started { get; set; }

    }

    private readonly DeviceEx _device;
    private readonly GpuUploader _uploader;
    private readonly FrameResources _frames;
    private readonly CelestialSystem _system;
    private readonly WeatherSystem _weather;
    private readonly CloudNoise _noise;

    private readonly Dictionary<CelestialBody, Planet> _planets = [];
    private Planet? _planet;

    private readonly CubeTexture _weatherMap;
    private readonly CubeTexture _stormMap;
    private readonly RenderTexture _skyCover;

    private readonly VkSampler _sampler;
    private readonly VkDescriptorSetLayout _composeLayout;
    private readonly VkDescriptorSetLayout _probeLayout;
    private readonly VkDescriptorSetLayout _coverLayout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _coverSet;

    private readonly ComputeKernel _compose;
    private readonly ComputeKernel _probe;
    private readonly ComputeKernel _cover;

    private readonly BufferEx[] _states = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _stateMemory = new MappedMemory[Renderer.FramesInFlight];
    private readonly BufferEx[] _storms = new BufferEx[Renderer.FramesInFlight];
    private readonly MappedMemory[] _stormMemory = new MappedMemory[Renderer.FramesInFlight];

    // Weather time of the storms each frame copied, or NaN when it holds nothing yet.
    private readonly double[] _stormTimes = new double[Renderer.FramesInFlight];

    private int _strip;
    private bool _composed;
    private double3 _camera;

    public WeatherRenderer(GpuUploader uploader, ShaderLibrary shaders, FrameResources frames, CloudNoise noise, WeatherSystem weather, CelestialSystem system) {

        var device = uploader.Device;

        _device = device;
        _uploader = uploader;
        _frames = frames;
        _system = system;
        _weather = weather;
        _noise = noise;

        _weatherMap = new CubeTexture(device, "WeatherMap", VkFormat.R16G16B16A16SFloat, MapSize);
        _stormMap = new CubeTexture(device, "StormMap", VkFormat.R16G16B16A16SFloat, MapSize);
        _skyCover = new RenderTexture(device, "SkyCover", VkFormat.R16G16B16A16SFloat, CoverSize * 2, CoverSize);

        _sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,

            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        var bodies = system.Bodies.ToArray().Where(b => b.HasWeather).ToArray();
        var sets = bodies.Length * 2 + 1;

        _composeLayout = Descriptors.CreateLayout(device, [
            Descriptors.Binding(0, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Pair(1), Pair(2), Pair(3), Pair(4),
            Descriptors.Binding(5, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(6, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),
        ]);

        _probeLayout = Descriptors.CreateLayout(device, [Pair(0), Pair(1), Pair(2), Pair(3)]);
        _coverLayout = Descriptors.CreateLayout(device, [Descriptors.Binding(0, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit)]);

        _pool = Descriptors.CreatePool(device, sets, [
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 17 * sets },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 2 * sets },
        ]);

        _coverSet = Descriptors.Allocate(device, _pool, _coverLayout);
        Descriptors.WriteStorageImage(device, _coverSet, 0, _skyCover.View);

        _compose = new ComputeKernel(device, shaders, "weather_compose.comp", _composeLayout, ByteSize.Of<ComposePush>());
        _probe = new ComputeKernel(device, shaders, "weather_probe.comp", frames.SetLayout, _probeLayout, ByteSize.Of<ProbePush>());
        _cover = new ComputeKernel(device, shaders, "sky_cover.comp", frames.SetLayout, _coverLayout, ByteSize.Zero);

        foreach (var body in bodies) {

            _planets[body] = CreatePlanet(shaders, new WeatherSimulation(uploader, shaders, body, system.Sun, weather.Seed, weather.Offset));

        }

        for (var i = 0; i < Renderer.FramesInFlight; i++) {

            _states[i] = HostBuffer("WeatherState", ByteSize.Of<WeatherState>(), VkBufferUsageFlags.StorageBufferBit);
            _stateMemory[i] = _states[i].Map();
            _stateMemory[i].AsSpan<WeatherState>()[0] = default;

            _storms[i] = HostBuffer("StormReadback", WeatherSimulation.StormBytes, VkBufferUsageFlags.TransferDstBit);
            _stormMemory[i] = _storms[i].Map();
            _stormTimes[i] = double.NaN;

            frames.WriteStorageBuffer(i, GlobalBindings.Weather, _states[i].VkBuffer, ByteSize.Of<WeatherState>());

        }

        frames.WriteImage(GlobalBindings.CloudNoise, noise.View, noise.Sampler, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.WeatherMap, _weatherMap.View, _sampler, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.StormMap, _stormMap.View, _sampler, VkImageLayout.General);
        frames.WriteImage(GlobalBindings.SkyCover, _skyCover.View, _sampler, VkImageLayout.General);

        // Shaders read some climate even in a system without weather.
        frames.WriteImage(GlobalBindings.SurfaceClimate, bodies.Length > 0 ? _planets[bodies[0]].Simulation.Climate.View : _weatherMap.View, _sampler, VkImageLayout.General);

    }

    public string Name => "Weather";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    public void Update(double3 camera) => _camera = camera;

    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        if (!enabled || _weather.Body is not { } body) {

            uniforms.CloudShell = default;

            return;

        }

        var toBody = doubleQuat.Conjugate(_weather.Turn);

        uniforms.CloudShell = new float4(_weather.ToLocal(default), (float)(body.Radius + CommonBase));
        uniforms.CloudWeather = new float4((float)(body.Radius + Ceiling), 0, (float)body.Radius, (float)_weather.Elapsed);
        uniforms.CloudRotation = Quaternion(toBody);
        uniforms.CloudDomain = Quaternion(_weather.CloudDrift * toBody);
        uniforms.CloudDrift = _weather.CloudEvolution();
        uniforms.CloudMotion = new float4(_weather.CloudMotion, 0);

        for (var i = 0; i < WeatherSimulation.StormCount; i++) {

            var (centre, intensity) = _weather.StormAt(i);

            uniforms.Cyclones[2 * i] = new float4(SpaceMath.ToFloat(centre), (float)intensity);
            uniforms.Cyclones[2 * i + 1] = _weather.Storms[i].Shape;

        }

        FillGroundMap(ref uniforms, body.Radius);

    }

    public void Upload(in FrameContext frame) {

        ref var state = ref _stateMemory[frame.FrameIndex].AsSpan<WeatherState>()[0];

        Activate(_weather.Body);

        if (!double.IsNaN(_stormTimes[frame.FrameIndex])) {

            _weather.Probe = state.Probe;
            _weather.StormTime = _stormTimes[frame.FrameIndex];
            _stormMemory[frame.FrameIndex].AsSpan<TropicalStorm>()[..WeatherSimulation.StormCount].CopyTo(_weather.Storms);

        }

        _weather.Fill(ref state);

    }

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        _noise.Prepare(cmd);
        _weatherMap.Prepare(cmd);
        _stormMap.Prepare(cmd);
        _skyCover.Prepare(cmd);

        if (_planet is not { } planet) {

            return;

        }

        var simulation = planet.Simulation;

        Barriers.ShadersToCompute(cmd);

        for (var i = 0; i < MostSteps && simulation.Time < _weather.Time; i++) {

            simulation.Step(cmd);

        }

        var share = (float)Math.Clamp((_weather.Time - simulation.Time) / WeatherSimulation.StepSeconds + 1, 0, 1);
        var sun = simulation.SunAt(_weather.Time);
        var sunVector = new float4(SpaceMath.ToFloat(sun), 0);

        Compose(cmd, planet, share, sunVector);

        _probe.Dispatch(cmd, frame.FrameSet, planet.Probe, new ProbePush { State = new float4(share, 1 - simulation.Current, 0, 0), Sun = sunVector }, 1, 1, 1);
        _cover.Dispatch(cmd, frame.FrameSet, _coverSet, ComputeKernel.Groups(CoverSize, GroupSize), ComputeKernel.Groups(CoverSize, GroupSize), 1);
        Barriers.ComputeToShaders(cmd);

        CopyStorms(cmd, frame.FrameIndex, simulation);

    }

    private void Compose(CommandBuffer cmd, Planet planet, float share, float4 sun) {

        var due = (int)Math.Ceiling(Math.Abs(_weather.Elapsed) / RefreshSeconds * Strips);
        var count = _composed ? Math.Clamp(due, 1, MostStrips) : Strips;
        var stripsPerFace = MapSize / StripRows;

        for (var i = 0; i < count; i++) {

            var push = new ComposePush {

                State = new float4((float)planet.Simulation.Body.Radius, share, 1 - planet.Simulation.Current, Fraying),
                Sun = sun,
                Region = new int4(_strip / stripsPerFace, _strip % stripsPerFace * StripRows, 0, 0),

            };

            _compose.Dispatch(cmd, default, planet.Compose, push, MapSize / GroupSize, StripRows / GroupSize, 1);
            _strip = (_strip + 1) % Strips;

        }

        _composed = true;

        Barriers.ComputeToShaders(cmd);

    }

    private void CopyStorms(CommandBuffer cmd, int index, WeatherSimulation simulation) {

        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit | VkPipelineStageFlags.HostBit, VkDependencyFlags.None, [
            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.TransferReadBit | VkAccessFlags.HostReadBit },
        ], [], []);

        cmd.CopyBuffer(simulation.Storms, _storms[index].VkBuffer, [new VkBufferCopy { Size = WeatherSimulation.StormBytes }]);

        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.HostBit, VkDependencyFlags.None, [
            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.HostReadBit },
        ], [], []);

        _stormTimes[index] = simulation.Time;

    }

    // Brings a body's weather up to the clock. Its first run, and one back in time, replay the days before.
    private void Activate(CelestialBody? body) {

        var planet = body is null ? null : _planets[body];

        if (planet != _planet && planet is not null && _planet is not null) {

            _device.WaitIdle();
            _frames.WriteImage(GlobalBindings.SurfaceClimate, planet.Simulation.Climate.View, _sampler, VkImageLayout.General);

        }

        var moved = planet != _planet;

        _planet = planet;

        if (planet is null) {

            return;

        }

        var lag = _weather.Time - planet.Simulation.Time;
        var restart = !planet.Started || lag < -2 * WeatherSimulation.StepSeconds || lag > RestartLag && _weather.Elapsed < 60;

        if (restart) {

            _device.WaitIdle();
            planet.Simulation.Restart(_uploader, _weather.Time);
            planet.Started = true;

        }

        if (moved || restart) {

            _composed = false;
            Array.Fill(_stormTimes, double.NaN);

        }

    }

    // Mirrors ground_map.glsl.
    private void FillGroundMap(ref FrameUniforms uniforms, double radius) {

        const double Steady = 2000;

        // Past the horizon by as far as low sunlight crosses the clouds before it reaches the ground.
        const double Beyond = 600_000;

        var eye = _camera - _weather.Centre;
        var distance = eye.Length();
        var up = eye / distance;
        var east = double3.Normalize(double3.Cross(Math.Abs(up.Y) < 0.99 ? double3.UnitY : double3.UnitX, up));
        var spacing = Math.Max(Steady, 0.5 * (distance - radius));
        var below = Math.Min(radius / distance, 1);
        var reach = Math.Min(radius * Math.Sqrt(1 - below * below) + Beyond, radius);

        uniforms.GroundMapUp = new float4(SpaceMath.ToFloat(up), (float)spacing);
        uniforms.GroundMapEast = new float4(SpaceMath.ToFloat(east), (float)Math.Log(1 + reach / spacing));
        uniforms.GroundMapNorth = new float4(SpaceMath.ToFloat(double3.Cross(up, east)), 0);

    }

    private Planet CreatePlanet(ShaderLibrary shaders, WeatherSimulation simulation) {

        var compose = Descriptors.Allocate(_device, _pool, _composeLayout);
        var probe = Descriptors.Allocate(_device, _pool, _probeLayout);

        Descriptors.WriteImage(_device, compose, 0, simulation.Climate.View, simulation.Sampler, VkImageLayout.General);

        ReadOnlySpan<Func<int, CubeTexture>> fields = [simulation.Lower, simulation.Upper, simulation.Mass, simulation.Moisture];

        for (var i = 0; i < fields.Length; i++) {

            for (var state = 0; state < 2; state++) {

                Descriptors.WriteImage(_device, compose, i + 1, fields[i](state).View, simulation.Sampler, VkImageLayout.General, state);
                Descriptors.WriteImage(_device, probe, i, fields[i](state).View, simulation.Sampler, VkImageLayout.General, state);

            }

        }

        Descriptors.WriteStorageImage(_device, compose, 5, _weatherMap.Layers);
        Descriptors.WriteStorageImage(_device, compose, 6, _stormMap.Layers);

        return new Planet(simulation, compose, probe);

    }

    private static VkDescriptorSetLayoutBinding Pair(int binding) => Descriptors.Binding(binding, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit, 2);

    private static float4 Quaternion(doubleQuat q) => new((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);

    private BufferEx HostBuffer(string name, ByteSize size, VkBufferUsageFlags usage) => _device.CreateBuffer(new BufferEx.CreateInfo {

        Name = name,
        BufferSize = size,
        BufferUsage = usage,
        AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

    });

    public void Dispose() {

        _compose.Dispose();
        _probe.Dispose();
        _cover.Dispose();

        foreach (var planet in _planets.Values) {

            planet.Simulation.Dispose();

        }

        _weatherMap.Dispose();
        _stormMap.Dispose();
        _skyCover.Dispose();
        _noise.Dispose();

        for (var i = 0; i < _states.Length; i++) {

            _stateMemory[i].Dispose();
            _states[i].Dispose();
            _stormMemory[i].Dispose();
            _storms[i].Dispose();

        }

        _device.DestroySampler(_sampler, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_composeLayout, null);
        _device.DestroyDescriptorSetLayout(_probeLayout, null);
        _device.DestroyDescriptorSetLayout(_coverLayout, null);

    }

}
