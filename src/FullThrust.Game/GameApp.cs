using System.Diagnostics;
using System.Globalization;
using Brutal.GlfwApi;
using Brutal.Logging;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Assets;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Core.Bodies;
using FullThrust.Core.Design;
using FullThrust.Core.Diagnostics;
using FullThrust.Core.Ecs;
using FullThrust.Core.Effects;
using FullThrust.Core.Flight;
using FullThrust.Core.Orbits;
using FullThrust.Core.Rendering;
using FullThrust.Core.Simulation;
using FullThrust.Core.Space;
using FullThrust.Core.Terrain;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Audio;
using FullThrust.Game.Controls;
using FullThrust.Game.Debug;
using FullThrust.Game.Flight;
using FullThrust.Game.Flight.Effects;
using FullThrust.Game.Flight.Entry;
using FullThrust.Game.Flight.Exhaust;
using FullThrust.Game.Hud;
using FullThrust.Game.Platform;
using FullThrust.Game.Scatter;
using FullThrust.Game.Rendering;
using FullThrust.Game.Rendering.Clouds;
using FullThrust.Game.Rendering.Effects;
using FullThrust.Game.Rendering.Entry;
using FullThrust.Game.Rendering.Exhaust;
using FullThrust.Game.Rendering.Lighting;
using FullThrust.Game.Rendering.Ocean;
using FullThrust.Game.Rendering.Ui;
using FullThrust.Game.Rendering.Weather;
using FullThrust.Game.Scene;
using FullThrust.Game.Terrain;

namespace FullThrust.Game;

public sealed class GameOptions {

    public int2 WindowSize = new(1600, 900);

    public bool Validation = true;

    public bool VSync = true;

    // The developer's windows, F3 in play.
    public bool Overlay;

    // The flight display; scripted runs leave it out unless asked, so their captures show the scene alone.
    public bool Hud = true;

    public bool Scatter = true;

    public string SystemFile = Path.Combine("data", "celestial", "earth-moon.json");

    public string ModelsDirectory = Path.Combine("data", "models");

    // Ids of the vehicle and mission to start with, in place of the last ones flown; "none" leaves the pad empty.
    public string? Vehicle;

    public string? Mission;

    // Scripted runs: seconds after the start at which each step of the vehicle's sequence fires, at full throttle.
    public double[] StageTimes = [];

    // Flown without drawing before the first frame: seconds of universal time to reach, the stage to go along with, and whether it commits to the tower.
    public double FlyTo;

    public string? FlyWith;

    // A phase of the plan by its id, and seconds into it after a plus.
    public string? FlyAt;

    public bool FlyCatch;

    // What goes wrong, and so many seconds after the start.
    public (double Seconds, Mishap Mishap)[] Mishaps = [];

    // Scripted runs: keys tapped at these seconds, or where the mouse goes then and whether it clicks there.
    public (double Seconds, GlfwKey Key, double2? Point, bool Click)[] Presses = [];

    // Nobody flies from there on.
    public bool HandsOff;

    // The assist flies from the start.
    public bool Assist;

    // chase, onboard or ground, and a screen to open at the start.
    public string? View;

    public string? Screen;

    public FailureRate? Failures;

    public string HudDirectory = Path.Combine("data", "hud");

    // For words and for numbers.
    public string TextFont = Path.Combine(AppContext.BaseDirectory, "data", "fonts", "FullThrust.ttf");

    public string NumberFont = Path.Combine(AppContext.BaseDirectory, "data", "fonts", "JetBrainsMono-SemiBold.ttf");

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

    // Milliseconds of GPU time a frame may take before the render scale gives way, or zero to hold the scale. The default leaves 60 frames a second some room.
    public const double DefaultGpuTarget = 14;

    public double GpuTarget;

    // low, medium or high: rays and steps through the clouds, and the resolution of their shadows.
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

    // A text file of places to photograph in one run, a line each: see CaptureTour.
    public string? Tour;

    // Metres per second the site camera travels along its yaw, holding its height above the ground.
    public double CameraSpeed;

    // Each second the site camera multiplies its height by this and turns by these degrees, as the orbit camera also does in a scripted run, which counts seconds in captured frames.
    public double CameraClimb = 1;
    public double CameraTurn;

    // Frames each scripted camera pose is held, the last of them captured: above 1 gives settled reference frames for a moving run of the same poses.
    public int CameraHold = 1;

    // Frames rendered before a scripted run starts, in place of the timed warm-up, so runs repeat exactly.
    public int WarmupFrames;

    // Replaces the shaded scene with a debug view for captures: "ao", "cascades" or "levels".
    public string? DebugView;

    // Render passes switched off by name at start, for isolating what a pass contributes.
    public string[] DisabledPasses = [];

    // Turns temporal anti-aliasing off, for before-and-after captures.
    public bool NoTaa;

    // Seed and hour of the weather, so captures are reproducible.
    public WeatherSettings Weather = new();

    public double TimeScale = 1;

    // Universal time in seconds the game starts at.
    public double StartTime;

    public string CaptureDirectory = "captures";

    // Scripted runs: a file to write the sound to, in place of the speakers. They are silent without it.
    public string? CaptureAudio;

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

    // How far right of the middle the hangar's vehicle stands, as a share of half the screen.
    private const double HangarAside = 0.36;

    // Radius that covers any one moving part of a launch pad.
    private const float PadPartReach = 40;

    // Metres across the column of exhaust and dragged air a launcher leaves in cloud.
    private const double WakeWidth = 9;

    // Milliseconds of a frame that simulating may take; time runs slower where that is not enough.
    private const double SimulationBudget = 12;

    // Of the loading screen as the game starts: how much of it the models get, how many passes come after them, and seconds from one picture of it to the next.
    private const double ModelsShare = 0.5;
    private const double UsualPasses = 50;
    private const double LoadingFrame = 0.02;

    // Frames without new ground after which there is none to come.
    private const int CalmFrames = 12;

    private readonly GameOptions _options;

    private readonly GlfwWindow _window;
    private readonly InputState _input;

    private readonly VulkanContext _vulkan;
    private readonly Renderer _renderer;
    private readonly ResolutionGovernor? _governor;
    private readonly SceneLighting _lighting = new();
    private readonly DebugUi _debugUi;
    private readonly GpuUploader _uploader;
    private readonly ModelLibrary _modelLibrary;
    private TerrainRenderer? _terrain;
    private MeshPass? _meshPass;
    private ScatterRenderer? _scatter;
    private AmbientOcclusion? _occlusion;
    private BackgroundPass? _background;
    private AtmosphereRenderer? _atmosphere;
    private CloudRenderer? _clouds;
    private WeatherSystem? _weather;
    private WeatherRenderer? _weatherRenderer;
    private readonly GasMotions _gasMotions = new();
    private ExhaustSystem? _exhaust;
    private AeroSystem? _aero;
    private PuffSystem? _puffs;
    private PadCloud? _padCloud;
    private BlastCloud? _blast;
    private BlazeSystem? _blazes;
    private SmokeTrails? _smoke;
    private PlasmaSystem? _plasma;
    private CraftLights? _craftLights;
    private SiteLamps? _siteLamps;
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
    private readonly Hangar _hangar;

    private readonly GameSettings _settings;
    private readonly ActionMap _actions;
    private readonly FlightSession _session;
    private readonly CameraGlide _glide;
    private readonly AudioSystem? _audio;

    private UiPass? _ui;
    private FlightHud? _hud;
    private TonemapPass? _tonemap;

    private readonly bool _showsLoading;
    private long _shownAt;
    private int _calmFrames;

    private int _vesselTarget;
    private int _scriptedStage;

    private int _tapped;
    private double _tapSeconds;

    private readonly DebugLines _lines;
    private readonly OrbitDebugDraw _orbitDraw;

    private readonly FrameStats _stats = new();
    private readonly FrameProfile _profile = new();

    private bool _profileAfterCapture;

    // Latitude and longitude in degrees and metres above the ground, from --camera-site.
    private double3? _site;

    private readonly CaptureTour? _tour;

    private readonly SiteScene _sites;

    private double _scriptSeconds = double.NaN;
    private double _failFrom = double.NaN;
    private int _mishaps;

    public GameApp(GameOptions options) {

        _options = options;

        if (options.CameraSite?.Split(',') is [var latitude, var longitude, var height]) {

            _site = new double3(double.Parse(latitude, CultureInfo.InvariantCulture), double.Parse(longitude, CultureInfo.InvariantCulture), double.Parse(height, CultureInfo.InvariantCulture));

        }

        if (options.Tour is not null) {

            _tour = CaptureTour.Load(options.Tour);
            _site = _tour.Current.Site;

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
        _actions = new ActionMap(_input);

        // Scripted runs repeat exactly, whatever the player has set.
        _settings = options.SmokeFrames > 0 ? new GameSettings { Scripted = true, Failures = FailureRate.Off } : GameSettings.Load();
        _settings.Failures = options.Failures ?? _settings.Failures;
        _settings.Apply(_actions);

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
        _governor = options.GpuTarget > 0 && options.RenderScale < 1 && !options.NoTaa ? new ResolutionGovernor(_renderer, options.GpuTarget) : null;
        _debugUi = new DebugUi(_window, _vulkan, _renderer.Swapchain, options.NumberFont) { Visible = options.Overlay };
        _uploader = new GpuUploader(_vulkan);

        _scene = new BodyScene(_bodies);
        _scene.Populate(_world, _clock.UniversalTime);

        _flight = new FlightController(_world, _bodies, _models);
        _sites = new SiteScene(_bodies);
        _sites.Populate(_world, _models, _flight.Simulation.Pads);
        _sites.Scars = _flight.Simulation.Scars;

        _warp.AddConstraint(_flight.Simulation);
        _flight.FocusLift = options.CameraLift;

        _hangar = OpenHangar(Path.Combine(AppContext.BaseDirectory, "data"), Path.Combine(AppContext.BaseDirectory, options.SystemFile));

        // A scripted run flies from the start; a player begins in the hangar, and the vehicle's plan can wait.
        if (options.Vehicle != "none") {

            var vehicle = options.SmokeFrames > 0 && _hangar.Made.Problems.Count == 0 ? _hangar.Ripen() : VehicleDefinition.Build(_hangar.Made.Data);

            // A flight that has to start at a time of its own counts everything else from there.
            if (vehicle.Data.Start is { } start && options.StartTime == 0) {

                options.StartTime = start;
                options.FlyTo += options.FlyTo > 0 ? start : 0;
                _clock.Set(start);

            }

            _flight.Spawn(vehicle, _flight.Register(vehicle), _scene.Home, _clock.UniversalTime);

            foreach (var group in options.Deploy) {

                _flight.Simulation.ToggleGroup(_flight.Simulation.Focus!, group);

            }

        }

        _camera = new CameraController(_input, new Camera(), _bodies);

        AddCameraTargets();

        _glide = new CameraGlide(_flight, _bodies);
        _session = new FlightSession(_flight, _hangar, _bodies, _scene.Home, _clock, _warp, _camera, _vesselTarget, _actions, _settings);

        if (options.SmokeFrames == 0 || options.CaptureAudio is not null) {

            _audio = AudioSystem.Start(_session, _bodies, _clock, _warp, options.SmokeFrames > 0 ? options.CaptureAudio : null);

        }

        if (options.SmokeFrames == 0) {

            _flight.Simulation.Failures.State = (ulong)Random.Shared.NextInt64();

        }

        FlyAhead();

        _systems
            .Add(SystemPhase.Update, _flight.UpdateSystem)
            .Add(SystemPhase.FixedUpdate, _flight.FixedSystem)
            .Add(SystemPhase.LateUpdate, new CelestialBodySystem(_bodies))
            .Add(SystemPhase.LateUpdate, _sites)
            .Add(SystemPhase.LateUpdate, new SurfaceAnchorSystem(_bodies))
            .Add(SystemPhase.LateUpdate, _flight.LateSystem);

        _lines = new DebugLines(_origin);
        _orbitDraw = new OrbitDebugDraw(_bodies, _lines);

        // A player begins in the hangar.
        var hangar = options.SmokeFrames == 0 && options.Vehicle != "none" && options.FlyTo <= 0 && options.FlyAt is null && _site is null;

        _session.Grounded = Grounded;
        _showsLoading = hangar || string.Equals(options.Screen, nameof(GameScreen.Loading), StringComparison.OrdinalIgnoreCase);
        _modelLibrary = new ModelLibrary(_vulkan, _uploader, _models, Path.Combine(AppContext.BaseDirectory, options.ModelsDirectory));

        using (var shaders = new ShaderLibrary(_vulkan, Path.Combine(AppContext.BaseDirectory, "Shaders"))) {

            CreateInterface(shaders);
            ShowLoading(0);
            LoadModels();
            CreatePasses(shaders);

        }

        if (hangar) {

            _session.Start(1);

        }

        _debugUi.AddPanel(new FrameTimingPanel(_stats, _profile, _renderer));
        _debugUi.AddPanel(new WorldPanel(_orbitDraw, _camera, _warp, _clock, _weather!));
        _debugUi.AddPanel(new FlightPanel(_flight, _bodies, _scene.Home, _clock));

        _origin.ShiftTo(_camera.Camera.Position);

    }

    // Models the mods have to be fetched for before there is a game to start.
    public static IReadOnlyList<string> MissingModels(GameOptions options) {

        var library = DesignLibrary.Load(Path.Combine(AppContext.BaseDirectory, "data", "design"));
        var system = CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, options.SystemFile)));

        return ModelList.Missing(library, system, Path.Combine(AppContext.BaseDirectory, options.ModelsDirectory));

    }

    private Hangar OpenHangar(string data, string systemFile) {

        (_settings.Vehicle, _settings.Mission) = (_options.Vehicle ?? _settings.Vehicle, _options.Mission ?? (_options.Vehicle is null ? _settings.Mission : ""));

        return new Hangar(_bodies, _settings, data, systemFile) {

            Register = _flight.Register,
            Shows = _flight.Shows,
            Prepare = models => _modelLibrary.Prepare(models.All),
            Stand = Stand,

        };

    }

    // Swaps the vehicle on the pad, and the models of the last one for its own.
    private void Stand(VehicleDefinition vehicle, VehicleModels models, ModelLibrary.Batch batch) {

        var before = _flight.Models?.All ?? [];

        _vulkan.Device.WaitIdle();
        _modelLibrary.Load(batch);
        _session.Stand(vehicle, models);
        _modelLibrary.Unload([.. before.Except(models.All)]);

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

        _camera.Focus(_options.Focus >= 0 ? _options.Focus : _site is not null || _options.SmokeFrames > 0 ? _camera.TargetCount - 1 : _vesselTarget);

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

        Add(new HierarchicalDepth(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames));
        Add(new SurfaceHaze(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames));
        Add(local);
        Add(scattering);
        Add(scattering.CompositePass);

    }

    private void CreatePasses(ShaderLibrary shaders) {

        var shapes = new DebugShapePass(_vulkan.Device, _renderer.SceneRenderPass, _renderer.Frames.SetLayout, shaders, _world, _origin);

        _terrain = new TerrainRenderer(_vulkan.Device, _uploader, _renderer.Hdr, _renderer.ShadowRenderPass, _renderer.Frames.SetLayout, shaders, _bodies, _origin, _options.RenderScale < 1 ? Math.Min(_vulkan.SamplerAnisotropy, 4) : _vulkan.SamplerAnisotropy, Path.Combine(AppContext.BaseDirectory, "data", "textures", "terrain"));

        _terrain.ShowLevels = _options.DebugView == "levels";
        Add(_terrain);
        _meshPass = new MeshPass(_vulkan.Device, _renderer.SceneRenderPass, _renderer.DepthRenderPass, _renderer.ShadowRenderPass, _renderer.Frames.SetLayout, shaders, _world, _origin, _modelLibrary, _flight.Heat, _camera.Camera, _renderer.AdaptiveShading);

        Add(_meshPass);

        var scatterCatalog = ScatterRenderer.LoadCatalog(_terrain, Path.Combine(AppContext.BaseDirectory, "data", "scatter"));

        if (_options.Scatter && scatterCatalog.Bodies.Count > 0) {

            _scatter = new ScatterRenderer(_vulkan, _uploader, shaders, _renderer, _terrain, scatterCatalog, _origin, _camera.Camera, Path.Combine(AppContext.BaseDirectory, _options.ModelsDirectory));
            ScatterPresets.Apply(ScatterPresets.Parse(_options.ScatterQuality), _scatter);
            Add(_scatter);

        }

        _background = new BackgroundPass(_vulkan.Device, _renderer.SceneRenderPass, _renderer.Frames.SetLayout, shaders);
        Add(_background);

        _weather = new WeatherSystem(_bodies, _origin, _options.Weather);
        Add(new OceanWaves(_vulkan.Device, _uploader, shaders, _renderer.Frames, _vulkan.SamplerAnisotropy, _terrain, _weather));
        Add(new OceanSurface(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _terrain, Enum.TryParse<WaterQuality>(_options.WaterQuality, true, out var water) ? water : WaterQuality.High));

        var cloudQuality = CloudQuality.For(_options.CloudQuality);

        _clouds = new CloudRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _weather, _lighting, cloudQuality);
        Add(_clouds);
        Add(_clouds.CompositePass);
        Add(new LightningPass(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames.SetLayout, _weather));
        Add(new SprayPass(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames.SetLayout, _terrain));
        Add(new RainPass(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames.SetLayout, _weather));

        var exhaustCatalog = ExhaustEffectCatalog.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "effects", "exhaust.json"));

        _exhaust = new ExhaustSystem(_flight.Simulation, _bodies, _origin, _lighting.SiteLights, _gasMotions, exhaustCatalog, _flight, _modelLibrary) { Lighting = _lighting };

        if (!string.IsNullOrWhiteSpace(_options.PlumeEffectOverride)) {

            _exhaust.Debug.EffectOverride = _options.PlumeEffectOverride;

        }

        if (!double.IsNaN(_options.PlumeThinningOverride)) {

            _exhaust.Debug.OverrideAtmosphere = true;
            _exhaust.Debug.AtmosphereThinning = (float)Math.Clamp(_options.PlumeThinningOverride, 0.0, 1.0);

        }

        _plumeRenderer = new PlumeRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _exhaust);

        PlumePresets.Apply(PlumePresets.Parse(_options.PlumeQuality), _exhaust);

        _aero = new AeroSystem(_flight.Simulation, _origin, _gasMotions);
        Add(new AeroRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _aero, PlumePresets.Parse(_options.PlumeQuality)));

        _puffs = new PuffSystem(_flight.Simulation, _bodies, _origin, _exhaust);
        _session.Started += _puffs.Clear;

        _smoke = new SmokeTrails(_flight.Simulation, _bodies, _origin, _exhaust, _aero) { Weather = _weather };
        _session.Started += _smoke.Clear;

        _padCloud = new PadCloud(_flight.Simulation, _bodies, _origin);
        _session.Started += _padCloud.Clear;

        var puffRenderer = new PuffRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _puffs);

        var padCloud = new PadCloudRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _padCloud, PlumePresets.Parse(_options.PlumeQuality));

        var smokeTrails = new SmokeTrailRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _smoke);

        var effectQuality = PlumePresets.Parse(_options.PlumeQuality);

        _blast = new BlastCloud(_flight.Simulation, _bodies, _origin, _lighting.SiteLights) { Cells = BlastRenderer.CellsFor(effectQuality) };
        _session.Started += _blast.Clear;
        _puffs?.Cloud = _blast;
        _blazes = new BlazeSystem(_flight.Simulation, _bodies, _origin, _lighting.SiteLights, _blast);
        _session.Started += _blazes.Clear;

        var blast = new BlastRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _blast);

        Add(padCloud);
        Add(blast);
        Add(puffRenderer);
        Add(padCloud.BeyondPass);
        Add(smokeTrails);
        Add(_plumeRenderer.BroadPass);
        Add(_plumeRenderer);
        Add(smokeTrails.FrontPass);
        Add(padCloud.BeforePass);
        Add(padCloud.WaterPass);
        Add(blast.CompositePass);
        Add(new BlazeRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _blazes));
        Add(puffRenderer.FrontPass);

        _craftLights = new CraftLights(_flight.Simulation, _bodies, _origin, _lighting.SiteLights);
        _siteLamps = new SiteLamps(_bodies, _origin, _lighting, _sites.Lamps);
        Add(new SiteLampPass(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames.SetLayout, _siteLamps));
        _plasma = new PlasmaSystem(_flight.Simulation, _origin, _flight, _modelLibrary, _lighting.SiteLights, _gasMotions);

        var windMaps = new WindMaps(_vulkan.Device, shaders, _renderer.Frames, _renderer.ShadowRenderPass, _plasma);
        var plasmaRenderer = new PlasmaRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _plasma, windMaps, PlumePresets.Parse(_options.PlumeQuality));

        windMaps.AddCaster(_meshPass);
        Add(windMaps);
        Add(plasmaRenderer.MarchPass);
        Add(plasmaRenderer);

        // The weather map and state come first: cloud shadows, the sky tables and every scene shader read them.
        var cloudNoise = new CloudNoise(_vulkan.Device, shaders, "CloudNoise", "cloud_noise.comp");
        var cloudShapes = new CloudNoise(_vulkan.Device, shaders, "CloudShapes", "cloud_shapes.comp");

        _weatherRenderer = new WeatherRenderer(_uploader, shaders, _renderer.Frames, cloudNoise, cloudShapes, _weather, _bodies);
        Add(_weatherRenderer);

        var cloudColumns = new CloudColumns(_vulkan.Device, shaders, _renderer.Frames, _weather);

        Add(cloudColumns);
        Add(new SkyCover(_vulkan.Device, shaders, _renderer.Frames, _weather));
        Add(new CloudLight(_vulkan.Device, shaders, _renderer.Frames, _weather, cloudColumns.Grid));

        // Cloud shadows come before the rest of the preparation passes: the aerial perspective table shades its haze with them.
        Add(new CloudShadows(_vulkan.Device, shaders, _renderer.Frames, _weather, cloudQuality));

        _atmosphere = new AtmosphereRenderer(_vulkan.Device, shaders, _renderer.Frames, _bodies, _origin);
        Add(_atmosphere);

        _occlusion = new AmbientOcclusion(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames) { ShowOcclusion = _options.DebugView == "ao" };

        // Upscaling blends frames enough to hide the coarser search.
        if (_options.RenderScale < 1 && !_options.NoTaa) {

            _occlusion.Directions = 2;
            _occlusion.Steps = 5;

        }

        _renderer.Shadows.ShowCascades = _options.DebugView == "cascades";
        AddLightingPasses(shaders);
        Add(_occlusion);

        if (_renderer.AdaptiveShading) {

            Add(new AdaptiveShading(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames));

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
        Add(shapes);
        Add(new DebugLinePass(_vulkan.Device, _renderer.SceneRenderPass, shaders, _lines));
        // Post effects chain in this order, each reading the one before; exposure, bloom and tonemapping read the last.
        _antiAliasing = new TemporalAntiAliasing(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames) { Active = !_options.NoTaa };
        _renderer.Jitter = _antiAliasing;
        Add(_antiAliasing);

        _postEffects = new PostEffects(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _antiAliasing);
        Add(_postEffects);

        _exposure = new ExposureController(_vulkan.Device, shaders, _renderer.Hdr, _lighting) { Automatic = double.IsNaN(_options.Ev100) };
        _bloom = new BloomPass(_vulkan.Device, shaders, _renderer.Hdr);

        var local = new LocalToneMapping(_vulkan.Device, shaders, _renderer.Hdr, _exposure);

        Add(_exposure);
        Add(_bloom);
        Add(local);
        _tonemap = new TonemapPass(_vulkan.Device, _renderer.Swapchain.RenderPass, shaders, _renderer.Hdr, _lighting, _bloom, local) { WhiteBalance = Daylight.WhiteBalance(_bodies), EdgeFilter = _options.NoTaa };
        Add(_tonemap);
        if (_ui is not null) {

            Add(_ui);

        }

        Add(new ImGuiPass(_debugUi.Renderer));

        foreach (var pass in _renderer.Passes) {

            // Spaces are optional, so names pass through a shell unquoted: --disable-pass CloudShadows,Clouds.
            if (_options.DisabledPasses.Contains(pass.Name.Replace(" ", ""), StringComparer.OrdinalIgnoreCase)) {

                pass.Enabled = false;

            }

        }

    }

    private void Add(IRenderPass pass) {

        _renderer.AddPass(pass);
        ShowLoading(ModelsShare + (1 - ModelsShare) * _renderer.Passes.Count / UsualPasses);

    }

    // Reads the models off the main thread, so that the loading screen keeps moving.
    private void LoadModels() {

        var share = 0.0;
        var batch = Task.Run(() => _modelLibrary.Prepare([.. _models.Models], done => Volatile.Write(ref share, done)));

        while (!batch.IsCompleted) {

            ShowLoading(Volatile.Read(ref share) * ModelsShare);
            Thread.Sleep(5);

        }

        _modelLibrary.Load(batch.GetAwaiter().GetResult());
        _flight.Shards = _modelLibrary.ShardOf;

    }

    // Nobody watches a scripted run load, unless it is asked to show that.
    private void ShowLoading(double share) {

        if (_ui is null || !_showsLoading || Stopwatch.GetElapsedTime(_shownAt).TotalSeconds < LoadingFrame) {

            return;

        }

        Glfw.PollEvents();

        var size = _window.FramebufferSize;

        _session.Start(Math.Min(share, 1));
        DrawInterface(size);
        _renderer.Paint(size, _ui);
        _shownAt = Stopwatch.GetTimestamp();

    }

    // Whether no more ground is being made for what the camera sees, and has not been for a few frames.
    private bool Grounded() {

        _calmFrames = _terrain is { JobsInFlight: > 0 } ? 0 : _calmFrames + 1;

        return _calmFrames > CalmFrames;

    }

    private void CreateInterface(ShaderLibrary shaders) {

        if (!_options.Hud) {

            return;

        }

        _ui = new UiPass(_vulkan.Device, _uploader, _renderer.Swapchain.RenderPass, shaders, new TrueTypeFont(File.ReadAllBytes(_options.TextFont)), new TrueTypeFont(File.ReadAllBytes(_options.NumberFont)), InterfaceScale(_window.FramebufferSize));
        _hud = new FlightHud(_ui.Canvas, _session, new HudArt(Path.Combine(AppContext.BaseDirectory, _options.HudDirectory)), _bodies, _origin, _camera.Camera, _input);

        if (_audio is not null) {

            _hud.Tells = _audio.Tell;

        }

    }

    // Screen pixels to a design unit, in steps: every new one means filling all letters again. The hangar's pages need the whole height.
    private double InterfaceScale(int2 pixels) => Math.Max(Math.Round(pixels.Y / UiCanvas.DesignHeight * (_session.Screen is GameScreen.Flight or GameScreen.Map ? _settings.HudScale : Math.Min(_settings.HudScale, 1)) * 24) / 24, 0.4);

    private void DrawInterface(int2 pixels) {

        if (_ui is null || _hud is null || pixels.X <= 0 || pixels.Y <= 0) {

            return;

        }

        var window = _window.Size;

        _ui.SetScale(InterfaceScale(pixels));
        _ui.Canvas.Begin(pixels, _ui.Atlas);
        _hud.CursorScale = window.X > 0 ? pixels.X / (double)window.X : 1;
        _hud.Look();
        _session.BeginDraw();
        _hud.Draw(_clock.UniversalTime);
        _camera.Still = _hud.TakesScroll;

        if (_tonemap is not null) {

            _tonemap.Veil = _hud.Veil;

        }

    }

    // Brings a scripted flight to the moment it is to be seen at.
    private void FlyAhead() {

        var simulation = _flight.Simulation;

        if (simulation.Focus is not { } vessel) {

            return;

        }

        if (_options.Assist || _options.FlyTo > 0 || _options.FlyAt is not null) {

            simulation.Engage(vessel, true);

        }

        if (_options.FlyAt is { } place) {

            FlyInto(simulation, vessel.Vehicle, place);

        }

        while (_clock.UniversalTime < _options.FlyTo) {

            var reached = simulation.FlyTo(Math.Min(_clock.UniversalTime + 1, _options.FlyTo), _clock.FixedDeltaTime);

            if (reached <= _clock.UniversalTime) {

                break;

            }

            _clock.Set(reached);

            foreach (var other in simulation.Vessels) {

                if (_options.FlyWith is { } stage && !other.IsDebris && other.LowestStage == other.HighestStage && other.Vehicle.Stages[other.LowestStage].Data.Id == stage) {

                    simulation.Focus = other;

                }

            }

            if (_options.FlyCatch && simulation.Focus is { } flown && simulation.CanChoose(flown) && simulation.Checks(flown).All) {

                simulation.Choose(flown, CatchChoice.Catch);

            }

        }

        simulation.Blasts.Clear();
        _session.Settle();

        if (_options.HandsOff && simulation.Focus is { } flying) {

            simulation.Engage(flying, false);

        }

        if (Enum.TryParse<FlightView>(_options.View, true, out var view)) {

            for (var i = 0; i < 3 && _session.Views.View != view; i++) {

                _session.Views.Cycle();

            }

        }

    }

    // Lets the plan fly itself, in long leaps where nothing happens, until a phase begins and so many seconds more.
    private void FlyInto(FlightSimulation simulation, VehicleDefinition vehicle, string place) {

        const double Step = 0.04;
        const double Margin = 15;
        const double Longest = 30 * 86_400;
        const double Patience = 180;

        // Seconds a leap takes at most, as the trail on the map is drawn from one to the next.
        const double Leap = 1_800;

        var parts = place.Split('+');
        var phase = vehicle.PhaseIndex(parts[0]);
        var more = parts.Length > 1 ? double.Parse(parts[1], CultureInfo.InvariantCulture) : 0;

        if (phase < 0) {

            throw new ArgumentException($"{vehicle.Id} has no phase '{parts[0]}'. It has {string.Join(", ", vehicle.Data.Phases.Select(p => p.Id))}.");

        }

        var watch = Stopwatch.StartNew();
        var until = double.PositiveInfinity;
        var last = simulation.Time + Longest;
        var told = new Dictionary<int, int>();

        while (simulation.Time < Math.Min(until, last) && watch.Elapsed.TotalSeconds < Patience && simulation.Vessels.Any(v => v.Fate == VesselFate.Flying && v.Phase is not null)) {

            var limit = Math.Min(simulation.WarpLimit - Margin, until);

            if (limit - simulation.Time > Margin && double.IsFinite(simulation.WarpLimit) && simulation.Allows(TimeWarpMode.Rails, 100, out _)) {

                simulation.Coast(Math.Min(simulation.Time + Math.Clamp((limit - simulation.Time) * 0.5, 10, Leap), limit));

            } else {

                simulation.Step(Step, simulation.Time + Step);

            }

            foreach (var flying in simulation.Vessels) {

                if (flying.Phase is { } entered && told.GetValueOrDefault(flying.Id, -1) != flying.Guide.Phase) {

                    told[flying.Id] = flying.Guide.Phase;
                    Log.Info($"T{simulation.Time - (vehicle.Data.Start ?? 0):+0;-0} s ({watch.Elapsed.TotalSeconds:F1} s): {entered.Id}");

                }

            }

            if (double.IsPositiveInfinity(until) && simulation.Vessels.FirstOrDefault(v => v.Guide.Phase == phase && v.Fate == VesselFate.Flying) is { } there) {

                simulation.Focus = there;
                until = simulation.Time + more;

            }

        }

        _clock.Set(simulation.Time);
        Log.Info($"{(double.IsPositiveInfinity(until) ? "Never got to" : "At")} {parts[0]} after {watch.Elapsed.TotalSeconds:F1} s: T{simulation.Time - (vehicle.Data.Start ?? 0):+0;-0} s.");

        foreach (var line in simulation.Log) {

            Log.Info($"Flight: {line}");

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

            if (_tour is not null && smoke && warmupFrames >= 0) {

                RunTour();

                continue;

            }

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

    private void RunTour() {

        if (_tour!.Done) {

            // The last picture is written while a few more frames are drawn.
            if (!_renderer.Capture.IsPending) {

                _window.ShouldClose = true;

            }

        } else {

            var stop = _tour.Current;

            _site = stop.Site;
            _options.CameraPitch = stop.Pitch;
            _options.CameraYaw = stop.Yaw;
            _lighting.SunAzimuthElevation = stop.Sun;
            _camera.Focus(_bodies.Find(stop.Body)!.Index);

            if (_tour.Settle(_terrain is { JobsInFlight: > 0 })) {

                _renderer.Capture.Request(Path.Combine(_options.CaptureDirectory, $"{stop.Name}.png"));
                _tour.Next();

            }

        }

        Glfw.PollEvents();
        Frame(1 / 60.0);

        // The place changes only once the picture of the last one is taken.
        while (_renderer.Capture.IsPending) {

            Frame(1 / 60.0);

        }

    }

    private void BeginSmokeScript() {

        _profile.ResetAllocations();

        if (Enum.TryParse<HangarPage>(_options.Screen, true, out var page)) {

            _session.Page = page;
            _session.EnterHangar();

        } else if (Enum.TryParse<GameScreen>(_options.Screen, true, out var screen)) {

            if (screen == GameScreen.Hangar) {

                _session.EnterHangar();

            }

            _session.Screen = screen;

        }

        _warp.Ask(_options.SmokeWarpRate);

    }

    private void Frame(double realDeltaTime) {

        _input.UiWantsMouse = _debugUi.Visible && _debugUi.WantsMouse;
        _input.UiWantsKeyboard = _debugUi.Visible && _debugUi.WantsKeyboard;
        _input.BeginFrame();

        TapKeys(realDeltaTime);
        HandleShortcuts();
        _session.HandleKeys(_input, realDeltaTime);

        RunFlightScript();
        RunMishaps();

        var t0 = Stopwatch.GetTimestamp();
        var a0 = GC.GetAllocatedBytesForCurrentThread();

        _warp.Update(_clock.UniversalTime, realDeltaTime);

        var steps = _clock.Advance(realDeltaTime, _warp.Limit);

        _systems.Run(SystemPhase.Update, _world, _clock.FrameTime);

        for (var i = 0; i < steps; i++) {

            if (i >= _clock.MaxStepsPerFrame && Stopwatch.GetElapsedTime(t0).TotalMilliseconds > SimulationBudget) {

                _clock.Skip();

                break;

            }

            _systems.Run(SystemPhase.FixedUpdate, _world, _clock.NextFixedStep());

        }

        _systems.Run(SystemPhase.LateUpdate, _world, _clock.FrameTime);
        _session.Update(realDeltaTime);

        _camera.Locked = _session.Filming;
        _camera.Update(_world, realDeltaTime, _clock.UniversalTime);

        var apart = PlaceCamera(realDeltaTime);

        _origin.Update(apart ? _camera.Camera.Position : _camera.TargetPosition);

        _lines.Clear();

        if (_debugUi.Visible) {

            _orbitDraw.Draw();

        }

        var t1 = Stopwatch.GetTimestamp();
        var a1 = GC.GetAllocatedBytesForCurrentThread();

        DrawInterface(_window.FramebufferSize);
        _debugUi.BuildFrame();
        _window.ShouldClose |= _session.Quit;

        var t2 = Stopwatch.GetTimestamp();
        var a2 = GC.GetAllocatedBytesForCurrentThread();

        var capturing = _renderer.Capture.IsPending;
        var excluded = capturing || _profileAfterCapture;

        _profileAfterCapture = capturing;

        var size = _window.FramebufferSize;
        var aspect = size.Y > 0 ? (float)size.X / size.Y : 1.0f;

        _lighting.SunOverride = _session.FilmShare > 0 ? _session.Film.SunAt(_clock.UniversalTime, _session.FilmShare) : null;
        _lighting.Update(_bodies, _clock.UniversalTime, _camera.Camera.Position);
        _weather?.Update(_camera.Camera.Position, _clock.UniversalTime, SpaceMath.ToDouble(_lighting.SunIlluminance));
        _renderer.Shadows.GroundStamp = _lighting.OccluderGlow[0].X > 0 ? 0 : _terrain?.GroundStamp ?? 0;
        _renderer.Shadows.Movers.Clear();

        foreach (var vessel in _flight.Simulation.Vessels) {

            var reach = vessel.Vehicle.Height;
            var speed = vessel.Environment.AirVelocity.Length() + vessel.AngularVelocity.Length() * reach;

            _renderer.Shadows.Movers.Add((_origin.ToLocal(vessel.CenterOfMass), (float)reach, (float)(speed * _clock.FrameTime.DeltaTime)));

            if (_weather?.Body is not null) {

                _weather.Wake.Follow(vessel.Id, _weather.ToBody(vessel.CenterOfMass), vessel.Environment.GroundAltitude, vessel.Environment.AirSpeed, WakeWidth, _weather.Time);

            }

        }

        foreach (var (position, moved) in _sites.Moving) {

            _renderer.Shadows.Movers.Add((_origin.ToLocal(position), PadPartReach, (float)moved));

        }

        // Trees fall for a while after the blast has gone by.
        foreach (var scar in _flight.Simulation.Scars) {

            if (_clock.UniversalTime - scar.Time < scar.Radius * 0.01 + 5) {

                _renderer.Shadows.Movers.Add((_origin.ToLocal(_bodies.BodyFixedToWorld(scar.Body, scar.Position, _clock.UniversalTime).Position), (float)(scar.Radius * 3), 1));

            }

        }

        _lighting.SiteLights.Clear();
        _weather?.AddLightningLights(_lighting.SiteLights);
        _gasMotions.Begin();
        _exhaust?.Update(_clock.FrameTime.DeltaTime, _clock.UniversalTime, _camera.Camera.Position, _camera.Camera.VerticalFov);
        _plasma?.Update(_clock.FrameTime.DeltaTime);
        _craftLights?.Update(_clock.UniversalTime);

        if (_blast is not null && _blazes is not null) {

            if (_flight.Vehicle is { } flown && _flight.Models is { } drawn && _session.Screen == GameScreen.Flight) {

                _modelLibrary.Shatter(flown, drawn.Stages);

            }

            _blast.Wind = _blazes.Wind = _weather?.Wind ?? default;
            _blast.Update(_clock.FrameTime.DeltaTime, _clock.UniversalTime, _camera.Camera.Position);
            _blazes.Update(_clock.FrameTime.DeltaTime, _clock.UniversalTime, _camera.Camera.Position);

        }

        _siteLamps?.Update(_camera.Camera.Position, _clock.UniversalTime);

        if (_weather is not null) {

            _flight.Simulation.Wind = new double3(_weather.Wind.X, _weather.Wind.Y, _weather.Wind.Z);

        }

        if (_audio is not null && (_options.SmokeFrames == 0 || !double.IsNaN(_scriptSeconds))) {

            _audio.Weather = _weather;
            _audio.Follows = _camera.TargetIndex == _vesselTarget && !_session.Filming;
            _audio.Update(_camera.Camera, realDeltaTime);

        }

        if (_puffs is not null) {

            _puffs.Air = _weather?.Column ?? default;
            _puffs.Wind = _weather?.Wind ?? default;
            _puffs.KeyDirection = _lighting.KeyDirection;
            _puffs.Update(_clock.FrameTime.DeltaTime, _clock.UniversalTime, _camera.Camera.Position);

        }

        _smoke?.Update(_clock.UniversalTime, _camera.Camera.Position);

        if (_padCloud is not null) {

            _padCloud.Wind = _weather?.Wind ?? default;
            _padCloud.Update(_clock.FrameTime.DeltaTime, _clock.UniversalTime, _camera.Camera.Position);

        }

        if (_aero is not null) {

            _aero.Air = _weather?.Column ?? default;
            _aero.Update(_clock.UniversalTime);
            _postEffects!.Shocks = _aero.Shocks;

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
            _scatter.Weather = _weather;

        }

        _atmosphere?.Update(_camera.Camera.Position, _clock.UniversalTime);
        _weatherRenderer?.Update(_camera.Camera.Position);

        _postEffects!.SuspendBlur = _warp.Rate > 1;

        if (_clouds is not null) {

            var frameTime = _clock.FrameTime;

            _clouds.GroundBody = _terrain is null ? -1 : _terrain.SlotOf(_bodies.DominantBodyAt(_camera.Camera.Position, _clock.UniversalTime));
            _clouds.WarpRate = frameTime.RealDeltaTime > 0 ? frameTime.DeltaTime / frameTime.RealDeltaTime : 1;

        }

        _exposure!.Settling = _session.Filming && _session.Hidden;
        _governor?.Update(realDeltaTime);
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
    // Returns whether it is somewhere of its own, away from what it looks at.
    private bool PlaceCamera(double realSeconds) {

        var apart = AimCamera(realSeconds);

        if (_site is not null || !_glide.Update(_camera, _session.Views.Seen, _session.Filming, _session.Hidden, realSeconds, _clock.UniversalTime)) {

            return apart;

        }

        var camera = _camera.Camera;
        var time = _clock.UniversalTime;
        var body = _bodies.DominantBodyAt(camera.Position, time);
        var altitude = _bodies.SurfaceAltitude(body.Index, camera.Position, time);

        // The way may lead through a hill.
        if (altitude < CameraClearance) {

            camera.Position += double3.Normalize(camera.Position - _bodies.StateAt(body.Index, time).Position) * (CameraClearance - altitude);
            _glide.Keep(camera, time);

        }

        return true;

    }

    private bool AimCamera(double realSeconds) {

        var camera = _camera.Camera;
        var time = _clock.UniversalTime;
        var body = _bodies.DominantBodyAt(_camera.TargetPosition, time);
        var center = _bodies.StateAt(body.Index, time).Position;

        camera.VerticalFov = FlightCameras.ChaseFov;

        if (_session.Filming) {

            _session.Film.Place(camera, time);

            return true;

        }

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

            return true;

        }

        if (_camera.TargetIndex == _vesselTarget && _session.Views.Apply(_camera, _camera.TargetPosition, _flight.Watching, time)) {

            return true;

        }

        if (_camera.IsFree) {

            return false;

        }

        _camera.Rig.Yaw += _options.CameraTurn * _options.CaptureFrameSeconds * Math.PI / 180;

        // Beside the hangar's drawings rather than behind them.
        if (_session.InHangar) {

            var size = _window.FramebufferSize;
            var across = Math.Tan(camera.VerticalFov / 2) * size.X / Math.Max(size.Y, 1);

            camera.Position -= camera.Rotation * double3.UnitX * (_camera.Rig.Distance * across * HangarAside);

        }

        var altitude = _bodies.SurfaceAltitude(body.Index, camera.Position, time);

        if (altitude < CameraClearance) {

            var radial = double3.Normalize(camera.Position - center);

            camera.Position += radial * (CameraClearance - altitude);
            camera.Rotation = OrbitCameraRig.LookRotation(double3.Normalize(_camera.TargetPosition - camera.Position), radial);

        }

        return false;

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

    private void RunMishaps() {

        // Not before the pictures start.
        if (_options.SmokeFrames > 0 && double.IsNaN(_scriptSeconds)) {

            return;

        }

        _failFrom = double.IsNaN(_failFrom) ? _clock.UniversalTime : _failFrom;

        var seconds = double.IsNaN(_scriptSeconds) ? _clock.UniversalTime - _failFrom : _scriptSeconds;

        while (_mishaps < _options.Mishaps.Length && _flight.Simulation.Focus is { } vessel && seconds >= _options.Mishaps[_mishaps].Seconds) {

            _flight.Simulation.Cause(vessel, _options.Mishaps[_mishaps++].Mishap);

        }

    }

    // Taps the keys given by --press, counting captured seconds from the start of the scripted run.
    private void TapKeys(double realSeconds) {

        if (double.IsNaN(_scriptSeconds)) {

            return;

        }

        _tapSeconds += realSeconds;
        _input.Release();

        while (_tapped < _options.Presses.Length && _tapSeconds >= _options.Presses[_tapped].Seconds) {

            var press = _options.Presses[_tapped++];

            if (press.Point is { } point) {

                _input.Point(point, press.Click);

                continue;

            }

            _input.Tap(press.Key);

        }

    }

    private void HandleShortcuts() {

        if (_input.WasPressedRaw(GlfwKey.F3)) {

            _debugUi.Visible = !_debugUi.Visible;

        }

        if (_input.WasPressedRaw(GlfwKey.F12)) {

            CaptureNow();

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
        Log.Info($"Smoke: weather {_weather?.Temperature:F1} C, humidity {_weather?.Humidity:P0}, wind {_weather?.Wind.Length():F1} m/s, cloud {_weather?.Probe.Overhead.X:P0}, rain {_weather?.Rain:F2}, base {_weather?.Probe.Overhead.Z:F0} m, top {_weather?.Probe.Overhead.W:F0} m, hurricanes {_weather?.Storms.Count(s => s.Centre.W > 0.2f)}");

        for (var i = 0; i < _renderer.Passes.Count && i < GpuProfiler.MaxScopes; i++) {

            if (profiler.AverageScopeMs(i) >= 0.01) {

                Log.Info($"Smoke: GPU   {_renderer.Passes[i].Name}: {profiler.AverageScopeMs(i):F3} ms");

            }

        }

        Log.Info($"Smoke: exposure EV100 {_lighting.Ev100:F2}, measured {_exposure?.MeasuredLuminance:G3} cd/m2");
        Log.Info($"Smoke: {_renderer.FramesRendered} frames presented, {_renderer.Capture.CapturesWritten} captures, {_lines.Count} line vertices ({_lines.Dropped} dropped)");

    }

    public void Dispose() {

        _audio?.Dispose();
        _renderer.Dispose();
        _flight.Dispose();
        _modelLibrary.Dispose();
        _uploader.Dispose();
        _debugUi.Dispose();
        _vulkan.Dispose();

        _input.Dispose();
        _window.Dispose();

        Glfw.Terminate();

    }

}
