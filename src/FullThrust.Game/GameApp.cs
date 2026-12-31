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

    public int2 WindowSize;

    public bool Validation;

    // The flight display; scripted runs leave it out unless asked, so their pictures show the scene alone.
    public bool Hud;

    // low, medium or high. High is the full look; medium renders at two thirds scale and trades a little detail for about half the GPU time.
    public const string DefaultQuality = "medium";

    public string Quality = DefaultQuality;

    // Share of the window's width and height the scene renders at before temporal anti-aliasing upscales it.
    public float RenderScale => Quality.ToLowerInvariant() switch {

        "high" => 1.0f,
        "low" => 0.5f,
        _ => 0.67f,

    };

    // Ids of the vehicle and mission to start with, in place of the last ones flown; "none" leaves the pad empty.
    public string? Vehicle;
    public string? Mission;

    // A phase of the plan by its id, and seconds into it after a plus, flown to before the first frame.
    public string? FlyAt;

    // What goes wrong, and so many seconds after the start.
    public (double Seconds, Mishap Mishap)[] Mishaps = [];

    // chase, onboard or ground, and a screen to open at the start.
    public string? View;
    public string? Screen;

    // Scripted runs: keys tapped at these seconds, or where the mouse goes then and whether it clicks there.
    public (double Seconds, GlfwKey Key, double2? Point, bool Click)[] Presses = [];

    // "latitude,longitude,height" pins the camera above that place, on the Earth or a body named after them.
    public string? CameraSite;

    public double CameraDistance;

    // Metres up the vessel's axis from its centre of mass that the camera looks at.
    public double CameraLift;

    public double CameraPitch = double.NaN;
    public double CameraYaw = double.NaN;

    // "azimuth,elevation" in degrees relative to the local horizon.
    public string? Sun;

    // Seed and hour of the weather.
    public WeatherSettings Weather = new();

    // Render passes switched off by name at start, for isolating what a pass contributes.
    public string[] DisabledPasses = [];

    // Pictures a scripted run takes before it exits, and seconds between them; none for a game to play.
    public int Frames;
    public double FrameStep;

    public string CaptureDirectory = Path.Combine("captures", "run");

    public string SystemFile = Path.Combine("data", "celestial", "earth-moon.json");
    public string ModelsDirectory = Path.Combine("data", "models");
    public string HudDirectory = Path.Combine("data", "hud");

    // For words and for numbers.
    public string TextFont = Path.Combine(AppContext.BaseDirectory, "data", "fonts", "FullThrust.ttf");
    public string NumberFont = Path.Combine(AppContext.BaseDirectory, "data", "fonts", "JetBrainsMono-SemiBold.ttf");

}
public sealed partial class GameApp : IDisposable {

    private static readonly LogCategory Log = LogCategory.Make("Game");

    // Milliseconds of GPU time a frame may take before the render scale gives way, which leaves 60 frames a second some room.
    private const double GpuTarget = 14;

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
    private readonly Display _display;

    private readonly VulkanContext _vulkan;
    private readonly Renderer _renderer;
    private readonly ResolutionGovernor? _governor;

    // What the quality and the player's resolution ask of the renderer.
    private float _renderScale;

    private readonly SceneLighting _lighting = new();
    private readonly DebugUi _debugUi;
    private readonly GpuUploader _uploader;
    private readonly ModelLibrary _modelLibrary;
    private TerrainRenderer? _terrain;
    private MeshPass? _meshPass;
    private ScatterRenderer? _scatter;
    private AmbientOcclusion? _occlusion;
    private LocalIllumination? _localLight;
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
    private int _tapped;

    private readonly FrameStats _stats = new();

    // Latitude and longitude in degrees and metres above the ground, from --camera-site.
    private readonly double3? _site;

    private readonly SiteScene _sites;

    private double _scriptSeconds = double.NaN;
    private double _failFrom = double.NaN;
    private int _mishaps;

    public GameApp(GameOptions options) {

        _options = options;

        if (options.CameraSite?.Split(',') is [var latitude, var longitude, var height, ..]) {

            _site = new double3(double.Parse(latitude, CultureInfo.InvariantCulture), double.Parse(longitude, CultureInfo.InvariantCulture), double.Parse(height, CultureInfo.InvariantCulture));

        }

        _clock = new SimulationClock(_warp);
        _world.Reserve(ReservedEntities);

        var system = CelestialSystemLoader.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, options.SystemFile)));

        _bodies = CelestialSystemLoader.Build(system, new KeplerPropagator());

        if (!Glfw.Init()) {

            throw new InvalidOperationException("Failed to initialise GLFW.");

        }

        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
        Glfw.WindowHint(GlfwWindowHint.Resizable, Glfw.Constants.GLFW_TRUE);

        // Scripted runs render to a hidden window so captures never take over the desktop.
        if (options.Frames > 0) {

            Glfw.WindowHint(GlfwWindowHint.Visible, Glfw.Constants.GLFW_FALSE);
            Glfw.WindowHint(GlfwWindowHint.FocusOnShow, Glfw.Constants.GLFW_FALSE);

        }

        _window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = "Full Thrust", Size = options.WindowSize });
        _input = new InputState(_window);
        _actions = new ActionMap(_input);

        // Scripted runs repeat exactly, whatever the player has set.
        _settings = options.Frames > 0 ? new GameSettings { Scripted = true, Failures = FailureRate.Off } : GameSettings.Load();
        _settings.Apply(_actions);
        _display = new Display(_window);
        _display.Apply(_settings);

        _vulkan = new VulkanContext(_window, options.Validation);

        if (options.Sun?.Split(',') is [var azimuth, var elevation]) {

            _lighting.SunAzimuthElevation = new float2(float.Parse(azimuth, CultureInfo.InvariantCulture), float.Parse(elevation, CultureInfo.InvariantCulture));

        }

        VulkanContext.SetRenderScale(options.RenderScale);
        _renderScale = options.RenderScale * _display.Share;
        _renderer = new Renderer(_vulkan, _window.FramebufferSize, options.Frames == 0, _lighting, _renderScale, options.RenderScale < 1);
        _governor = options.Frames == 0 && options.RenderScale < 1 ? new ResolutionGovernor(_renderer, GpuTarget) : null;
        _debugUi = new DebugUi(_window, _vulkan, _renderer.Swapchain, options.NumberFont);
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

            var vehicle = options.Frames > 0 && _hangar.Made.Problems.Count == 0 ? _hangar.Ripen() : VehicleDefinition.Build(_hangar.Made.Data);

            // A flight that has to start at a time of its own counts everything else from there.
            if (vehicle.Data.Start is { } start) {

                _clock.Set(start);

            }

            _flight.Spawn(vehicle, _flight.Register(vehicle), _scene.Home, _clock.UniversalTime);

        }

        _camera = new CameraController(_input, new Camera(), _bodies);

        AddCameraTargets();

        _glide = new CameraGlide(_flight, _bodies);
        _session = new FlightSession(_flight, _hangar, _bodies, _scene.Home, _clock, _warp, _camera, _vesselTarget, _actions, _settings) { Display = _display };

        if (options.Frames == 0) {

            _audio = AudioSystem.Start(_session, _bodies, _clock, _warp);

        }

        if (options.Frames == 0) {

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

        // A player begins in the hangar.
        var hangar = options.Frames == 0 && options.Vehicle != "none" && options.FlyAt is null && _site is null;

        _session.Grounded = Grounded;
        _showsLoading = hangar;
        _modelLibrary = new ModelLibrary(_vulkan, _uploader, _models, Path.Combine(AppContext.BaseDirectory, options.ModelsDirectory));

        using (var shaders = new ShaderLibrary(_vulkan, Path.Combine(AppContext.BaseDirectory, "Shaders"))) {

            CreateInterface(shaders);
            ShowLoading(0);
            LoadModels();
            CreatePasses(shaders);

        }

        var shop = new Workshop(_world, _bodies, _clock, _models, _modelLibrary, _vulkan, _flight,_hangar.Library, new PartPictures(Path.Combine(AppContext.BaseDirectory, options.ModelsDirectory)));

        _session.Shop = (shop, _camera.TargetCount);
        _camera.AddTarget(new CameraTarget { Label = "Workshop", Entity = shop.Focus, DefaultDistance = 60, MinDistance = 6, LocalUp = true });

        if (hangar) {

            _session.Start(1);

        }

        _debugUi.Panel = new DebugPanel(_stats, _renderer, _flight, _scene.Home, _clock, _camera);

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

        _camera.Focus(_options.CameraSite?.Split(',') is [_, _, _, var name] ? _bodies.Find(name)!.Index : _site is not null || _options.Vehicle == "none" ? _camera.TargetCount - 1 : _vesselTarget);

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

        var local = _localLight = new LocalIllumination(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _lighting);
        var scattering = new LightScattering(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames);

        LightingPresets.Apply(LightingPresets.Parse(_options.Quality), _renderer.Shadows, local, scattering);

        Add(new HierarchicalDepth(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames));
        Add(new SurfaceHaze(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames));
        Add(local);
        Add(scattering);
        Add(scattering.CompositePass);

    }

    private void CreatePasses(ShaderLibrary shaders) {

        // Making ground takes half the cores and leaves the rest to the frame; a scripted run has nothing else to do.
        var threads = _options.Frames > 0 ? Math.Max(Environment.ProcessorCount - 2, 1) : Math.Clamp(Environment.ProcessorCount / 2 - 1, 1, 8);

        _terrain = new TerrainRenderer(_vulkan.Device, _uploader, _renderer.Hdr, _renderer.ShadowRenderPass, _renderer.Frames.SetLayout, shaders, _bodies, _origin, _options.RenderScale < 1 ? Math.Min(_vulkan.SamplerAnisotropy, 4) : _vulkan.SamplerAnisotropy, Path.Combine(AppContext.BaseDirectory, "data", "textures", "terrain"), threads);

        Add(_terrain);
        _meshPass = new MeshPass(_vulkan.Device, _renderer.SceneRenderPass, _renderer.DepthRenderPass, _renderer.ShadowRenderPass, _renderer.Frames.SetLayout, shaders, _world, _origin, _modelLibrary, _flight.Heat, _camera.Camera, _renderer.AdaptiveShading);

        Add(_meshPass);

        var scatterCatalog = ScatterRenderer.LoadCatalog(_terrain, Path.Combine(AppContext.BaseDirectory, "data", "scatter"));

        if (scatterCatalog.Bodies.Count > 0) {

            _scatter = new ScatterRenderer(_vulkan, _uploader, shaders, _renderer, _terrain, scatterCatalog, _origin, _camera.Camera, Path.Combine(AppContext.BaseDirectory, _options.ModelsDirectory));
            ScatterPresets.Apply(ScatterPresets.Parse(_options.Quality), _scatter);
            Add(_scatter);

        }

        _background = new BackgroundPass(_vulkan.Device, _renderer.SceneRenderPass, _renderer.Frames.SetLayout, shaders);
        Add(_background);

        _weather = new WeatherSystem(_bodies, _origin, _options.Weather);
        Add(new OceanWaves(_vulkan.Device, _uploader, shaders, _renderer.Frames, _vulkan.SamplerAnisotropy, _terrain, _weather));
        Add(new OceanSurface(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _terrain, Enum.TryParse<WaterQuality>(_options.Quality, true, out var water) ? water : WaterQuality.High));

        var cloudQuality = CloudQuality.For(_options.Quality);

        _clouds = new CloudRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _weather, _lighting, cloudQuality);
        Add(_clouds);
        Add(_clouds.CompositePass);
        Add(new LightningPass(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames.SetLayout, _weather));
        Add(new SprayPass(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames.SetLayout, _terrain));
        Add(new RainPass(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames.SetLayout, _weather));

        var exhaustCatalog = ExhaustEffectCatalog.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "effects", "exhaust.json"));

        _exhaust = new ExhaustSystem(_flight.Simulation, _bodies, _origin, _lighting.SiteLights, _gasMotions, exhaustCatalog, _flight, _modelLibrary) { Lighting = _lighting };

        _plumeRenderer = new PlumeRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _exhaust);

        PlumePresets.Apply(PlumePresets.Parse(_options.Quality), _exhaust);

        _aero = new AeroSystem(_flight.Simulation, _origin, _gasMotions);
        Add(new AeroRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _aero, PlumePresets.Parse(_options.Quality)));

        _puffs = new PuffSystem(_flight.Simulation, _bodies, _origin, _exhaust);
        _session.Started += _puffs.Clear;

        _smoke = new SmokeTrails(_flight.Simulation, _bodies, _origin, _exhaust, _aero) { Weather = _weather };
        _session.Started += _smoke.Clear;

        _padCloud = new PadCloud(_flight.Simulation, _bodies, _origin);
        _session.Started += _padCloud.Clear;

        var puffRenderer = new PuffRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _puffs);

        var padCloud = new PadCloudRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _padCloud, PlumePresets.Parse(_options.Quality));

        var smokeTrails = new SmokeTrailRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _smoke);

        var effectQuality = PlumePresets.Parse(_options.Quality);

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
        var plasmaRenderer = new PlasmaRenderer(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _plasma, windMaps, PlumePresets.Parse(_options.Quality));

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

        _occlusion = new AmbientOcclusion(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames);

        // Upscaling blends frames enough to hide the coarser search.
        if (_options.RenderScale < 1) {

            _occlusion.Directions = 2;
            _occlusion.Steps = 5;

        }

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

        // Post effects chain in this order, each reading the one before; exposure, bloom and tonemapping read the last.
        _antiAliasing = new TemporalAntiAliasing(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames);
        _renderer.Jitter = _antiAliasing;
        Add(_antiAliasing);

        _postEffects = new PostEffects(_vulkan.Device, shaders, _renderer.Hdr, _renderer.Frames, _antiAliasing);
        Add(_postEffects);

        _exposure = new ExposureController(_vulkan.Device, shaders, _renderer.Hdr, _lighting);
        _bloom = new BloomPass(_vulkan.Device, shaders, _renderer.Hdr);

        var local = new LocalToneMapping(_vulkan.Device, shaders, _renderer.Hdr, _exposure);

        Add(_exposure);
        Add(_bloom);
        Add(local);
        _tonemap = new TonemapPass(_vulkan.Device, _renderer.Swapchain.RenderPass, shaders, _renderer.Hdr, _lighting, _bloom, local) { WhiteBalance = Daylight.WhiteBalance(_bodies) };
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

        if (_session.Shop.Hall?.Pictures.Take() is { } sheet) {

            _ui.Show(sheet.Pixels, sheet.Width, sheet.Height);

        }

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

    private void CaptureNow() {

        _renderer.Capture.Request(Path.Combine(_options.CaptureDirectory, $"capture-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png"));

    }

    private void Frame(double realDeltaTime) {

        _input.UiWantsMouse = _debugUi.Visible && _debugUi.WantsMouse;
        _input.UiWantsKeyboard = _debugUi.Visible && _debugUi.WantsKeyboard;
        _input.BeginFrame();

        TapKeys();
        HandleShortcuts();
        _session.HandleKeys(_input, realDeltaTime);

        RunMishaps();

        var t0 = Stopwatch.GetTimestamp();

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

        DrawInterface(_window.FramebufferSize);
        _debugUi.BuildFrame();
        _window.ShouldClose |= _session.Quit;

        var size = _window.FramebufferSize;
        var aspect = size.Y > 0 ? (float)size.X / size.Y : 1.0f;

        _lighting.SunOverride = _session.Building ? _session.Shop.Hall.Sun : _session.FilmShare > 0 ? _session.Film.SunAt(_clock.UniversalTime, _session.FilmShare) : null;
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

        if (_session.Building) {

            _renderer.Shadows.Movers.Add((_origin.ToLocal(_session.Shop.Hall.ToWorld(double3.Zero)), (float)Math.Max(_session.Shop.Hall.Height, PadPartReach) * 1.5f, 1));

        }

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

        if (_audio is not null) {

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

        _exposure!.Settling = _settling || _session.Hidden;
        _localLight!.Settling = _session.Hidden;
        FollowDisplay();
        _governor?.Update(realDeltaTime);
        _renderer.Render(size, _camera.Camera.ViewMatrix(_origin), _camera.Camera.ProjectionMatrix(aspect));
        _debugUi.EndFrame();

        _input.EndFrame();

    }

    // Another resolution over the whole screen only changes what the scene is drawn at.
    private void FollowDisplay() {

        var scale = _options.RenderScale * _display.Share;

        if (scale == _renderScale) {

            return;

        }

        _renderScale = scale;
        _renderer.Rescale(scale);
        _governor?.Reset();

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

            var ground = body.Terrain?.GroundHeight(direction) ?? 0;

            camera.Position = _bodies.BodyFixedToWorld(body.Index, direction * (body.Radius + ground + site.Z), time).Position;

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

        // Beside the hangar's drawings rather than behind them.
        if (_session.InHangar) {

            var size = _window.FramebufferSize;
            var across = Math.Tan(camera.VerticalFov / 2) * size.X / Math.Max(size.Y, 1);

            camera.Position -= camera.Rotation * double3.UnitX * (_camera.Rig.Distance * across * (_session.Building ? FlightHud.BuildAside : HangarAside));

        }

        var altitude = _bodies.SurfaceAltitude(body.Index, camera.Position, time);

        if (altitude < CameraClearance) {

            var radial = double3.Normalize(camera.Position - center);

            camera.Position += radial * (CameraClearance - altitude);
            camera.Rotation = OrbitCameraRig.LookRotation(double3.Normalize(_camera.TargetPosition - camera.Position), radial);

        }

        return false;

    }

    private void RunMishaps() {

        // Not before the pictures start.
        if (_options.Frames > 0 && double.IsNaN(_scriptSeconds)) {

            return;

        }

        _failFrom = double.IsNaN(_failFrom) ? _clock.UniversalTime : _failFrom;

        var seconds = double.IsNaN(_scriptSeconds) ? _clock.UniversalTime - _failFrom : _scriptSeconds;

        while (_mishaps < _options.Mishaps.Length && _flight.Simulation.Focus is { } vessel && seconds >= _options.Mishaps[_mishaps].Seconds) {

            _flight.Simulation.Cause(vessel, _options.Mishaps[_mishaps++].Mishap);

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

    public void Run() {

        Log.Info($"Started in {(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds:F1} s");

        Task.Run(DerivedCache.Sweep);

        if (_options.Frames > 0) {

            RunCapture();

            return;

        }

        var last = Stopwatch.GetTimestamp();

        while (!_window.ShouldClose) {

            Glfw.PollEvents();

            var now = Stopwatch.GetTimestamp();
            var frameSeconds = Math.Min(Stopwatch.GetElapsedTime(last, now).TotalSeconds, 0.25);

            last = now;

            Frame(frameSeconds);
            _stats.EndFrame(frameSeconds);

        }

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
