using System.Globalization;
using System.Text.Json;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Outlines of one stage: from the front, with finer lines for where there is room, and from the side with its belly to the right.
public sealed record StageArt(UiPath Front, UiPath? Details, UiPath? Side, UiPath? SideParts);

// The launch tower and mount from the south, and one of its arms from above.
public sealed record PadArt(UiPath Tower, UiPath Bracing, UiPath Arms, UiPath Mount, UiPath Arm, double HingeX, double HingeY, double CloseDeg, double Back);

// The display's drawings, read from data/hud. A vehicle without any gets plain outlines from its dimensions.
public sealed class HudArt {

    private sealed class StageFile {

        public string[] Front { get; set; } = [];
        public string[]? Details { get; set; }
        public string[]? Side { get; set; }
        public string[]? SideParts { get; set; }

    }

    private sealed class VehicleFile {

        public StageFile[] Stages { get; set; } = [];

    }

    private sealed class PadFile {

        public string Tower { get; set; } = "";
        public string Bracing { get; set; } = "";
        public string Arms { get; set; } = "";
        public string Mount { get; set; } = "";

        public string Arm { get; set; } = "";
        public double[] Hinge { get; set; } = [0, 0];
        public double CloseDeg { get; set; }
        public double Back { get; set; }

    }

    private static readonly JsonSerializerOptions Options = new() {

        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,

    };

    private readonly string _directory;
    private readonly Dictionary<string, StageArt[]> _vehicles = [];
    private readonly Dictionary<string, PadArt?> _pads = [];

    public HudArt(string directory) {

        _directory = directory;

    }

    public StageArt[] For(VehicleDefinition vehicle) {

        if (!_vehicles.TryGetValue(vehicle.Id, out var art)) {

            var path = Path.Combine(_directory, vehicle.Id + ".json");
            var file = File.Exists(path) ? JsonSerializer.Deserialize<VehicleFile>(File.ReadAllText(path), Options) : null;

            art = file?.Stages.Length == vehicle.Stages.Length
                ? [.. file.Stages.Select(s => new StageArt(new UiPath(s.Front), s.Details is null ? null : new UiPath(s.Details), s.Side is null ? null : new UiPath(s.Side), s.SideParts is null ? null : new UiPath(s.SideParts)))]
                : [.. vehicle.Stages.Select(Plain)];

            _vehicles[vehicle.Id] = art;

        }

        return art;

    }

    public PadArt? Pad(string? name) {

        if (name is null) {

            return null;

        }

        if (!_pads.TryGetValue(name, out var art)) {

            var path = Path.Combine(_directory, name);
            var file = File.Exists(path) ? JsonSerializer.Deserialize<PadFile>(File.ReadAllText(path), Options) : null;

            art = file is null ? null : new PadArt(new UiPath(file.Tower), new UiPath(file.Bracing), new UiPath(file.Arms), new UiPath(file.Mount), new UiPath(file.Arm), file.Hinge[0], file.Hinge[1], file.CloseDeg, file.Back);
            _pads[name] = art;

        }

        return art;

    }

    private static StageArt Plain(StageDefinition stage) {

        var r = stage.Radius.ToString(CultureInfo.InvariantCulture);
        var shoulder = (stage.Data.Length - stage.Data.NoseLength).ToString(CultureInfo.InvariantCulture);
        var top = stage.Data.Length.ToString(CultureInfo.InvariantCulture);
        var nose = stage.Data.NoseLength > 0 ? $"L-{r} -{shoulder}C-{r} -{top} 0 -{top} 0 -{top}C0 -{top} {r} -{top} {r} -{shoulder}" : $"L-{r} -{top}L{r} -{top}";
        var path = new UiPath($"M-{r} 0{nose}L{r} 0Z");

        return new StageArt(path, null, path, null);

    }

}
