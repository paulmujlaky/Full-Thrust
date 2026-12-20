using System.Globalization;
using Brutal.Logging;
using FullThrust.Game;
using Microsoft.Extensions.Logging;

LogSystem.Initialize(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Information));

var options = new GameOptions {

    Validation = !args.Contains("--no-validation"),
    VSync = !args.Contains("--no-vsync"),
    Overlay = !args.Contains("--no-overlay"),
    Scatter = !args.Contains("--no-scatter"),

};

string? Value(string name) {

    var index = Array.IndexOf(args, name);

    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;

}

double Number(string name, double fallback) => Value(name) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : fallback;

// A hex mask of logical processors; FFFF0000 keeps the dev box off its unstable P-cores (README, Running).
if (Value("--affinity") is { } affinity) {

    System.Diagnostics.Process.GetCurrentProcess().ProcessorAffinity = (nint)Convert.ToInt64(affinity, 16);

}

options.SmokeFrames = (int)Number("--frames", 0);

if (Value("--window")?.Split('x') is [var width, var height]) {

    options.WindowSize = new Brutal.Numerics.int2(int.Parse(width, CultureInfo.InvariantCulture), int.Parse(height, CultureInfo.InvariantCulture));

}

options.SmokeWarpRate = Number("--warp", 1);
options.CaptureEvery = (int)Number("--capture-every", 0);
options.CaptureLast = args.Contains("--capture-last");
options.CaptureTail = (int)Number("--capture-tail", 0);
var captureFps = Number("--capture-fps", 0);

if (captureFps > 0 && double.IsFinite(captureFps)) {

    options.CaptureFrameSeconds = 1 / captureFps;

}
options.Focus = (int)Number("--focus", -1);
options.CameraDistance = Number("--camera-distance", 0);
options.CaptureDirectory = Value("--capture-dir") ?? options.CaptureDirectory;
options.CameraPitch = Number("--camera-pitch", double.NaN);
options.CameraYaw = Number("--camera-yaw", double.NaN);
options.TimeScale = Number("--time-scale", 1);
options.StartTime = Number("--ut", 0);
options.DebugView = Value("--debug-view");
options.Vehicle = Value("--vehicle") ?? options.Vehicle;
options.CameraLift = Number("--camera-lift", 0);
options.Deploy = Value("--deploy")?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];
options.StageTimes = Value("--stage-at")?.Split(',').Select(t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray() ?? [];
options.DisabledPasses = Value("--disable-pass")?.Replace(" ", "").Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];
options.Ev100 = Number("--ev100", double.NaN);
options.Sun = Value("--sun");
options.Moon = Value("--moon");

// --quality stands in for each quality flag not given, and sets the render scale unless --render-scale does.
var quality = Value("--quality") ?? GameOptions.DefaultQuality;

options.LightingQuality = Value("--lighting-quality") ?? quality;
options.WaterQuality = Value("--water-quality") ?? quality;
options.CloudQuality = Value("--cloud-quality") ?? quality;
options.ScatterQuality = Value("--scatter-quality") ?? quality;
options.PlumeQuality = Value("--plume-quality") ?? quality;
options.PlumeEffectOverride = Value("--plume-effect");
options.PlumeThinningOverride = Number("--plume-thinning", double.NaN);
options.RenderScale = (float)Number("--render-scale", GameOptions.RenderScaleFor(quality));

options.NoTaa = args.Contains("--no-taa");
options.CameraSite = Value("--camera-site");
options.CameraSpeed = Number("--camera-speed", 0);
options.CameraClimb = Number("--camera-climb", 1);
options.CameraTurn = Number("--camera-turn", 0);
options.CameraHold = (int)Number("--camera-hold", 1);
options.WarmupFrames = (int)Number("--warmup-frames", 0);
options.StormIntensity = (float)Number("--storm-intensity", 1);
options.Weather = FullThrust.Core.Atmosphere.Weather.WeatherSettings.Parse(Value("--weather"), Value("--weather-seed"), Value("--weather-hours"), Value("--weather-biome"), Value("--weather-storm"));

using var game = new GameApp(options);

game.Run();
