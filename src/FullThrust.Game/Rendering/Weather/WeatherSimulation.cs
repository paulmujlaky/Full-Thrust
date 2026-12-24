using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Terrain;

namespace FullThrust.Game.Rendering.Weather;

// Mirrors Push in Shaders/weather_sim.glsl.
[StructLayout(LayoutKind.Sequential)]
public struct SimulationPush {

    public float4 Planet;
    public float4 Sun;
    public float4 Clock;

}

// Mirrors TropicalStorm in Shaders/weather_sphere.glsl.
[StructLayout(LayoutKind.Sequential)]
public struct TropicalStorm {

    public float4 Centre;
    public float4 Motion;
    public float4 Shape;

}

// The planet's weather, stepped on the GPU: jets, fronts, trade winds, rain and hurricanes emerge from sunlight, spin and the ground below.
public sealed class WeatherSimulation : IDisposable {

    public const int StormCount = 6;

    public const double StepSeconds = 600;

    private const int AirSize = 192;
    private const int MoistureSize = 512;
    private const int ClimateSize = 256;

    private const int WaveSteps = 6;
    private const int GroupSize = 8;

    // Every start replays the weather from the beginning of its stretch, so a date always has the same weather.
    private const double EpochDays = 5;
    private const double SpinUpDays = 13;

    private const int StepsPerSubmit = 48;

    // Patterns in the clouds: two for the lower ones and two for the ice above, each pair taking turns. A pattern lasts so many steps from one renewal to the next.
    public const int PatternCount = 4;

    private const int PatternSteps = 144;

    private const double Day = 86400;

    private readonly DeviceEx _device;
    private readonly CelestialBody _body;
    private readonly Sun _sun;
    private readonly int _seed;

    // Seconds weather time runs ahead of the clock the planet and sun turn by.
    private readonly double _offset;

    private readonly CubeTexture _climate;
    private readonly CubeTexture[] _lower = new CubeTexture[2];
    private readonly CubeTexture[] _upper = new CubeTexture[2];
    private readonly CubeTexture[] _mass = new CubeTexture[2];
    private readonly CubeTexture[] _moisture = new CubeTexture[2];
    private readonly CubeTexture[] _patterns = new CubeTexture[2 * PatternCount];

    private readonly BufferEx _storms;

    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkDescriptorPool _pool;

    // From state k into the other, and within state k itself.
    private readonly VkDescriptorSet[] _stepSets = new VkDescriptorSet[2];
    private readonly VkDescriptorSet[] _waveSets = new VkDescriptorSet[2];

    private readonly ComputeKernel _seedKernel;
    private readonly ComputeKernel _force;
    private readonly ComputeKernel _push;
    private readonly ComputeKernel _spread;
    private readonly ComputeKernel _rain;
    private readonly ComputeKernel _drift;
    private readonly ComputeKernel _stormKernel;

    private double _epoch;
    private long _steps;

    public WeatherSimulation(GpuUploader uploader, ShaderLibrary shaders, CelestialBody body, Sun sun, int seed, double offset = 0) {

        var device = uploader.Device;

        _device = device;
        _body = body;
        _sun = sun;
        _seed = seed;
        _offset = offset;

        Sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,

            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,

        }, null);

        _climate = new CubeTexture(device, "SurfaceClimate", VkFormat.R16G16B16A16SFloat, ClimateSize);

        for (var i = 0; i < 2; i++) {

            _lower[i] = new CubeTexture(device, $"LowerWind{i}", VkFormat.R32G32B32A32SFloat, AirSize);
            _upper[i] = new CubeTexture(device, $"UpperWind{i}", VkFormat.R32G32B32A32SFloat, AirSize);
            _mass[i] = new CubeTexture(device, $"LayerMass{i}", VkFormat.R32G32B32A32SFloat, AirSize);
            _moisture[i] = new CubeTexture(device, $"Moisture{i}", VkFormat.R16G16B16A16SFloat, MoistureSize);

        }

        for (var i = 0; i < _patterns.Length; i++) {

            _patterns[i] = new CubeTexture(device, $"CloudPattern{i}", VkFormat.R16G16B16A16SFloat, AirSize);

        }

        _storms = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "TropicalStorms",
            BufferSize = StormBytes,
            BufferUsage = VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferSrcBit | VkBufferUsageFlags.TransferDstBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        Span<VkDescriptorSetLayoutBinding> bindings = stackalloc VkDescriptorSetLayoutBinding[12];

        for (var i = 0; i < 10; i++) {

            bindings[i] = Descriptors.Binding(i, i < 5 ? VkDescriptorType.CombinedImageSampler : i < 9 ? VkDescriptorType.StorageImage : VkDescriptorType.StorageBuffer, VkShaderStageFlags.ComputeBit);

        }

        bindings[10] = Descriptors.Binding(10, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit, PatternCount);
        bindings[11] = Descriptors.Binding(11, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit, PatternCount);

        _setLayout = Descriptors.CreateLayout(device, bindings);
        _pool = Descriptors.CreatePool(device, 4, [
            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 4 * (5 + PatternCount) },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 4 * (4 + PatternCount) },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 4 },
        ]);

        for (var k = 0; k < 2; k++) {

            _stepSets[k] = CreateSet(k, 1 - k);
            _waveSets[k] = CreateSet(k, k);

        }

        _seedKernel = Kernel(shaders, "weather_seed.comp");
        _force = Kernel(shaders, "weather_force.comp");
        _push = Kernel(shaders, "weather_push.comp");
        _spread = Kernel(shaders, "weather_spread.comp");
        _rain = Kernel(shaders, "weather_rain.comp");
        _drift = Kernel(shaders, "weather_drift.comp");
        _stormKernel = Kernel(shaders, "weather_storms.comp");

        UploadClimate(uploader);

    }

    public static ByteSize StormBytes => ByteSize.Of<TropicalStorm>(StormCount);

    public CelestialBody Body => _body;

    public VkSampler Sampler { get; }

    // Which of the two states is the newest; the other is a step older.
    public int Current { get; private set; }

    // Weather time of the newest state.
    public double Time => _epoch + _steps * StepSeconds;

    public CubeTexture Climate => _climate;
    public CubeTexture Lower(int state) => _lower[state];
    public CubeTexture Upper(int state) => _upper[state];
    public CubeTexture Mass(int state) => _mass[state];
    public CubeTexture Moisture(int state) => _moisture[state];
    public CubeTexture Pattern(int state, int index) => _patterns[state * PatternCount + index];

    public VkBuffer Storms => _storms.VkBuffer;

    // Starts afresh and runs up to a time, waiting for the GPU between stretches.
    public void Restart(GpuUploader uploader, double time) {

        var stretch = Math.Floor(time / (EpochDays * Day)) * EpochDays * Day;

        _epoch = stretch - SpinUpDays * Day;
        _steps = 0;
        Current = 0;

        var cmd = uploader.Commands;

        foreach (var texture in (ReadOnlySpan<CubeTexture>)[.. _lower, .. _upper, .. _mass, .. _moisture, .. _patterns]) {

            texture.Prepare(cmd);

        }

        cmd.FillBuffer(_storms.VkBuffer, default, new ByteSize64(StormBytes.Bytes), 0);
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [
            new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit },
        ], [], []);

        Run(cmd, _seedKernel, _waveSets[0], MoistureSize);
        Barriers.ComputeToShaders(cmd);

        // One step past the time, so there is always a state on either side of it to blend.
        while (Time < time) {

            for (var i = 0; i < StepsPerSubmit && Time < time; i++) {

                // Patterns remember nothing from before they were last renewed.
                Step(uploader.Commands, Time > time - (PatternSteps + 2) * StepSeconds);

            }

            uploader.Flush();

        }

        uploader.Flush();

    }

    // How many steps bring it past a time, and which state is then the newest.
    public int StepsTo(double time, int most) => (int)Math.Clamp(Math.Ceiling((time - Time) / StepSeconds), 0, most);

    // How the patterns stand after some more steps at a time before the last of them: x the share of the second state in what lies between the two, yz how much of each of a pair shows, so that together they vary as much as one alone, w the age of the first as a share of its life.
    public float4 Patterns(double time, int steps) {

        var share = Math.Clamp((time - Time) / StepSeconds - steps + 1, 0, 1);
        var age = (_steps + steps - 1 + share) % PatternSteps / PatternSteps;
        var first = Shown(age);
        var second = Shown((age + 0.5) % 1);
        var both = Math.Sqrt(first * first + second * second);

        return new float4((float)((Current + steps) % 2 == 1 ? share : 1 - share), (float)(first / both), (float)(second / both), (float)age);

        // None of it for the step in which it is renewed.
        static double Shown(double age) => Math.Max(1 - Math.Abs(2 * age - 1) - 2.0 / PatternSteps, 0);

    }

    public void Step(CommandBuffer cmd, bool drawn = true) {

        Run(cmd, _force, _stepSets[Current], AirSize);
        Run(cmd, _rain, _stepSets[Current], MoistureSize);

        if (drawn) {

            Run(cmd, _drift, _stepSets[Current], AirSize);

        }

        Barriers.ComputeToShaders(cmd);

        Current = 1 - Current;

        for (var i = 0; i < WaveSteps; i++) {

            Run(cmd, _push, _waveSets[Current], AirSize);
            Barriers.ComputeToShaders(cmd);

            Run(cmd, _spread, _waveSets[Current], AirSize);
            Barriers.ComputeToShaders(cmd);

        }

        _stormKernel.Dispatch(cmd, default, _waveSets[Current], Settings(), 1, 1, 1);
        Barriers.ComputeToShaders(cmd);

        _steps++;

    }

    // Direction of the sun seen from the turning body.
    public double3 SunAt(double time) => doubleQuat.Conjugate(_body.RotationAt(time - _offset)) * double3.Normalize(_sun.DirectionAt(time - _offset));

    private SimulationPush Settings() {

        var sun = SunAt(Time);
        var spin = _body.RotationPeriod > 0 ? Math.Tau / _body.RotationPeriod : 0;

        return new SimulationPush {

            Planet = new float4((float)_body.Radius, (float)spin, (float)StepSeconds, (float)(StepSeconds / WaveSteps)),
            Sun = new float4((float)sun.X, (float)sun.Y, (float)sun.Z, (float)sun.Y),
            Clock = new float4((float)(_steps * StepSeconds / Day), _seed + (float)(Math.Floor(_epoch / (EpochDays * Day)) % 1000), _steps, 0),

        };

    }

    private void Run(CommandBuffer cmd, ComputeKernel kernel, VkDescriptorSet set, int size) {

        var groups = ComputeKernel.Groups(size, GroupSize);

        kernel.Dispatch(cmd, default, set, Settings(), groups, groups, CubeTexture.Faces);

    }

    private ComputeKernel Kernel(ShaderLibrary shaders, string shader) => new(_device, shaders, shader, _setLayout, ByteSize.Of<SimulationPush>());

    private VkDescriptorSet CreateSet(int source, int target) {

        var set = Descriptors.Allocate(_device, _pool, _setLayout);

        ReadOnlySpan<CubeTexture> sampled = [_climate, _lower[source], _upper[source], _mass[source], _moisture[source]];

        for (var i = 0; i < sampled.Length; i++) {

            Descriptors.WriteImage(_device, set, i, sampled[i].View, Sampler, VkImageLayout.General);

        }

        Descriptors.WriteStorageImage(_device, set, 5, _lower[target].Layers);
        Descriptors.WriteStorageImage(_device, set, 6, _upper[target].Layers);
        Descriptors.WriteStorageImage(_device, set, 7, _mass[target].Layers);
        Descriptors.WriteStorageImage(_device, set, 8, _moisture[target].Layers);
        Descriptors.WriteStorageBuffer(_device, set, 9, _storms.VkBuffer, StormBytes);

        for (var i = 0; i < PatternCount; i++) {

            Descriptors.WriteImage(_device, set, 10, Pattern(source, i).View, Sampler, VkImageLayout.General, i);
            Descriptors.WriteStorageImage(_device, set, 11, Pattern(target, i).Layers, i);

        }

        return set;

    }

    private void UploadClimate(GpuUploader uploader) {

        var baked = _body.Terrain is PlanetTerrain terrain
            ? SurfaceClimate.Bake(terrain, _body.Radius, ClimateSize)
            : BareClimate();

        var texels = new Half[baked.Length];

        for (var i = 0; i < baked.Length; i++) {

            texels[i] = (Half)baked[i];

        }

        var staging = uploader.Stage<Half>(texels);

        _climate.Upload(uploader.Commands, staging.VkBuffer);

        uploader.Flush();

    }

    // A body whose ground is not modelled: flat, dry and as warm as its latitude.
    private static float[] BareClimate() {

        var texels = new float[CubeTexture.Faces * ClimateSize * ClimateSize * SurfaceClimate.Channels];

        for (var i = 0; i < texels.Length; i += SurfaceClimate.Channels) {

            var texel = i / SurfaceClimate.Channels;
            var row = texel / ClimateSize;
            var direction = SurfaceClimate.Direction(row / ClimateSize, (texel % ClimateSize + 0.5) * 2 / ClimateSize - 1, (row % ClimateSize + 0.5) * 2 / ClimateSize - 1);

            texels[i + 1] = 1;
            texels[i + 2] = (float)FullThrust.Core.Terrain.Climate.SeaLevelTemperature(direction);
            texels[i + 3] = 0.3f;

        }

        return texels;

    }

    public void Dispose() {

        _seedKernel.Dispose();
        _force.Dispose();
        _push.Dispose();
        _spread.Dispose();
        _rain.Dispose();
        _drift.Dispose();
        _stormKernel.Dispose();

        foreach (var texture in (ReadOnlySpan<CubeTexture>)[.. _lower, .. _upper, .. _mass, .. _moisture, .. _patterns]) {

            texture.Dispose();

        }

        _climate.Dispose();
        _storms.Dispose();

        _device.DestroySampler(Sampler, null);
        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_setLayout, null);

    }

}
