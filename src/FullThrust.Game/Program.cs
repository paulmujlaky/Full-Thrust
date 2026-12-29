using System.Globalization;
using Brutal.Logging;
using FullThrust.Core.Atmosphere.Weather;
using FullThrust.Game;
using Microsoft.Extensions.Logging;

LogSystem.Initialize(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Information));

var known = new SortedSet<string>();

string? Value(string name) {

    known.Add(name);

    var index = Array.IndexOf(args, name);

    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;

}

bool Has(string name) {

    known.Add(name);

    return args.Contains(name);

}

double Number(string name, double fallback) => Value(name) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : fallback;

// Any number of pictures makes it a scripted run: hidden, silent and the same every time.
var frames = (int)Number("--frames", 0);
var scripted = frames > 0;

var options = new GameOptions {

    Frames = frames,
    FrameStep = Number("--step", 0.1),

    WindowSize = scripted ? new(960, 540) : new(1600, 900),
    Validation = Has("--validation") || !Has("--no-validation") && !scripted,
    Hud = Has("--hud") || !scripted,
    Quality = Value("--quality") ?? GameOptions.DefaultQuality,

    Vehicle = Value("--vehicle"),
    Mission = Value("--mission"),
    FlyAt = Value("--at"),
    Mishaps = Value("--fail")?.Split(',').Select(Fail).ToArray() ?? [],

    View = Value("--view"),
    Screen = Value("--screen"),
    Presses = Value("--press")?.Split(',').Select(Press).ToArray() ?? [],

    CameraSite = Value("--camera-site"),
    CameraDistance = Number("--camera-distance", 0),
    CameraLift = Number("--camera-lift", 0),
    CameraPitch = Number("--camera-pitch", double.NaN),
    CameraYaw = Number("--camera-yaw", double.NaN),

    Sun = Value("--sun"),
    Weather = WeatherSettings.Parse(Value("--weather-seed"), Value("--weather-hours")),
    DisabledPasses = Value("--disable-pass")?.Replace(" ", "").Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [],

};

options.CaptureDirectory = Value("--out") ?? options.CaptureDirectory;

if (Value("--window")?.Split('x') is [var width, var height]) {

    options.WindowSize = new Brutal.Numerics.int2(int.Parse(width, CultureInfo.InvariantCulture), int.Parse(height, CultureInfo.InvariantCulture));

}

// A hex mask of logical processors; FFFF0000 keeps the dev box off its unstable P-cores (README, Running).
if (Value("--affinity") is { } affinity && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())) {

    System.Diagnostics.Process.GetCurrentProcess().ProcessorAffinity = (nint)Convert.ToInt64(affinity, 16);

}

if (args.FirstOrDefault(a => a.StartsWith("--") && !known.Contains(a)) is { } unknown) {

    Console.Error.WriteLine($"There is no {unknown}. There are {string.Join(", ", known)}.");

    return 1;

}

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
