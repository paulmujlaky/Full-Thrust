using System.Globalization;
using Brutal.Logging;
using FullThrust.Game;
using Microsoft.Extensions.Logging;

LogSystem.Initialize(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Information));

var options = new GameOptions {

    Validation = !args.Contains("--no-validation"),
    VSync = !args.Contains("--no-vsync"),
    Overlay = args.Contains("--overlay"),
    Hud = args.Contains("--hud") || !args.Contains("--no-hud") && !args.Contains("--frames"),
    FlyCatch = args.Contains("--fly-catch"),
    HandsOff = args.Contains("--hands-off"),
    Assist = args.Contains("--assist"),
    Scatter = !args.Contains("--no-scatter"),

};

string? Value(string name) {

    var index = Array.IndexOf(args, name);

    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;

}

double Number(string name, double fallback) => Value(name) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : fallback;

// A hex mask of logical processors; FFFF0000 keeps the dev box off its unstable P-cores (README, Running).
if (Value("--affinity") is { } affinity && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())) {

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
options.CaptureAudio = Value("--capture-audio");
options.CameraPitch = Number("--camera-pitch", double.NaN);
options.CameraYaw = Number("--camera-yaw", double.NaN);
options.TimeScale = Number("--time-scale", 1);
options.StartTime = Number("--ut", 0);
options.DebugView = Value("--debug-view");
options.Vehicle = Value("--vehicle") ?? options.Vehicle;
options.Mission = Value("--mission") ?? options.Mission;
options.FlyTo = Number("--fly-to", 0);
options.FlyWith = Value("--fly-with");
options.FlyAt = Value("--at");
options.Presses = Value("--press")?.Split(',').Select(Press).ToArray() ?? [];
options.View = Value("--view");
options.Screen = Value("--screen");
options.Failures = Enum.TryParse<FullThrust.Core.Flight.FailureRate>(Value("--failures"), true, out var failures) ? failures : null;
options.Mishaps = Value("--fail")?.Split(',').Select(Fail).ToArray() ?? [];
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

// A scale asked for by name is kept, and so is that of a scripted run, which has to repeat exactly.
options.GpuTarget = Number("--gpu-target", options.SmokeFrames > 0 || Value("--render-scale") is not null ? 0 : GameOptions.DefaultGpuTarget);

options.NoTaa = args.Contains("--no-taa");
options.CameraSite = Value("--camera-site");
options.Tour = Value("--tour");
options.CameraSpeed = Number("--camera-speed", 0);
options.CameraClimb = Number("--camera-climb", 1);
options.CameraTurn = Number("--camera-turn", 0);
options.CameraHold = (int)Number("--camera-hold", 1);
options.WarmupFrames = (int)Number("--warmup-frames", 0);
options.Weather = FullThrust.Core.Atmosphere.Weather.WeatherSettings.Parse(Value("--weather-seed"), Value("--weather-hours"));

if (GameApp.MissingModels(options) is [var first, ..] missing) {

    Console.Error.WriteLine($"{missing.Count} models are missing, {first} among them. Fetch the mods they come from with \"sh tools/fetch-mods.sh\", then run the game again with \"sh tools/run.sh\".");

    return 1;

}

using var game = new GameApp(options);

game.Run();

return 0;

// A key, as in 2:Enter; a click, as in 2:800x450; or @ before it to only put the mouse there.
static (double, Brutal.GlfwApi.GlfwKey, Brutal.Numerics.double2?, bool) Press(string text) {

    var parts = text.Split(':');
    var seconds = double.Parse(parts[0], CultureInfo.InvariantCulture);
    var place = parts[1].TrimStart('@').Split('x');

    if (place.Length == 2 && double.TryParse(place[0], CultureInfo.InvariantCulture, out var x) && double.TryParse(place[1], CultureInfo.InvariantCulture, out var y)) {

        return (seconds, default, new Brutal.Numerics.double2(x, y), parts[1][0] != '@');

    }

    return (seconds, Enum.Parse<Brutal.GlfwApi.GlfwKey>(parts[1], true), null, false);

}

// What goes wrong, as in tank, or tank@4 for four seconds in.
static (double, FullThrust.Core.Flight.Mishap) Fail(string text) {

    var parts = text.Split('@');

    return (parts.Length > 1 ? double.Parse(parts[1], CultureInfo.InvariantCulture) : 1, Enum.Parse<FullThrust.Core.Flight.Mishap>(parts[0], true));

}
