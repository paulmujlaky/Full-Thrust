using System.Diagnostics;
using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Logging;
using Brutal.Numerics;
using FullThrust.Assets;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Diagnostics;
using FullThrust.Core.Ecs;
using FullThrust.Core.Effects;
using FullThrust.Core.Orbits;
using FullThrust.Core.Rendering;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Game.Controls;
using FullThrust.Game.Debug;
using FullThrust.Game.Flight;
using FullThrust.Game.Flight.Effects;
using FullThrust.Game.Flight.Exhaust;
using FullThrust.Game.Platform;
using FullThrust.Game.Scatter;
using FullThrust.Game.Rendering;
using FullThrust.Game.Rendering.Effects;
using FullThrust.Game.Rendering.Exhaust;
using FullThrust.Game.Rendering.Lighting;
using FullThrust.Game.Rendering.Ocean;
using FullThrust.Game.Rendering.Volumetrics;
using FullThrust.Game.Rendering.Weather;
using FullThrust.Game.Scene;
using FullThrust.Game.Terrain;

namespace FullThrust.Game;

public sealed class GameOptions {

    public int2 WindowSize = new(1600, 900);

    public bool Validation = true;

    public bool VSync = true;

    public bool Overlay = true;
    public bool Scatter = true;

    public string SystemFile = Path.Combine("data", "celestial", "earth-moon.json");

    public string ModelsDirectory = Path.Combine("data", "models");

    public string VehiclesDirectory = Path.Combine("data", "vehicles");

    // Id of the vehicle standing on the pad at start; "none" leaves the pad empty.
    public string Vehicle = "starship-v3";

    // Scripted runs: seconds after the start at which each step of the vehicle's sequence fires, at full throttle.
    public double[] StageTimes = [];

    // Scripted runs: deploy groups switched over at the start, e.g. legs and fins, to capture them deployed.
    public string[] Deploy = [];

    // Metres up the vessel's axis from its centre of mass that the vessel camera looks at.
    public double CameraLift;

    // Camera target index: bodies in system order, then the free camera; -1 picks the free camera.
    public int Focus = -1;

    public double CameraDistance;

    public double CameraPitch = double.NaN;

    public double CameraYaw = double.NaN;

    // NaN keeps the default daylight exposure.
    public double Ev100 = double.NaN;

    // "azimuth,elevation" in degrees relative to the local horizon.
    public string? Sun;

    // The same for the brightest moon; its phase follows from where it stands against the sun.
    public string? Moon;

    // low, medium or high: the cost of reflections, soft and contact shadows and lamp beams.
    public string? LightingQuality;

    // low, medium or high: how fine the sea's mesh is and whether it refracts the floor.
    public string? WaterQuality;

    // low, medium or high: the default for every quality flag not given, and for the render scale. High is the full look; medium renders at two thirds scale and trades a little detail for about half the GPU time.
    public const string DefaultQuality = "medium";

    // Share of the window's width and height the scene renders at before temporal anti-aliasing upscales it.
    public float RenderScale = 1.0f;

    public static float RenderScaleFor(string quality) => quality.ToLowerInvariant() switch {

        "high" => 1.0f,
        "low" => 0.5f,
        _ => 0.67f,

    };

    // low, medium or high: steps through the cloud layer, whether each pixel is marched every frame or every fourth, and the cloud shadow map's resolution.
    public string? CloudQuality;

    // low, medium or high: how far vegetation keeps its finer mesh levels and how far small plants cast shadows.
    public string? ScatterQuality;

    // low, medium or high: raymarch step counts for exhaust plumes and resolution of the volumetric launch smoke.
    public string? PlumeQuality;

    // Optional effect id override (e.g. kerolox-gas-generator) and atmospheric thinning override (0..1) for scripted testing.
    public string? PlumeEffectOverride;

    public double PlumeThinningOverride = double.NaN;

    // "latitude,longitude,altitude" pins the camera above that place; --camera-yaw and --camera-pitch aim it.
    public string? CameraSite;

    // Metres per second the site camera travels along its yaw, holding its height above the ground.
    public double CameraSpeed;

    // Each second the site camera multiplies its height by this and turns by these degrees, as the orbit camera also does in a scripted run, which counts seconds in captured frames.
    public double CameraClimb = 1;
    public double CameraTurn;

    // Frames each scripted camera pose is held, the last of them captured: above 1 gives settled reference frames for a moving run of the same poses.
    public int CameraHold = 1;

    // Frames rendered before a scripted run starts, in place of the timed warm-up, so runs repeat exactly.
    public int WarmupFrames;

    // Scales storms as the weather panel's slider does, for scripted runs.
    public float StormIntensity = 1.0f;

    // Replaces the shaded scene with a debug view for captures: "ao", "cascades" or "levels".
    public string? DebugView;

    // Render passes switched off by name at start, for isolating what a pass contributes.
    public string[] DisabledPasses = [];

    // Turns temporal anti-aliasing off, for before-and-after captures.
    public bool NoTaa;

    // Preset, seed and hour of the weather, so captures are reproducible.
    public WeatherSettings Weather = new();

    public double TimeScale = 1;

    // Universal time in seconds the game starts at.
    public double StartTime;

    public string CaptureDirectory = "captures";

    // Non-zero runs a scripted smoke test: warm up, measure this many frames, log a summary and exit.
    public int SmokeFrames;
    public double CaptureFrameSeconds;
    public bool CaptureLast;

    public double SmokeWarpRate = 1;

    public int CaptureEvery;

    // Consecutive frames captured at the end of the run, for spotting flicker between them.
    public int CaptureTail;

}

public sealed class GameApp : IDisposable {

    private static readonly LogCategory Log = LogCategory.Make("Game");

    private const double SmokeWarmupSeconds = 3.0;

    // Covers the bodies and whatever is placed on them without growing ECS storage mid-run.
    private const int ReservedEntities = 1024;

    // Metres the orbit camera keeps above the ground.
    private const double CameraClearance = 2.0;

    // Radius that covers any one moving part of a launch pad.
    private const float PadPartReach = 40;

    private readonly GameOptions _options;

    private readonly GlfwWindow _window;
    private readonly InputState _input;

    private readonly VulkanContext _vulkan;
    private readonly Renderer _renderer;
    private readonly SceneLighting _lighting = new();
    private readonly DebugUi _debugUi;
    private readonly GpuUploader _uploader;
    private ModelLibrary? _modelLibrary;
    private TerrainRenderer? _terrain;
    private MeshPass? _meshPass;
    private ScatterRenderer? _scatter;
    private AmbientOcclusion? _occlusion;
    private BackgroundPass? _background;
    private AtmosphereRenderer? _atmosphere;
    private VolumetricRenderer? _volumetrics;
    private CloudSource? _clouds;
    private WeatherSystem? _weather;
    private ExhaustSystem? _exhaust;
    private PuffSystem? _puffs;
    private PlumeRenderer? _plumeRenderer;
    private ExposureController? _exposure;
    private BloomPass? _bloom;
    private TemporalAntiAliasing? _antiAliasing;
    private PostEffects? _postEffects;

    private readonly World _world = new();
    private readonly SystemScheduler _systems = new();
    private readonly TimeWarpController _warp = new();
    private readonly SimulationClock _clock;
    private readonly FloatingOrigin _origin = new();

    private readonly CelestialSystem _bodies;
    private readonly ModelCatalog _models = new();

    private readonly BodyScene _scene;
    private readonly CameraController _camera;
    private readonly FlightController _flight;

    private int _vesselTarget;
    private int _scriptedStage;

    private readonly DebugLines _lines;
    private readonly OrbitDebugDraw _orbitDraw;

    private readonly FrameStats _stats = new();
    private readonly FrameProfile _profile = new();

    private bool _profileAfterCapture;

    // Latitude and longitude in degrees and metres above the ground, from --camera-site.
    private readonly double3? _site;

    private readonly SiteScene _sites;

    private double _scriptSeconds = double.NaN;

    public GameApp(GameOptions options) {

        _options = options;

        if (options.CameraSite?.Split(',') is [var latitude, var longitude, var height]) {

            _site = new double3(double.Parse(latitude, CultureInfo.InvariantCulture), double.Parse(longitude, CultureInfo.InvariantCulture), double.Parse(height, CultureInfo.InvariantCulture));

        }

        _clock = new SimulationClock(_warp, options.StartTime) { TimeScale = options.TimeScale };
        _world.Reserve(ReservedEntities);

        var system = CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, options.SystemFile)));

        _bodies = CelestialSystemLoader.Build(system, new KeplerPropagator());

        if (!Glfw.Init()) {

            throw new InvalidOperationException("Failed to initialise GLFW.");

        }

        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
        Glfw.WindowHint(GlfwWindowHint.Resizable, Glfw.Constants.GLFW_TRUE);

        // Scripted runs render to a hidden window so captures never take over the desktop.
        if (options.SmokeFrames > 0) {

            Glfw.WindowHint(GlfwWindowHint.Visible, Glfw.Constants.GLFW_FALSE);
            Glfw.WindowHint(GlfwWindowHint.FocusOnShow, Glfw.Constants.GLFW_FALSE);

        }

        _window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = "Full Thrust", Size = options.WindowSize });
        _input = new InputState(_window);

        _vulkan = new VulkanContext(_window, options.Validation);

        if (options.Sun?.Split(',') is [var azimuth, var elevation]) {

            _lighting.SunAzimuthElevation = new float2(float.Parse(azimuth, CultureInfo.InvariantCulture), float.Parse(elevation, CultureInfo.InvariantCulture));

        }

        if (options.Moon?.Split(',') is [var moonAzimuth, var moonElevation]) {

            _lighting.MoonAzimuthElevation = new float2(float.Parse(moonAzimuth, CultureInfo.InvariantCulture), float.Parse(moonElevation, CultureInfo.InvariantCulture));

        }

        if (!double.IsNaN(options.Ev100)) {

            _lighting.Ev100 = (float)options.Ev100;

        }

        VulkanContext.SetRenderScale(options.RenderScale);
        _renderer = new Renderer(_vulkan, _window.FramebufferSize, options.VSync, _lighting, options.RenderScale, options.RenderScale < 1 && !options.NoTaa);
        _debugUi = new DebugUi(_window, _vulkan, _renderer.Swapchain) { Visible = options.Overlay };
        _uploader = new GpuUploader(_vulkan);

        _scene = new BodyScene(_bodies);
        _scene.Populate(_world, _clock.UniversalTime);

        _flight = new FlightController(_world, _bodies, _models, Path.Combine(AppContext.BaseDirectory, options.VehiclesDirectory));
        _sites = new SiteScene(_bodies);

        foreach (var model in _sites.Populate(_world, _models, _flight.Simulation.Pads, Path.Combine(AppContext.BaseDirectory, options.ModelsDirectory))) {

            Log.Info($"Missing site model {model}: build it with ModelGen (see data/models/site/NOTICE.md).");

        }

        _warp.AddConstraint(_flight.Simulation);
        _flight.FocusLift = options.CameraLift;

        if (_flight.Catalog.Find(options.Vehicle) is { } vehicle) {

            _flight.Spawn(vehicle, _scene.Home, _clock.UniversalTime);

            foreach (var group in options.Deploy) {

                _flight.Simulation.ToggleGroup(_flight.Simulation.Focus!, group);

            }

        }

        _camera = new CameraController(_input, new Camera(), _bodies);

        AddCameraTargets();

        _systems
            .Add(SystemPhase.Update, _flight.UpdateSystem)
            .Add(SystemPhase.FixedUpdate, _flight.FixedSystem)
            .Add(SystemPhase.LateUpdate, new CelestialBodySystem(_bodies))
            .Add(SystemPhase.LateUpdate, _sites)
            .Add(SystemPhase.LateUpdate, new SurfaceAnchorSystem(_bodies))
            .Add(SystemPhase.LateUpdate, _flight.LateSystem);

        _lines = new DebugLines(_origin);
        _orbitDraw = new OrbitDebugDraw(_bodies, _lines);

        CreatePasses();

        _debugUi.AddPanel(new FrameTimingPanel(_stats, _profile, _renderer));
        _debugUi.AddPanel(new WorldPanel(_orbitDraw, _camera, _warp, _clock, _weather!));
        _debugUi.AddPanel(new FlightPanel(_flight, _bodies, _scene.Home, _clock));

        _origin.ShiftTo(_camera.Camera.Position);

    }

    private void AddCameraTargets() {

        foreach (var body in _bodies.Bodies) {

            _camera.AddTarget(new CameraTarget {

                Label = body.Name,
                Entity = _scene.BodyEntity(body.Index),
                DefaultDistance = body.Radius * 4,
                MinDistance = body.Radius * 1.05,

            });

        }

        _vesselTarget = _camera.TargetCount;
        _camera.AddTarget(new CameraTarget { Label = "Vessel", Entity = _flight.FocusEntity, DefaultDistance = 140, MinDistance = 8, LocalUp = true });
        _camera.AddTarget(new CameraTarget { Label = "Free camera", DefaultDistance = 25, MinDistance = 2, Free = true });

        PlaceFlyCamera();

        _camera.Focus(_options.Focus >= 0 ? _options.Focus : _camera.TargetCount - 1);

        if (_options.CameraDistance > 0) {

            _camera.Rig.Distance = _options.CameraDistance;

        }

        if (!double.IsNaN(_options.CameraPitch)) {

            _camera.Rig.Pitch = _options.CameraPitch * Math.PI / 180;

        }

        if (!double.IsNaN(_options.CameraYaw)) {

            _camera.Rig.Yaw = _options.CameraYaw * Math.PI / 180;

        }

    }

    // Starts over the --camera-site place, or else above the home site looking up the coast.
    private void PlaceFlyCamera() {

        var fly = _camera.Fly;
        var site = _site ?? BodyScene.HomeSite;

        fly.Place(_scene.Home, site.X, site.Y, site.Z);
        fly.Heading = double.IsNaN(_options.CameraYaw) ? 0.35 : _options.CameraYaw * Math.PI / 180;
        fly.Pitch = double.IsNaN(_options.CameraPitch) ? -0.2 : _options.CameraPitch * Math.PI / 180;
        fly.Update(_input, _camera.Camera, 0, _clock.UniversalTime);

    }

    // Reflections, local ambient and lamp beams; the depth pyramid comes before the occlusion pass, whose shadow mask reads it.
    private void AddLightingPasses(ShaderLibrary shaders) {

        var local = new LocalIllumination(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _lighting);
        var scattering = new LightScattering(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames);

        LightingPresets.Apply(LightingPresets.Parse(_options.LightingQuality), _renderer.Shadows, local, scattering);

        _renderer.AddPass(new HierarchicalDepth(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames));
        _renderer.AddPass(new SurfaceHaze(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames));
        _renderer.AddPass(local);
        _renderer.AddPass(scattering);
        _renderer.AddPass(scattering.CompositePass);

    }

    private void CreatePasses() {

        var shaderRoot = Path.Combine(AppContext.BaseDirectory, "Shaders");

        using var shaders = new ShaderLibrary(_vulkan, shaderRoot);

        var shapes = new DebugShapePass(_vulkan.Device, _renderer.SceneRenderPass, _renderer.Frames.SetLayout, shaders, _world, _origin);

        _modelLibrary = new ModelLibrary(_vulkan, _uploader, _models, Path.Combine(AppContext.BaseDirectory, _options.ModelsDirectory));

        _terrain = new TerrainRenderer(_vulkan.Device, _uploader, _renderer.Hdr, _renderer.ShadowRenderPass, _renderer.Frames.SetLayout, shaders, _bodies, _origin, _options.RenderScale < 1 ? Math.Min(_vulkan.SamplerAnisotropy, 4) : _vulkan.SamplerAnisotropy, Path.Combine(AppContext.BaseDirectory, "data", "textures", "terrain"));

        _terrain.ShowLevels = _options.DebugView == "levels";
        _renderer.AddPass(_terrain);
        _meshPass = new MeshPass(_vulkan.Device, _renderer.SceneRenderPass, _renderer.DepthRenderPass, _renderer.ShadowRenderPass, _renderer.Frames.SetLayout, shaders, _world, _origin, _modelLibrary, _camera.Camera, _renderer.AdaptiveShading);

        _renderer.AddPass(_meshPass);

        var scatterCatalog = ScatterRenderer.LoadCatalog(_terrain, Path.Combine(AppContext.BaseDirectory, "data", "scatter"));

        if (_options.Scatter && scatterCatalog.Bodies.Count > 0) {

            _scatter = new ScatterRenderer(_vulkan, _uploader, shaders, _renderer, _terrain, scatterCatalog, _origin, _camera.Camera, Path.Combine(AppContext.BaseDirectory, _options.ModelsDirectory));
            ScatterPresets.Apply(ScatterPresets.Parse(_options.ScatterQuality), _scatter);
            _renderer.AddPass(_scatter);

        }

        _background = new BackgroundPass(_vulkan.Device, _renderer.SceneRenderPass, _renderer.Frames.SetLayout, shaders);
        _renderer.AddPass(_background);

        _weather = new WeatherSystem(_bodies, _origin, _options.Weather);
        _weather.StormIntensityScale = _options.StormIntensity;
        _renderer.AddPass(new OceanWaves(_vulkan.Device, _uploader, shaders, _renderer.Frames, _vulkan.SamplerAnisotropy, _terrain, _weather));
        _renderer.AddPass(new OceanSurface(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _terrain, Enum.TryParse<WaterQuality>(_options.WaterQuality, true, out var water) ? water : WaterQuality.High));
        var cloudQuality = CloudPresets.Parse(_options.CloudQuality);

        _volumetrics = new VolumetricRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _origin, CloudPresets.ColumnSize(cloudQuality));
        _renderer.AddPass(_volumetrics);
        _renderer.AddPass(_volumetrics.CompositePass);
        _renderer.AddPass(new LightningPass(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames.SetLayout, _origin, _weather));
        _renderer.AddPass(new PrecipitationPass(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames.SetLayout, _weather));

        _clouds = new CloudSource(_bodies, _origin, _weather);
        CloudPresets.Apply(cloudQuality, _clouds);
        _volumetrics.Interleave = CloudPresets.Interleave(cloudQuality);
        _volumetrics.BudgetMs = CloudPresets.MarchBudgetMs(cloudQuality);
        _volumetrics.RayBudget = CloudPresets.MarchRays(cloudQuality);
        _volumetrics.AddSource(_clouds);

        var exhaustCatalog = ExhaustEffectCatalog.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "effects", "exhaust.json"));

        _exhaust = new ExhaustSystem(_flight.Simulation, _bodies, _origin, _lighting.SiteLights, _flight.Catalog, exhaustCatalog, _flight, _modelLibrary);

        if (!string.IsNullOrWhiteSpace(_options.PlumeEffectOverride)) {

            _exhaust.Debug.EffectOverride = _options.PlumeEffectOverride;

        }

        if (!double.IsNaN(_options.PlumeThinningOverride)) {

            _exhaust.Debug.OverrideAtmosphere = true;
            _exhaust.Debug.AtmosphereThinning = (float)Math.Clamp(_options.PlumeThinningOverride, 0.0, 1.0);

        }

        _plumeRenderer = new PlumeRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _exhaust);

        PlumePresets.Apply(PlumePresets.Parse(_options.PlumeQuality), _exhaust);

        _puffs = new PuffSystem(_flight.Simulation, _bodies, _origin, _exhaust);

        var puffRenderer = new PuffRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _puffs);

        _renderer.AddPass(puffRenderer);
        _renderer.AddPass(_plumeRenderer.BroadPass);
        _renderer.AddPass(_plumeRenderer);
        _renderer.AddPass(puffRenderer.FrontPass);

        // The weather map and state come first: cloud shadows, the sky tables and every scene shader read them.
        _renderer.AddPass(new WeatherRenderer(_uploader, shaders, _renderer.Frames, _volumetrics.Noise, _weather, _bodies));

        // Cloud shadows come first among the preparation passes: the aerial perspective table shades its haze with them.
        _renderer.AddPass(new CloudShadowMap(_vulkan.Device, shaders, _renderer.Frames, _volumetrics.Noise, _clouds, CloudPresets.ShadowSize(cloudQuality)));

        _atmosphere = new AtmosphereRenderer(_vulkan.Device, shaders, _renderer.Frames, _bodies, _origin);
        _renderer.AddPass(_atmosphere);

        _occlusion = new AmbientOcclusion(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames) { ShowOcclusion = _options.DebugView == "ao" };

        // Upscaling blends frames enough to hide the coarser search.
        if (_options.RenderScale < 1 && !_options.NoTaa) {

            _occlusion.Directions = 2;
            _occlusion.Steps = 5;

        }

        _renderer.Shadows.ShowCascades = _options.DebugView == "cascades";
        AddLightingPasses(shaders);
        _renderer.AddPass(_occlusion);

        if (_renderer.AdaptiveShading) {

            _renderer.AddPass(new AdaptiveShading(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames));

        }

        _renderer.Prepass.AddCaster(_terrain);
        _renderer.Prepass.AddCaster(_meshPass);
        _renderer.Shadows.AddCaster(_terrain);
        _renderer.Shadows.AddCaster(_meshPass);

        if (_scatter is not null) {

            _renderer.Prepass.AddCaster(_scatter);
            _renderer.Shadows.AddCaster(_scatter);

        }

        _renderer.LightShadows.AddCaster(_meshPass);
        _renderer.AddPass(shapes);
        _renderer.AddPass(new DebugLinePass(_vulkan.Device, _renderer.SceneRenderPass, shaders, _lines));
        // Post effects chain in this order, each reading the one before; exposure, bloom and tonemapping read the last.
        _antiAliasing = new TemporalAntiAliasing(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames) { Active = !_options.NoTaa };
        _renderer.Jitter = _antiAliasing;
        _renderer.AddPass(_antiAliasing);

        _postEffects = new PostEffects(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _antiAliasing);
        _renderer.AddPass(_postEffects);

        _exposure = new ExposureController(_vulkan.Device, shaders, _renderer.Hdr, _lighting) { Automatic = double.IsNaN(_options.Ev100) };
        _bloom = new BloomPass(_vulkan.Device, shaders, _renderer.Hdr);

        var local = new LocalToneMapping(_vulkan.Device, shaders, _renderer.Hdr, _exposure);

        _renderer.AddPass(_exposure);
        _renderer.AddPass(_bloom);
        _renderer.AddPass(local);
        _renderer.AddPass(new TonemapPass(_vulkan.Device, _renderer.Swapchain.RenderPass, shaders, _renderer.Hdr, _lighting, _bloom, local) { WhiteBalance = Daylight.WhiteBalance(_bodies), EdgeFilter = _options.NoTaa });
        _renderer.AddPass(new ImGuiPass(_debugUi.Renderer));

        foreach (var pass in _renderer.Passes) {

            // Spaces are optional, so names pass through a shell unquoted: --disable-pass CloudShadows,Volumetrics.
            if (_options.DisabledPasses.Contains(pass.Name.Replace(" ", ""), StringComparer.OrdinalIgnoreCase)) {

                pass.Enabled = false;

            }

        }

    }

    private void CaptureNow() {

        _renderer.Capture.Request(Path.Combine(_options.CaptureDirectory, $"capture-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png"));

    }

    public void Run() {

        var smoke = _options.SmokeFrames > 0;

        var start = Stopwatch.GetTimestamp();

        Log.Info($"Started in {(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds:F1} s");

        Task.Run(DerivedCache.Sweep);

        var last = start;

        var warmupFrames = -1L;
        var allocatedAfterWarmup = 0L;
        var captureFrames = 0;
        var afterCapture = false;
        var pose = 0;
        var held = 0;

        while (!_window.ShouldClose) {

            Glfw.PollEvents();

            var now = Stopwatch.GetTimestamp();
            var frameSeconds = Math.Min(Stopwatch.GetElapsedTime(last, now).TotalSeconds, 0.25);

            last = now;

            var capturing = false;

            if (smoke && warmupFrames >= 0) {

                capturing = _renderer.Capture.IsPending;

            }

            // A scripted run counts poses: a captured pose is held for CameraHold frames, the last of them the capture.
            var scripted = smoke && warmupFrames >= 0;
            var wanted = pose == _options.SmokeFrames - 1 || pose >= _options.SmokeFrames - _options.CaptureTail || (!_options.CaptureLast && _options.CaptureEvery > 0 && pose % _options.CaptureEvery == 0);
            var captured = scripted && wanted && (_options.CaptureEvery > 0 || _options.CaptureLast || _options.CaptureTail > 0);
            var settled = held + 1 >= (captured ? Math.Max(_options.CameraHold, 1) : 1);

            if (scripted) {

                _scriptSeconds = pose * _options.CaptureFrameSeconds;

            }

            if (captured && settled) {

                _renderer.Capture.Request(Path.Combine(_options.CaptureDirectory, $"view-{pose:D6}.png"));
                capturing = true;

            }

            _stats.BeginFrame();

            Frame(smoke && warmupFrames >= 0 && _options.CaptureFrameSeconds > 0 ? _options.CaptureFrameSeconds : frameSeconds);

            _stats.EndFrame(frameSeconds);

            if (!smoke) {

                continue;

            }

            // Tier-0 JIT code boxes enum HasFlag calls, so only measure once tiering has settled.
            if (warmupFrames < 0) {

                if (_options.WarmupFrames > 0 ? _stats.FrameCount >= _options.WarmupFrames : Stopwatch.GetElapsedTime(start).TotalSeconds >= SmokeWarmupSeconds) {

                    warmupFrames = _stats.FrameCount;
                    _stats.ResetAllocationCounter();
                    _renderer.Profiler.ResetAverages();
                    _profile.ResetAllocations();

                    BeginSmokeScript();

                }

                continue;

            }

            held = settled ? 0 : held + 1;
            pose += settled ? 1 : 0;

            // Captures copy pixels to managed memory on purpose (and spill into the next frame); keep them out of the total.
            var excluded = capturing || afterCapture;

            afterCapture = capturing;

            if (excluded) {

                captureFrames++;

            } else {

                allocatedAfterWarmup += _stats.AllocatedBytesLastFrame;

            }

            if (pose >= _options.SmokeFrames) {

                LogSmokeSummary(warmupFrames, allocatedAfterWarmup, captureFrames);
                _window.ShouldClose = true;

            }

        }

    }

    private void BeginSmokeScript() {

        _profile.ResetAllocations();

        var rates = _warp.RailsRates;

        for (var i = 0; i < rates.Length; i++) {

            if (rates[i] <= _options.SmokeWarpRate) {

                _warp.SetLevel(i);

            }

        }

    }

    private void Frame(double realDeltaTime) {

        _input.UiWantsMouse = _debugUi.Visible && _debugUi.WantsMouse;
        _input.UiWantsKeyboard = _debugUi.Visible && _debugUi.WantsKeyboard;
        _input.BeginFrame();

        HandleShortcuts();

        if (_camera.TargetIndex == _vesselTarget) {

            _flight.HandleInput(_input, realDeltaTime);

        }

        RunFlightScript();

        var t0 = Stopwatch.GetTimestamp();
        var a0 = GC.GetAllocatedBytesForCurrentThread();

        var steps = _clock.Advance(realDeltaTime);

        _systems.Run(SystemPhase.Update, _world, _clock.FrameTime);
        _warp.Update();

        for (var i = 0; i < steps; i++) {

            _systems.Run(SystemPhase.FixedUpdate, _world, _clock.NextFixedStep());

        }

        _systems.Run(SystemPhase.LateUpdate, _world, _clock.FrameTime);

        _camera.Update(_world, realDeltaTime, _clock.UniversalTime);
        PlaceCamera();
        _origin.Update(_site is null ? _camera.TargetPosition : _camera.Camera.Position);

        _lines.Clear();

        if (_debugUi.Visible) {

            _orbitDraw.Draw();

        }

        var t1 = Stopwatch.GetTimestamp();
        var a1 = GC.GetAllocatedBytesForCurrentThread();

        _debugUi.BuildFrame();

        var t2 = Stopwatch.GetTimestamp();
        var a2 = GC.GetAllocatedBytesForCurrentThread();

        var capturing = _renderer.Capture.IsPending;
        var excluded = capturing || _profileAfterCapture;

        _profileAfterCapture = capturing;

        var size = _window.FramebufferSize;
        var aspect = size.Y > 0 ? (float)size.X / size.Y : 1.0f;

        _lighting.Update(_bodies, _clock.UniversalTime, _camera.Camera.Position);
        _weather?.Update(_camera.Camera.Position, _clock.UniversalTime, SpaceMath.ToDouble(_lighting.SunIlluminance));
        _renderer.Shadows.Movers.Clear();

        foreach (var vessel in _flight.Simulation.Vessels) {

            var reach = vessel.Vehicle.Height;
            var speed = vessel.Environment.AirVelocity.Length() + vessel.AngularVelocity.Length() * reach;

            _renderer.Shadows.Movers.Add((_origin.ToLocal(vessel.CenterOfMass), (float)reach, (float)(speed * _clock.FrameTime.DeltaTime)));

        }

        foreach (var (position, moved) in _sites.Moving) {

            _renderer.Shadows.Movers.Add((_origin.ToLocal(position), PadPartReach, (float)moved));

        }

        _lighting.SiteLights.Clear();
        _weather?.AddLightningLights(_lighting.SiteLights);
        _exhaust?.Update(_clock.FrameTime.DeltaTime, _clock.UniversalTime, _camera.Camera.Position, _camera.Camera.VerticalFov);

        if (_puffs is not null) {

            _puffs.Wind = _weather?.Wind ?? default;
            _puffs.KeyDirection = _lighting.KeyDirection;
            _puffs.Update(_clock.FrameTime.DeltaTime, _clock.UniversalTime, _camera.Camera.Position);

        }

        if (_exhaust is not null && _exhaust.Debug.ShowDebugBounds) {

            DrawExhaustDebugBounds();

        }

        if (_plumeRenderer is not null) {

            _plumeRenderer.Seconds = _clock.UniversalTime;

        }

        _renderer.Seconds = _clock.UniversalTime;
        _terrain?.Prepare(_camera.Camera.Position, _clock.UniversalTime);

        if (_scatter is not null) {

            _scatter.Seconds += realDeltaTime;

        }

        _atmosphere?.Update(_camera.Camera.Position, _clock.UniversalTime);
        _clouds?.Update(_camera.Camera.Position, _clock.UniversalTime);

        _postEffects!.SuspendBlur = _warp.Rate > 1;

        if (_volumetrics is not null && _terrain is not null) {

            _volumetrics.GroundBody = _terrain.SlotOf(_bodies.DominantBodyAt(_camera.Camera.Position, _clock.UniversalTime));

        }

        if (_volumetrics is not null) {

            _volumetrics.MeasuredMs = _renderer.PassMs(_volumetrics);

            var frameTime = _clock.FrameTime;

            _volumetrics.WarpRate = frameTime.RealDeltaTime > 0 ? frameTime.DeltaTime / frameTime.RealDeltaTime : 1;

            if (_clouds is not null) {

                _clouds.OverBudget = _volumetrics.OverBudget;

            }

        }

        _renderer.Render(size, _camera.Camera.ViewMatrix(_origin), _camera.Camera.ProjectionMatrix(aspect));
        _debugUi.EndFrame();

        var t3 = Stopwatch.GetTimestamp();
        var a3 = GC.GetAllocatedBytesForCurrentThread();

        _profile.SimulationMs = (float)Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds;
        _profile.UiMs = (float)Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds;
        _profile.RenderMs = (float)Stopwatch.GetElapsedTime(t2, t3).TotalMilliseconds;

        if (!excluded) {

            _profile.Accumulate(a1 - a0, a2 - a1, a3 - a2);
            _profile.Measure(_renderer.WaitMs, _renderer.PresentMs);

        }

        _input.EndFrame();

    }

    // The debug site pins the camera above a place on the ground; otherwise the orbit camera is kept out of the terrain.
    private void PlaceCamera() {

        var camera = _camera.Camera;
        var time = _clock.UniversalTime;
        var body = _bodies.DominantBodyAt(_camera.TargetPosition, time);
        var center = _bodies.StateAt(body.Index, time).Position;

        if (_site is { } site) {

            var direction = CelestialSystem.BodyFixedPoint(body, site.X * Math.PI / 180, site.Y * Math.PI / 180, 0) / body.Radius;
            var yaw = double.IsNaN(_options.CameraYaw) ? 0 : _options.CameraYaw * Math.PI / 180;
            var pitch = double.IsNaN(_options.CameraPitch) ? 0 : _options.CameraPitch * Math.PI / 180;

            // Scripted runs move by captured frames, so a run repeats exactly whatever the machine's speed.
            var seconds = double.IsNaN(_scriptSeconds) || _options.CaptureFrameSeconds <= 0 ? time - _options.StartTime : _scriptSeconds;
            var height = site.Z * Math.Pow(_options.CameraClimb, seconds);

            yaw += _options.CameraTurn * seconds * Math.PI / 180;

            if (_options.CameraSpeed != 0) {

                var siteEast = double3.Normalize(double3.Cross(double3.UnitY, direction));
                var heading = double3.Cross(direction, siteEast) * Math.Cos(yaw) + siteEast * Math.Sin(yaw);
                var arc = _options.CameraSpeed * seconds / body.Radius;

                direction = direction * Math.Cos(arc) + heading * Math.Sin(arc);

            }

            var ground = body.Terrain?.GroundHeight(direction) ?? 0;

            camera.Position = _bodies.BodyFixedToWorld(body.Index, direction * (body.Radius + ground + height), time).Position;

            var up = double3.Normalize(camera.Position - center);
            var axis = body.RotationAt(time) * double3.UnitY;
            var east = double3.Normalize(double3.Cross(axis, up));
            var north = double3.Cross(up, east);
            var forward = (north * Math.Cos(yaw) + east * Math.Sin(yaw)) * Math.Cos(pitch) + up * Math.Sin(pitch);

            camera.Rotation = OrbitCameraRig.LookRotation(forward, up);

            return;

        }

        if (_camera.IsFree) {

            return;

        }

        _camera.Rig.Yaw += _options.CameraTurn * _options.CaptureFrameSeconds * Math.PI / 180;

        var altitude = _bodies.SurfaceAltitude(body.Index, camera.Position, time);

        if (altitude < CameraClearance) {

            var radial = double3.Normalize(camera.Position - center);

            camera.Position += radial * (CameraClearance - altitude);
            camera.Rotation = OrbitCameraRig.LookRotation(double3.Normalize(_camera.TargetPosition - camera.Position), radial);

        }

    }

    // Fires the vehicle's sequence at the times given by --stage-at, so a launch can be captured without a pilot.
    private void RunFlightScript() {

        if (_scriptedStage >= _options.StageTimes.Length || _flight.Simulation.Focus is not { } vessel) {

            return;

        }

        vessel.Controls.Throttle = 1;

        if (_clock.UniversalTime - _options.StartTime >= _options.StageTimes[_scriptedStage]) {

            _flight.Simulation.Stage(vessel);
            _scriptedStage++;

        }

    }

    private void HandleShortcuts() {

        if (_input.WasPressedRaw(GlfwKey.Escape)) {

            _window.ShouldClose = true;

        }

        if (_input.WasPressedRaw(GlfwKey.F3)) {

            _debugUi.Visible = !_debugUi.Visible;

        }

        if (_input.WasPressedRaw(GlfwKey.F12)) {

            CaptureNow();

        }

        if (_input.WasPressed(GlfwKey.P)) {

            _clock.Paused = !_clock.Paused;

        }

        if (_input.WasPressed(GlfwKey.Period)) {

            _warp.Increase();

        }

        if (_input.WasPressed(GlfwKey.Comma)) {

            _warp.Decrease();

        }

        if (_input.WasPressed(GlfwKey.Slash)) {

            _warp.Stop();

        }

    }

    private void DrawExhaustDebugBounds() {

        if (_exhaust is null) {

            return;

        }

        var origin = _origin.Origin;
        var volumes = _exhaust.Volumes;

        for (var i = 0; i < volumes.Length; i++) {

            ref readonly var v = ref volumes[i];
            var start = origin + new double3(v.OriginRadius.X, v.OriginRadius.Y, v.OriginRadius.Z);
            var axis = new double3(v.AxisLength.X, v.AxisLength.Y, v.AxisLength.Z);
            var end = start + axis * v.AxisLength.W;
            var scope = (PlumeVolumeScope)v.LayerRange.Z;
            var color = scope switch {

                PlumeVolumeScope.Engine => new float4(0.3f, 0.85f, 1.0f, 1.0f),
                PlumeVolumeScope.WallJet => new float4(1.0f, 0.55f, 0.15f, 1.0f),
                _ => new float4(1.0f, 0.9f, 0.2f, 1.0f),

            };

            _lines.Line(start, end, color);
            _lines.Circle(start, axis, v.Bounds.X, color, 24);
            _lines.Circle(end, axis, v.Bounds.X + v.Bounds.Y * v.AxisLength.W, color, 24);

        }

        var hulls = _exhaust.Hulls;
        var coneColor = new float4(0.25f, 1.0f, 0.45f, 1.0f);
        var boxColor = new float4(0.35f, 0.85f, 1.0f, 1.0f);

        for (var i = 0; i < hulls.Length; i++) {

            ref readonly var h = ref hulls[i];

            if (h.Meta.Z > 0.5f) {

                var center = origin + new double3(h.Aft.X, h.Aft.Y, h.Aft.Z);
                var ax = new double3(h.Fore.X, h.Fore.Y, h.Fore.Z);
                var ay = new double3(h.Extra.X, h.Extra.Y, h.Extra.Z);
                var az = double3.Cross(ax, ay);
                var hx = ax * (h.Aft.W + h.Meta.W);
                var hy = ay * (h.Fore.W + h.Meta.W);
                var hz = az * (h.Extra.W + h.Meta.W);

                _lines.Line(center - hx - hy - hz, center + hx - hy - hz, boxColor);
                _lines.Line(center - hx + hy - hz, center + hx + hy - hz, boxColor);
                _lines.Line(center - hx - hy + hz, center + hx - hy + hz, boxColor);
                _lines.Line(center - hx + hy + hz, center + hx + hy + hz, boxColor);
                _lines.Line(center - hx - hy - hz, center - hx + hy - hz, boxColor);
                _lines.Line(center + hx - hy - hz, center + hx + hy - hz, boxColor);
                _lines.Line(center - hx - hy + hz, center - hx + hy + hz, boxColor);
                _lines.Line(center + hx - hy + hz, center + hx + hy + hz, boxColor);
                _lines.Line(center - hx - hy - hz, center - hx - hy + hz, boxColor);
                _lines.Line(center + hx - hy - hz, center + hx - hy + hz, boxColor);
                _lines.Line(center - hx + hy - hz, center - hx + hy + hz, boxColor);
                _lines.Line(center + hx + hy - hz, center + hx + hy + hz, boxColor);

            } else {

                var aft = origin + new double3(h.Aft.X, h.Aft.Y, h.Aft.Z);
                var fore = origin + new double3(h.Fore.X, h.Fore.Y, h.Fore.Z);
                var axis = double3.Normalize(fore - aft);

                _lines.Circle(aft, axis, h.Aft.W + h.Extra.X, coneColor, 24);
                _lines.Circle(fore, axis, h.Fore.W + h.Extra.X, coneColor, 24);
                _lines.Line(aft, fore, coneColor);

            }

        }

    }

    private void LogSmokeSummary(long warmupFrames, long allocatedAfterWarmup, int captureFrames) {

        Log.Info($"Smoke: {_stats.FrameCount} frames, avg {_stats.AverageMs:F2} ms ({_stats.Fps:F0} FPS), max {_stats.MaxMs:F2} ms");
        Log.Info($"Smoke: after {warmupFrames} warmup frames ({SmokeWarmupSeconds} s), {_options.SmokeFrames - captureFrames} measured frames allocated {allocatedAfterWarmup} B on the main thread ({captureFrames} capture and post-capture frames excluded)");
        Log.Info($"Smoke: allocations by section: sim {_profile.SimulationBytes} B, ui {_profile.UiBytes} B, render {_profile.RenderBytes} B");

        var measured = Math.Max(_profile.Measured, 1);

        Log.Info($"Smoke: CPU sim {_profile.SimulationSum / measured:F2} ms, ui {_profile.UiSum / measured:F2} ms, render {_profile.RecordSum / measured:F2} ms, GPU wait {_profile.WaitSum / measured:F2} ms, present {_profile.PresentSum / measured:F2} ms, GC {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
        Log.Info($"Smoke: UT {_clock.UniversalTime / 86400:F3} d, warp x{_warp.Rate:F0} ({_warp.Mode}), time scale x{_clock.TimeScale:F1}, origin shifts {_origin.ShiftCount}");
        Log.Info($"Smoke: terrain chunks built {_terrain?.ChunksBuilt}");

        foreach (var vessel in _flight.Simulation.Vessels) {

            Log.Info($"Smoke: vessel {vessel.Name}: {vessel.Situation}, altitude {vessel.Environment.GroundAltitude:F0} m, speed {vessel.Environment.AirSpeed:F1} m/s, mass {vessel.Mass.Mass / 1000:F1} t, thrust {vessel.Thrust / 1000:F0} kN, tilt {Math.Acos(Math.Clamp(Brutal.Numerics.double3.Dot(vessel.Rotation * Brutal.Numerics.double3.UnitY, Brutal.Numerics.double3.Normalize(vessel.CenterOfMass - _bodies.Position(vessel.Environment.Body))), -1, 1)) * 180 / Math.PI:F1} deg");

        }

        var profiler = _renderer.Profiler;
        var extent = _renderer.Swapchain.Extent;

        Log.Info($"Smoke: GPU {extent.Width}x{extent.Height}, frame {profiler.AverageFrameMs:F2} ms, scene {_renderer.Hdr.Extent.Width}x{_renderer.Hdr.Extent.Height}");
        Log.Info($"Smoke: volumes {_volumetrics?.VolumeCount ?? 0}");

        for (var i = 0; i < _renderer.Passes.Count && i < GpuProfiler.MaxScopes; i++) {

            if (profiler.AverageScopeMs(i) >= 0.01) {

                Log.Info($"Smoke: GPU   {_renderer.Passes[i].Name}: {profiler.AverageScopeMs(i):F3} ms");

            }

        }

        Log.Info($"Smoke: exposure EV100 {_lighting.Ev100:F2}, measured {_exposure?.MeasuredLuminance:G3} cd/m2");
        Log.Info($"Smoke: {_renderer.FramesRendered} frames presented, {_renderer.Capture.CapturesWritten} captures, {_lines.Count} line vertices ({_lines.Dropped} dropped)");

    }

    public void Dispose() {

        _renderer.Dispose();
        _flight.Dispose();
        _modelLibrary?.Dispose();
        _uploader.Dispose();
        _debugUi.Dispose();
        _vulkan.Dispose();

        _input.Dispose();
        _window.Dispose();

        Glfw.Terminate();

    }

}
