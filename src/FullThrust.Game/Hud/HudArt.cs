using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Outlines of one stage: from the front, with finer lines for where there is room, and from the side with its belly to the right.
public sealed record StageArt(UiPath Front, UiPath? Details, UiPath? Side, UiPath? SideParts);

// The launch tower and mount from the south, and one of its arms from above.
public sealed record PadArt(UiPath Tower, UiPath Bracing, UiPath Arms, UiPath Mount, UiPath Arm, double HingeX, double HingeY, double CloseDeg, double Back);

// The display's drawings, read from data/hud and made as wide and as long as the stage. One without any gets a plain outline from its dimensions.
public sealed class HudArt {

    private sealed class StageFile {

        // What it was drawn for, and the heights between which it only grows longer.
        public double Length { get; set; }
        public double Diameter { get; set; }
        public double[] Straight { get; set; } = [];

        public string[] Front { get; set; } = [];
        public string[]? Details { get; set; }
        public string[]? Side { get; set; }
        public string[]? SideParts { get; set; }

        // Shapes for what a stage may go without, by the option's name.
        public Dictionary<string, string[]> Options { get; set; } = [];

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
    private readonly ConditionalWeakTable<VehicleDefinition, StageArt[]> _vehicles = [];
    private readonly Dictionary<string, StageFile?> _stages = [];
    private readonly Dictionary<string, PadArt?> _pads = [];

    public HudArt(string directory) {

        _directory = directory;

    }

    public StageArt[] For(VehicleDefinition vehicle) => _vehicles.GetValue(vehicle, v => [.. v.Stages.Select(Draw)]);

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

    private StageArt Draw(StageDefinition stage) {

        if (stage.Data.Outline is not { } name) {

            return Plain(stage);

        }

        if (!_stages.TryGetValue(name, out var file)) {

            var path = Path.Combine(_directory, name);

            _stages[name] = file = File.Exists(path) ? JsonSerializer.Deserialize<StageFile>(File.ReadAllText(path), Options) : null;

        }

        if (file is null) {

            return Plain(stage);

        }

        var wide = stage.Data.Diameter / file.Diameter;
        var (foot, shoulder) = (file.Straight[0], file.Straight[1]);
        var barrel = (stage.Data.Length - (file.Length - shoulder + foot) * wide) / (shoulder - foot);

        // Too short for the ends to keep their shape.
        var even = barrel < 0.05 ? stage.Data.Length / file.Length : 0;

        float2 Move(float2 point) {

            var height = -point.Y;
            var to = height <= 0 ? height * wide : even > 0 ? height * even : height <= foot ? height * wide : height <= shoulder ? foot * wide + (height - foot) * barrel : stage.Data.Length - (file.Length - height) * wide;

            return new float2((float)(point.X * wide), (float)-to);

        }

        UiPath? Read(string[]? shapes) => shapes is null ? null : new UiPath(shapes).Moved(Move);

        var options = file.Options.Where(o => stage.Data.Parts.Exists(p => p.Option == o.Key)).SelectMany(o => o.Value);

        return new StageArt(Read([.. file.Front, .. options])!, Read(file.Details), Read(file.Side), Read(file.SideParts));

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
